using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

sealed class OopzBackend : IAsyncDisposable
{
    sealed class SessionRenewalRequired : Exception;
    readonly OopzApi api;
    readonly OopzCredentialStore credentials;
    readonly OopzSessionStore store;
    readonly SemaphoreSlim loginGate = new(1);
    readonly SemaphoreSlim directoryGate = new(1);
    readonly object inboxGate = new();
    OopzChatInbox inbox = new();
    OopzSession? session;
    OopzDirectory directory = new();
    CancellationTokenSource? listening;
    Task? worker;
    OopzChatAddress? address;
    bool loginRejected;
    bool disposed;
    DateTimeOffset nextLogin;
    DateTimeOffset directoryUpdated;
    volatile bool connected;
    string status = "请先完成 Oopz 后台登录。";
    const string RejectedStatus = "Oopz 会话已失效或被其他登录替换，已暂停自动登录，避免反复挤下线。";
    public bool Connected => connected;
    public string AccountId => session?.Person ?? "";
    public string Status => status;
    public OopzDirectory Directory => directory;

    public async Task<string> PublicAccountId(CancellationToken stop = default)
    {
        var active = await EnsureSession(stop);
        try
        {
            var result = await api.Get(active, "/client/v1/person/v2/selfDetail?uid=" + Uri.EscapeDataString(active.Person), stop);
            var id = OopzDirectory.StringField(result.GetProperty("data"), "pid");
            if (id.Length is < 4 or > 20 || !id.All(char.IsAsciiDigit)) throw new InvalidOperationException("未能确认指令账号 的公开 ID，暂不开始双账号共享。");
            return id;
        }
        catch (OopzAuthenticationException) { await RejectSession(active); throw; }
    }

    public OopzBackend(string root, OopzCredentialStore credentials) : this(root, credentials, OopzApi.Create()) { }

    internal OopzBackend(string root, OopzCredentialStore credentials, OopzApi api)
    {
        this.api = api;
        this.credentials = credentials;
        store = new(root);
        session = store.Load();
        loginRejected = session?.RequiresLogin == true;
        if (loginRejected) status = RejectedStatus;
    }

    public async Task Login(OopzLoginCredentials login, CancellationToken stop = default)
    {
        await StopListening();
        await loginGate.WaitAsync(stop);
        try
        {
            status = "正在通过 Oopz 接口登录…";
            var fresh = await api.Login(login, session?.Device ?? Guid.NewGuid().ToString(), stop);
            store.Save(fresh);
            credentials.Save(login);
            session = fresh;
            loginRejected = false;
            nextLogin = default;
            directory = new();
            directoryUpdated = default;
            lock (inboxGate) inbox = new();
            status = "后台登录成功";
        }
        catch (OopzAuthenticationException) { status = "登录未通过，请检查账号密码或验证限制。"; throw; }
        finally { loginGate.Release(); }
    }

    async Task<OopzSession> EnsureSession(CancellationToken stop)
    {
        await loginGate.WaitAsync(stop);
        try
        {
            if (loginRejected) throw new OopzAuthenticationException(status);
            if (session?.Usable == true) return session;
            if (DateTimeOffset.UtcNow < nextLogin) throw new InvalidOperationException("登录暂时不可用，稍后自动重试。");
            var saved = credentials.Load() ?? throw new OopzAuthenticationException("请先完成 Oopz 后台登录。");
            nextLogin = DateTimeOffset.UtcNow.AddSeconds(30);
            var device = session?.Device ?? Guid.NewGuid().ToString();
            try
            {
                var fresh = await api.Login(saved, device, stop);
                store.Save(fresh);
                session = fresh;
                return fresh;
            }
            catch (OopzAuthenticationException)
            {
                loginRejected = true;
                status = "保存的登录信息未通过验证，请重新后台登录。";
                session = new() { Device = device, Person = session?.Person ?? "", RequiresLogin = true };
                store.Save(session);
                throw;
            }
        }
        finally { loginGate.Release(); }
    }

    public async Task RefreshDirectory(bool force = false, CancellationToken stop = default)
    {
        await directoryGate.WaitAsync(stop);
        OopzSession? active = null;
        try
        {
            if (!force && directoryUpdated > DateTimeOffset.UtcNow.AddMinutes(-5)) return;
            active = await EnsureSession(stop);
            var fresh = new OopzDirectory();
            const string list = "/userSubscribeArea/v1/list";
            var joined = await api.Get(active, list, stop);
            fresh.Read(list, "", joined.GetRawText());
            foreach (var area in fresh.AreaIds)
            {
                var info = await api.Get(active, "/area/v3/info?area=" + Uri.EscapeDataString(area), stop);
                fresh.Read("/area/v3/info", area, info.GetRawText());
                const string channels = "/client/v1/area/v1/detail/v1/channels";
                var result = await api.Get(active, channels + "?area=" + Uri.EscapeDataString(area), stop);
                fresh.Read(channels, area, result.GetRawText());
            }
            if (!ReferenceEquals(active, session)) return; // A login/account switch won the race.
            directory = fresh;
            directoryUpdated = DateTimeOffset.UtcNow;
        }
        catch (OopzAuthenticationException)
        {
            await RejectSession(active);
            throw;
        }
        finally { directoryGate.Release(); }
    }

    async Task RejectSession(OopzSession? active)
    {
        await loginGate.WaitAsync();
        try
        {
            if (active is null || !ReferenceEquals(session, active)) return;
            // Keep the device identity, but never password-login to fight another client.
            session = new() { Device = active.Device, Person = active.Person, RequiresLogin = true };
            loginRejected = true;
            connected = false;
            directoryUpdated = default;
            status = RejectedStatus;
            store.Save(session);
        }
        finally { loginGate.Release(); }
    }

    public async Task Listen(OopzChatAddress target)
    {
        if (address == target && worker is { IsCompleted: false }) return;
        await StopListening();
        address = target;
        lock (inboxGate) inbox = new();
        listening = new();
        worker = Run(target, listening.Token);
    }

    public IReadOnlyList<OopzChatEvent> Drain(OopzChatAddress target)
    {
        lock (inboxGate) return inbox.Drain(target);
    }

    public async Task<string> Send(OopzChatAddress target, string text, CancellationToken stop = default)
    {
        var active = await EnsureSession(stop);
        try { return await api.Send(active, target, text, stop); }
        catch (OopzAuthenticationException) { await RejectSession(active); throw; }
    }

    public async Task<bool> ContainsReply(OopzChatAddress target, string id, string text, CancellationToken stop = default)
    {
        var active = await EnsureSession(stop);
        JsonElement result;
        try { result = await api.Get(active, "/im/session/v2/messageBefore?area=" + Uri.EscapeDataString(target.Area) + "&channel=" + Uri.EscapeDataString(target.Channel) + "&size=20", stop); }
        catch (OopzAuthenticationException) { await RejectSession(active); throw; }
        return result.GetProperty("data").GetProperty("messages").EnumerateArray().Any(message =>
            OopzDirectory.StringField(message, "messageId") == id && OopzDirectory.StringField(message, "text") == text);
    }

    async Task Run(OopzChatAddress target, CancellationToken stop)
    {
        var failures = 0;
        while (!stop.IsCancellationRequested)
        {
            var socketId = Guid.NewGuid().ToString("N");
            using var socket = new ClientWebSocket();
            using var round = CancellationTokenSource.CreateLinkedTokenSource(stop);
            OopzSession? active = null;
            try
            {
                status = "正在连接 Oopz 消息服务…";
                active = await EnsureSession(stop);
                socket.Options.SetRequestHeader("Origin", "https://web.oopz.cn");
                using (var connect = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    connect.CancelAfter(TimeSpan.FromSeconds(25));
                    await socket.ConnectAsync(new Uri("wss://ws.oopz.cn"), connect.Token);
                }
                await Frame(socket, 253, new { person = active.Person, deviceId = active.Device, signature = active.Token,
                    deviceName = active.Device, platformName = "web", reconnect = 0 }, stop);
                await Frame(socket, 249, new { areas = new[] { target.Area }, type = 1, uid = active.Person }, stop);
                lock (inboxGate) inbox.Open(socketId, "wss://ws.oopz.cn");
                var receive = Receive(socket, socketId, round.Token);
                var heartbeat = Heartbeat(socket, active, round.Token);
                try { await await Task.WhenAny(receive, heartbeat); }
                finally
                {
                    round.Cancel(); socket.Abort();
                    try { await Task.WhenAll(receive, heartbeat); } catch (Exception) { }
                }
                failures = 0;
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (SessionRenewalRequired)
            {
                // Scheduled renewal is not an authentication rejection.
                nextLogin = default;
                status = "正在自动续期 Oopz 会话。";
                failures = 0;
            }
            catch (OopzAuthenticationException)
            {
                await RejectSession(active);
                break;
            }
            catch (Exception error) when (error is WebSocketException or OperationCanceledException or System.Net.Http.HttpRequestException or InvalidOperationException or JsonException)
            {
                status = "Oopz 消息连接中断，稍后自动重连。";
            }
            finally { connected = false; lock (inboxGate) inbox.Close(socketId); }
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, Math.Min(++failures, 6)))), stop); }
            catch (OperationCanceledException) { break; }
        }
    }

    async Task Receive(ClientWebSocket socket, string id, CancellationToken stop)
    {
        var buffer = new byte[8192];
        while (!stop.IsCancellationRequested)
        {
            using var message = new MemoryStream();
            ValueWebSocketReceiveResult part;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            do
            {
                part = await socket.ReceiveAsync(buffer.AsMemory(), timeout.Token);
                if (part.MessageType == WebSocketMessageType.Close) throw new WebSocketException("Oopz closed the connection");
                if (message.Length + part.Count > 96_000) throw new WebSocketException("Oversize Oopz event");
                message.Write(buffer, 0, part.Count);
            } while (!part.EndOfMessage);
            var raw = Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            CheckAuth(raw);
            connected = true;
            status = "独立 WebSocket 正在监听文字频道";
            lock (inboxGate) inbox.Receive(id, raw);
        }
    }

    internal static void CheckAuth(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        if (OopzDirectory.StringField(doc.RootElement, "event") != "21") return;
        if (!doc.RootElement.TryGetProperty("body", out var body)) return;
        using var decoded = body.ValueKind == JsonValueKind.String ? JsonDocument.Parse(body.GetString()!) : null;
        if (decoded is not null) body = decoded.RootElement;
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("checkRes", out var check) && check.ValueKind == JsonValueKind.False)
            throw new OopzAuthenticationException("Oopz WebSocket 认证被拒绝。");
    }

    static async Task Heartbeat(ClientWebSocket socket, OopzSession active, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(10), stop);
            if (!active.Usable) throw new SessionRenewalRequired();
            await Frame(socket, 254, new { person = active.Person }, stop);
        }
    }
    static Task Frame(ClientWebSocket socket, int code, object body, CancellationToken stop) => socket.SendAsync(
        JsonSerializer.SerializeToUtf8Bytes(new { time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(), body = JsonSerializer.Serialize(body, OopzApi.Json), @event = code }, OopzApi.Json),
        WebSocketMessageType.Text, true, stop);

    public async Task StopListening()
    {
        listening?.Cancel();
        if (worker is not null) { try { await worker; } catch (Exception) { } }
        listening?.Dispose(); listening = null; worker = null; address = null; connected = false;
    }
    public async Task Forget()
    {
        await StopListening();
        await loginGate.WaitAsync();
        try
        {
            credentials.Forget(); store.Clear(); session = null; loginRejected = false;
            directory = new(); directoryUpdated = default;
            lock (inboxGate) inbox = new();
            status = "已清除后台登录信息。";
        }
        finally { loginGate.Release(); }
    }
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        await StopListening(); api.Dispose();
    }
}
