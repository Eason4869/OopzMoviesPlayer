using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using VideoSite = Site;

static class Program
{
    public static string ExecutablePath => Environment.ProcessPath ?? Application.ExecutablePath;
    public static Icon BrandIcon { get; } = Icon.ExtractAssociatedIcon(ExecutablePath) ?? SystemIcons.Application;
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        string? Option(string name) => Array.IndexOf(args, name) is var index && index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        var root = Path.GetFullPath(Option("--data-dir") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OopzProjectionist"));
        var command = Option("--verify-command");
        var url = Option("--verify-url");
        var verify = command is { Length: > 0 } ? new LiveVerification(command, url, args.Contains("--verify-send", StringComparer.Ordinal), args.Contains("--verify-audio", StringComparer.Ordinal)) : null;
        var browserData = verify is null ? null : Option("--browser-data");
        Application.Run(new Dashboard(new AppFiles(root, browserData), verify, args.Contains("--oopz-login", StringComparer.Ordinal)));
    }
}

sealed record LiveVerification(string Command, string? MediaUrl, bool AutoSend = false, bool AudioProbe = false);

sealed class Dashboard : Form
{
    const string DashboardAddress = "https://oopzprojectionist.local/index.html";
    const string RepositoryAddress = "https://github.com/Eason4869/OopzMoviesPlayer";
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    readonly AppFiles files;
    readonly LiveVerification? verification;
    readonly WebView2 ui = new() { Dock = DockStyle.Fill };
    readonly System.Windows.Forms.Timer timer = new() { Interval = 2700 };
    readonly NotifyIcon tray = new() { Text = "Oopz放映员", Icon = Program.BrandIcon };
    readonly Queue<ProjectionRequest> requests = new();
    readonly OopzCredentialStore oopzCredentials;
    readonly bool browserDebuggingEnabled = Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS")?
        .Contains("--remote-debugging-", StringComparison.Ordinal) == true;
    BrowserWindow? player;
    readonly OopzBackend backend;
    bool authenticating;
    string? verificationMessageId;
    Site? currentSite;
    AppSettings settings;
    bool scanning;
    bool busy;
    bool broadcast;
    bool paused;
    bool pauseOnStart;
    bool closing;
    bool exitRequested;
    bool embeddedReady;
    bool discovering;
    DateTimeOffset nextDiscovery;
    bool verificationClaimed;
    AppSettings? broadcastSettings;
    string service = "正在启动";
    string nowPlaying = "";
    CancellationTokenSource? playback;
    Task? starting;
    Task? ending;
    readonly SemaphoreSlim desktop = new(1);

    public Dashboard(AppFiles files, LiveVerification? verification, bool openOopzLogin = false)
    {
        this.files = files;
        // Never silently promote the old single-account credentials to A.
        var commandProfile = Path.Combine(files.Root, "CommandAccount");
        oopzCredentials = new(commandProfile);
        backend = new(commandProfile, oopzCredentials);
        this.verification = verification;
        settings = files.Load();
        Text = "Oopz放映员";
        var desktopArea = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(1280, 800);
        var restoredSize = new Size(Math.Min(1280, desktopArea.Width * 9 / 10), Math.Min(840, desktopArea.Height * 9 / 10));
        MinimumSize = new Size(Math.Min(650, restoredSize.Width), Math.Min(500, restoredSize.Height));
        StartPosition = FormStartPosition.CenterScreen;
        Size = restoredSize;
        WindowState = FormWindowState.Maximized;
        Icon = Program.BrandIcon;
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开主界面", null, (_, _) => RestoreDashboard());
        menu.Items.Add("退出放映员", null, (_, _) => { exitRequested = true; Close(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => RestoreDashboard();
        tray.Visible = true;
        Controls.Add(ui);
        Shown += async (_, _) =>
        {
            await Initialize();
            if (openOopzLogin)
            {
                try { await ConfigureOopzCredentials(); }
                catch (Exception error) { Send("error", error.Message); }
            }
            else if (settings.StartInTray && settings.Configured) WindowState = FormWindowState.Minimized;
        };
        timer.Tick += async (_, _) => await Tick();
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) Hide(); };
        FormClosing += CloseDashboard;
        FormClosed += async (_, _) => { tray.Dispose(); menu.Dispose(); timer.Dispose(); playback?.Cancel(); player?.Close(); await backend.DisposeAsync(); };
    }

    void RestoreDashboard() { Show(); WindowState = FormWindowState.Maximized; Activate(); }

    async void CloseDashboard(object? sender, FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !exitRequested)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if ((!broadcast && !busy) || closing || e.CloseReason == CloseReason.WindowsShutDown) return;
        e.Cancel = true;
        closing = true;
        timer.Stop();
        try { await Stop(clearQueue: true); }
        catch (Exception) { player?.Close(); }
        Close();
    }

    async Task Initialize()
    {
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: Path.Combine(files.Root, "Dashboard"));
            await ui.EnsureCoreWebView2Async(env);
            var web = ui.CoreWebView2;
            web.Settings.AreHostObjectsAllowed = false;
            web.SetVirtualHostNameToFolderMapping("oopzprojectionist.local", Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.DenyCors);
            web.NavigationStarting += (_, e) => e.Cancel = e.Uri != DashboardAddress;
            web.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (!e.IsUserInitiated || e.Uri != RepositoryAddress) return;
                try { Process.Start(new ProcessStartInfo(RepositoryAddress) { UseShellExecute = true })?.Dispose(); }
                catch (Exception error) { Send("error", "无法打开 GitHub 仓库。" + error.Message); }
            };
            web.WebMessageReceived += Message;
            web.Navigate(DashboardAddress);
            service = !settings.Configured ? "请先设置放映频道" : settings.AutoStart ? "正在检查 Oopz" : "监听已暂停";
            timer.Start();
        }
        catch (Exception e) { MessageBox.Show(this, "无法启动 WebView2。" + e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    async void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source != DashboardAddress) return;
        try
        {
            using var message = JsonDocument.Parse(e.WebMessageAsJson);
            var root = message.RootElement;
            switch (Read(root, "action"))
            {
                case "init": SendSettings(); SendStatus(); break;
                case "save":
                    var next = (root.GetProperty("settings").Deserialize<AppSettings>(Json) ?? settings).Validate();
                    if (next.Domain != settings.Domain || next.TextChannel != settings.TextChannel)
                        next = next with { AreaId = "", TextChannelId = "" };
                    files.Save(next);
                    settings = next;
                    SendSettings();
                    Send("notice", "已保存放映设置");
                    SendStatus();
                    break;
                case "save-source":
                    var changedSite = (settings with { Site = Read(root, "site") }).Validate(requireChannel: false);
                    files.Save(changedSite);
                    settings = changedSite;
                    SendSettings();
                    Send("notice", "已保存默认视频源");
                    break;
                case "save-app":
                    var windows = ReadFlag(root, "startWithWindows");
                    var trayMode = ReadFlag(root, "startInTray");
                    var oldSettings = settings;
                    var startup = settings with { StartWithWindows = windows, StartInTray = trayMode, ContinueBilibili = ReadFlag(root, "continueBilibili") };
                    files.Save(startup);
                    try { if (windows != WindowsStartup.IsEnabled()) WindowsStartup.Set(windows); }
                    catch { files.Save(oldSettings); throw; }
                    settings = startup;
                    SendSettings();
                    Send("notice", "已保存应用设置");
                    break;
                case "choose-client":
                    using (var file = new OpenFileDialog { Filter = "Oopz 程序|oopz-runner.exe;oopz.exe", Title = "选择 Oopz 客户端" })
                        if (file.ShowDialog(this) == DialogResult.OK) Send("path", file.FileName);
                    break;
                case "open-client":
                    OopzDesktop.Open(settings, activate: true);
                    service = "正在检查 Oopz";
                    SendStatus();
                    break;
                case "login-oopz":
                    await ConfigureOopzCredentials();
                    break;
                case "identify-b":
                    if (busy || broadcast) throw new InvalidOperationException("请在放映结束后识别或切换放映账号。");
                    await OopzDesktop.EnsureWindow(settings, CancellationToken.None);
                    var identity = await Desktop("identity", settings);
                    if (!identity.Ok || string.IsNullOrEmpty(identity.AccountId)) throw new InvalidOperationException(identity.Message);
                    if (identity.AccountId == await backend.PublicAccountId()) throw new InvalidOperationException("客户端与指令账号是同一个账号，请先在客户端切换为另一个放映账号。");
                    settings = (settings with { BroadcastAccountId = identity.AccountId }).Validate(requireChannel: false);
                    files.Save(settings); SendSettings();
                    Send("notice", "已绑定当前客户端为放映账号：" + identity.AccountId);
                    break;
                case "discover-rooms": await DiscoverRooms(true); break;
                case "minimize-client":
                    OopzDesktop.Minimize();
                    service = "Oopz 桌面客户端已最小化";
                    SendStatus();
                    break;
                case "close-client":
                case "quit-client":
                    if (broadcast || busy) await Stop(clearQueue: true);
                    if (Read(root, "action") == "quit-client") await OopzDesktop.Exit(settings);
                    else OopzDesktop.CloseWindow();
                    service = "Oopz 桌面客户端窗口已关闭";
                    SendStatus();
                    break;
                case "login":
                    var site = VideoSite.FromKey(Read(root, "site"));
                    var login = new BrowserWindow(files, site, login: true);
                    login.Show(this);
                    await login.Open(new Uri(site.Home));
                    break;
                case "play":
                    var request = Read(root, "request");
                    var chosen = Read(root, "site");
                    Submit(new(request.Trim(), string.IsNullOrEmpty(chosen) ? settings.Site : chosen, Read(root, "mode") == "preview"));
                    break;
                case "stop": await Stop(clearQueue: true); break;
                case "refresh": await Tick(); SendStatus(); break;
            }
        }
        catch (Exception error) { Send("error", error.Message); }
    }

    static string Read(JsonElement payload, string key) => payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    static bool ReadFlag(JsonElement payload, string key) => payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    void SendSettings() => Send("settings", new { settings, configured = settings.Configured, startupEnabled = WindowsStartup.IsEnabled() });

    async Task Tick()
    {
        if (scanning || closing) return;
        scanning = true;
        try
        {
            if (broadcast && ending is null && (player is null || player.IsDisposed ||
                ((!settings.ContinueBilibili || currentSite != VideoSite.Bili || requests.Count > 0) && !paused && await player.Ended())))
                await Stop();
            StartNext();
            if (!settings.Configured)
            {
                if (Visible && DateTimeOffset.UtcNow >= nextDiscovery) await DiscoverRooms();
                service = "请先设置放映频道";
                SendStatus();
                return;
            }
            if (!settings.AutoStart) { await backend.StopListening(); service = "监听已暂停"; SendStatus(); return; }
            if (authenticating) return;
            var scope = settings;
            await backend.RefreshDirectory();
            if (scope != settings) return;
            var target = backend.Directory.Find(scope.Domain, scope.TextChannel);
            if (target is null) { await backend.StopListening(); embeddedReady = false; service = "未在已登录账号中找到所选域和文字频道，请刷新列表。"; SendStatus(); return; }
            if (scope.ChatAddress != target)
            {
                scope = scope with { AreaId = target.Area, TextChannelId = target.Channel };
                files.Save(scope); settings = scope; SendSettings();
            }
            await backend.Listen(target);
            embeddedReady = backend.Connected;
            service = backend.Status;
            if (!embeddedReady) { Proof("等待频道", service); SendStatus(); return; }
            if (verification is { AutoSend: true } && verificationMessageId is null)
            {
                // Only the explicit --verify-send diagnostic may emit a test command.
                verificationMessageId = "pending";
                verificationMessageId = await backend.Send(target, verification.Command == "%帮助" ? "%帮助" : "%点播 " + verification.Command);
                Proof("发送测试指令", verificationMessageId);
            }
            var received = backend.Drain(target);
            if (verification?.Command == "%帮助")
            {
                foreach (var message in received.Where(item => !verification.AutoSend || item.Id == verificationMessageId))
                {
                    if (verificationClaimed || ProjectionCommand.Parse(message.Text)?.Kind != CommandKind.Help) continue;
                    verificationClaimed = true;
                    Proof("收到帮助指令", message.Id);
                    await HandleCommand(new(CommandKind.Help), scope, message.Address);
                }
                SendStatus(); return;
            }
            if (verification is not null && !verificationClaimed)
            {
                var exact = received.Where(item => !verification.AutoSend || item.Id == verificationMessageId).Select(item => ProjectionCommand.Parse(item.Text)).FirstOrDefault(item => item?.Kind == CommandKind.Request && EquivalentCommand(item.Title, verification.Command));
                if (exact is not null)
                {
                    verificationClaimed = true;
                    Proof("识别指定点播", exact.Title);
                    Submit(new(exact.Title, exact.Site ?? settings.Site, VerifiedUrl: verification.MediaUrl, RequireSite: exact.Site is not null));
                    return;
                }
                Proof("等待指定点播", verification.Command);
                SendStatus();
                return;
            }
            foreach (var message in received)
            {
                if (scope != settings) break;
                if (ProjectionCommand.Parse(message.Text) is not { } command) continue;
                try { await HandleCommand(command, scope, message.Address); }
                catch (Exception error) { service = error.Message; Send("error", service); }
            }
            StartNext();
            SendStatus();
        }
        catch (Exception e) { service = e.Message; SendStatus(); }
        finally { scanning = false; }
    }

    async Task HandleCommand(ProjectionCommand command, AppSettings scope, OopzChatAddress address)
    {
        switch (command.Kind)
        {
            case CommandKind.Request:
                Enqueue(new(command.Title, command.Site ?? scope.Site, RequireSite: command.Site is not null));
                StartNext();
                break;
            case CommandKind.Pause: await SetPaused(true); break;
            case CommandKind.Resume: await SetPaused(false); break;
            case CommandKind.Stop: await Stop(clearQueue: true); break;
            case CommandKind.Next: await Stop(); StartNext(); break;
            case CommandKind.Help:
                if (scope.ChatAddress != address || backend.Directory.Find(scope.Domain, scope.TextChannel) != address)
                    throw new InvalidOperationException("帮助回复目标已改变，未发送。");
                var receipt = await backend.Send(address, ProjectionCommand.HelpText);
                Proof("帮助发送回执", receipt);
                var confirmed = await backend.ContainsReply(address, receipt, ProjectionCommand.HelpText);
                Proof(confirmed ? "帮助回读成功" : "帮助尚未回读", receipt);
                Send("notice", confirmed ? "已确认帮助回复出现在目标文字频道。" : "帮助已获发送回执，频道回读尚未确认。");
                break;
        }
    }

    async Task ConfigureOopzCredentials()
    {
        using var dialog = new OopzLoginDialog(oopzCredentials.Load(), async credentials =>
        {
            var failure = await RunOopzLogin(credentials);
            return failure;
        });
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        if (dialog.ForgetRequested)
        {
            await backend.Forget();
            Send("notice", "已清除用于后台登录的 Oopz 密码。");
        }
    }

    async Task<string?> RunOopzLogin(OopzLoginCredentials credentials)
    {
        if (browserDebuggingEnabled) return "请关闭浏览器远程调试后再输入 Oopz 登录凭据。";
        if (authenticating) return "已有一个后台登录正在进行。";
        authenticating = true;
        try
        {
            await backend.Login(credentials);
            nextDiscovery = DateTimeOffset.MinValue;
            Send("directory", new OopzResult(true, "登录成功，请刷新域和频道列表。", [], []));
            return null;
        }
        catch (Exception error) { service = error is OperationCanceledException ? "Oopz 接口登录超时，请检查网络后重试。" : error.Message; SendStatus(); return service; }
        finally { authenticating = false; }
    }

    async Task SetPaused(bool value)
    {
        if (ending is not null || (!busy && (player is null || player.IsDisposed || nowPlaying.Length == 0))) return;
        pauseOnStart = value;
        if (busy || player is null) return;
        if (!await player.SetPaused(value)) throw new InvalidOperationException(value ? "没有确认视频已暂停。" : "没有确认视频已继续播放。");
        paused = value;
        SendStatus();
    }

    async Task DiscoverRooms(bool force = false)
    {
        if (discovering || authenticating) return;
        discovering = true;
        nextDiscovery = DateTimeOffset.UtcNow.AddSeconds(15);
        try
        {
            await backend.RefreshDirectory(force);
            Send("directory", new OopzResult(true, "已通过后台接口读取域和频道。", [], backend.Directory.Available.ToArray()));
        }
        catch (Exception error) { Send("directory", new OopzResult(false, error.Message, [])); }
        finally { discovering = false; }
    }

    static bool EquivalentCommand(string left, string right) => string.Concat(left.Normalize().Where(c => !char.IsWhiteSpace(c))) == string.Concat(right.Normalize().Where(c => !char.IsWhiteSpace(c)));

    void Enqueue(ProjectionRequest request)
    {
        if (!request.Preview && !settings.Configured) throw new InvalidOperationException("请先在 Oopz 管理中保存域和频道。");
        if (request.Preview && (busy || broadcast || ending is not null)) throw new InvalidOperationException("请先结束当前放映再打开预览。");
        if (requests.Count >= 20) throw new InvalidOperationException("点播队列已满（最多 20 部）。");
        requests.Enqueue(request);
    }

    void Submit(ProjectionRequest request)
    {
        Enqueue(request);
        StartNext();
        SendStatus();
    }

    void StartNext()
    {
        if (closing || ending is not null || busy || broadcast || !requests.TryDequeue(out var request)) return;
        starting = Play(request, settings);
    }

    async Task Play(ProjectionRequest request, AppSettings scope)
    {
        busy = true;
        playback = new CancellationTokenSource();
        var token = playback.Token;
        nowPlaying = "";
        paused = false;
        service = request.Preview ? "正在打开播放器" : "正在准备放映";
        SendStatus();
        try
        {
            if (!request.Preview)
            {
                if (string.IsNullOrEmpty(scope.BroadcastAccountId)) throw new InvalidOperationException("请先在 Oopz 管理中识别当前放映账号。");
                if (scope.BroadcastAccountId == await backend.PublicAccountId(token)) throw new InvalidOperationException("指令账号与放映账号不能使用同一个账号。");
            }
            var resolved = VideoSite.Resolve(request.VerifiedUrl ?? request.Title, request.Site);
            if (request.RequireSite && resolved.Site.Key != request.Site) throw new InvalidOperationException("播放链接与指令指定的视频来源不符。");
            if (player is null || player.IsDisposed || currentSite != resolved.Site)
            {
                player?.Close();
                player = new BrowserWindow(files, resolved.Site, login: false);
                player.AudioFailed += error =>
                {
                    if (closing) return;
                    service = error; paused = true; Send("error", error); SendStatus();
                };
                currentSite = resolved.Site;
            }
            player.Show();
            player.Activate();
            await player.Open(resolved.Url);
            var format = await player.Play(request.Title, resolved.Search, token);
            Proof("开播和播放器全屏", format);
            nowPlaying = request.Title;
            service = format;
            if (pauseOnStart && await player.SetPaused(true)) paused = true;
            token.ThrowIfCancellationRequested();
            if (!request.Preview)
            {
                if (!await player.SetPaused(true)) throw new InvalidOperationException("未能在共享前暂停视频，已暂停共享步骤。");
                paused = true;
                Proof("等待共享", "视频已暂停，保留播放全屏");
                await OopzDesktop.EnsureWindow(scope, token);
                // Keep the fullscreen source rendered while exposing the desktop controls.
                // Minimizing it can make Oopz omit the window from its source list.
                player.SendToBack();
                var share = await Desktop("share", scope, player.Handle, token, locateDomain: true);
                if (!share.Ok) throw new InvalidOperationException(share.Message);
                Proof("进房并共享", share.Message);
                broadcast = true;
                broadcastSettings = scope;
                if (verification?.AudioProbe == true)
                {
                    Proof("主进程音频对照", "开始六秒提示音，视频保持暂停");
                    await Task.Run(() =>
                    {
                        using var wav = new MemoryStream();
                        using (var writer = new BinaryWriter(wav, Encoding.ASCII, leaveOpen: true))
                        {
                            const int samples = 24000 * 6;
                            writer.Write("RIFF"u8); writer.Write(36 + samples * 2); writer.Write("WAVEfmt "u8);
                            writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(24000);
                            writer.Write(48000); writer.Write((short)2); writer.Write((short)16);
                            writer.Write("data"u8); writer.Write(samples * 2);
                            for (var i = 0; i < samples; i++)
                                writer.Write((short)(i % 24000 < 6000 ? 2400 * Math.Sin(2 * Math.PI * 660 * i / 24000) : 0));
                        }
                        wav.Position = 0;
                        using var sound = new System.Media.SoundPlayer(wav);
                        sound.PlaySync();
                    });
                    Proof("主进程音频对照", "提示音结束");
                }
            }
            token.ThrowIfCancellationRequested();
            if (paused != pauseOnStart)
            {
                if (!await player.SetPaused(pauseOnStart)) throw new InvalidOperationException("共享已启动，但播放器未能恢复播放。");
                paused = pauseOnStart;
                Proof("共享后播放", paused ? "按指令保持暂停" : "已自动继续播放");
            }
            Send("notice", request.Preview ? "已打开全屏播放器" : "Oopz 已开始共享桌面播放器");
            if (verification is { AutoSend: true } && scope.ChatAddress is { } address)
                Proof("共享中发送帮助测试", await backend.Send(address, "%帮助"));
        }
        catch (OperationCanceledException) { service = "放映已取消"; }
        catch (Exception error)
        {
            if (!broadcast && verification is null) { player?.Close(); player = null; nowPlaying = ""; }
            service = error.Message;
            Proof("链路中断", service);
            Send("error", service);
        }
        finally { playback.Dispose(); playback = null; busy = false; SendStatus(); }
    }

    async Task Stop(bool clearQueue = false)
    {
        if (clearQueue) requests.Clear();
        pauseOnStart = false;
        var operation = ending ??= FinishPlayback();
        try { await operation; }
        finally { if (ending == operation) ending = null; SendStatus(); }
    }

    async Task FinishPlayback()
    {
        playback?.Cancel();
        if (starting is not null) await starting;
        if (broadcast)
        {
            if (OopzDesktop.HasProcess)
            {
                var state = await Desktop("stop", broadcastSettings ?? settings);
                if (!state.Ok)
                {
                    if (player is { IsDisposed: false } && await player.SetPaused(true)) paused = true;
                    throw new InvalidOperationException(state.Message);
                }
                Proof("结束共享", state.Message);
            }
            broadcast = false;
            broadcastSettings = null;
        }
        player?.Close();
        player = null;
        nowPlaying = "";
        paused = false;
        service = "放映已结束";
    }

    async Task<OopzResult> Desktop(string action, AppSettings scope, IntPtr window = default, CancellationToken stop = default, bool locateDomain = false, bool readOnly = false)
    {
        await desktop.WaitAsync(stop);
        try { return await OopzDesktop.Run(action, scope, window, locateDomain: locateDomain, readOnly: readOnly); }
        finally { desktop.Release(); }
    }

    void SendStatus() => Send("status", new { client = OopzDesktop.HasProcess, window = OopzDesktop.IsRunning,
        commandConnected = backend.Connected, commandAccountId = backend.AccountId, commandStatus = backend.Status,
        path = OopzDesktop.Find(settings), service, nowPlaying, busy, broadcast, paused, queued = requests.Count });
    void Send(string type, object value) => ui.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type, value }, Json));
    void Proof(string phase, string detail)
    {
        if (verification is null) return;
        Directory.CreateDirectory(files.Root);
        File.AppendAllText(Path.Combine(files.Root, "live-proof.jsonl"), JsonSerializer.Serialize(new { time = DateTimeOffset.Now, phase, detail }, Json) + Environment.NewLine);
    }
}

sealed record OopzDomain(string Id, string Name, string[] TextChannels, string[] VoiceChannels);
sealed record OopzResult(bool Ok, string Message, string[] Commands, OopzDomain[]? Domains = null, string? AccountId = null);

static class OopzDesktop
{
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);

    static readonly int DesktopSession = CurrentSession();
    static int CurrentSession() { using var process = Process.GetCurrentProcess(); return process.SessionId; }

    static bool Any(Process[] processes, Func<Process, bool> predicate)
    {
        try { return processes.Any(process => !process.HasExited && process.SessionId == DesktopSession && predicate(process)); }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    public static bool HasProcess => Any(Process.GetProcessesByName("oopz"), _ => true);

    public static bool IsRunning
    {
        get
        {
            return Any(Process.GetProcessesByName("oopz"), process => process.MainWindowHandle != IntPtr.Zero);
        }
    }

    public static string Find(AppSettings settings)
    {
        if (settings.ClientPath.Length > 0) return settings.ClientPath;
        var processes = Process.GetProcessesByName("oopz");
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    if (process.SessionId != DesktopSession) continue;
                    if (process.MainModule?.FileName is not { } processPath) continue;
                    var launcher = Path.Combine(Path.GetDirectoryName(processPath)!, "oopz-runner.exe");
                    if (File.Exists(launcher)) return launcher;
                    if (File.Exists(processPath)) return processPath;
                }
                catch (System.ComponentModel.Win32Exception) { }
                catch (InvalidOperationException) { }
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
        return new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Oopz", "oopz-runner.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Oopz", "oopz-runner.exe")
        }.FirstOrDefault(File.Exists) ?? "";
    }

    public static void Open(AppSettings settings, bool activate)
    {
        if (IsRunning)
        {
            if (activate)
            {
                Any(Process.GetProcessesByName("oopz"), process =>
                {
                    var window = process.MainWindowHandle;
                    if (window == IntPtr.Zero) return false;
                    if (IsIconic(window)) ShowWindowAsync(window, 9);
                    SetForegroundWindow(window);
                    return true;
                });
            }
            return;
        }
        var path = Find(settings);
        if (!File.Exists(path) || Path.GetFileName(path).ToLowerInvariant() is not ("oopz-runner.exe" or "oopz.exe")) throw new InvalidOperationException("请在 Oopz 管理中设置客户端路径。");
        Process.Start(new ProcessStartInfo(path) { WorkingDirectory = Path.GetDirectoryName(path), UseShellExecute = true })?.Dispose();
    }

    public static void Minimize()
    {
        if (!Any(Process.GetProcessesByName("oopz"), process => process.MainWindowHandle != IntPtr.Zero && ShowWindowAsync(process.MainWindowHandle, 6)))
            throw new InvalidOperationException("当前没有可最小化的 Oopz 窗口。");
    }

    public static void CloseWindow() => Any(Process.GetProcessesByName("oopz"), process => process.CloseMainWindow());

    public static async Task EnsureWindow(AppSettings settings, CancellationToken stop)
    {
        if (IsRunning) return;
        Open(settings, activate: false);
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(950, stop);
            if (IsRunning) return;
        }
        throw new InvalidOperationException("等待 Oopz 桌面客户端启动超时。");
    }

    public static async Task Exit(AppSettings settings)
    {
        CloseWindow();
        for (var attempt = 0; attempt < 6; attempt++)
        {
            if (!HasProcess) return;
            await Task.Delay(250);
        }
        var folder = Path.GetDirectoryName(Find(settings));
        var processes = Process.GetProcessesByName("oopz");
        try
        {
            foreach (var process in processes)
            {
                if (process.HasExited || process.SessionId != DesktopSession || process.MainModule?.FileName is not { } path) continue;
                if (!string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase)) continue;
                process.Kill();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(4));
            }
        }
        finally { foreach (var process in processes) process.Dispose(); }
        if (HasProcess) throw new InvalidOperationException("尚未确认 Oopz 进程已退出。");
    }

    public static async Task<OopzResult> Run(string action, AppSettings settings, IntPtr player = default, bool locateDomain = false, bool readOnly = false)
    {
        var command = "& ([scriptblock]::Create([IO.File]::ReadAllText($env:OOPZ_PROJECTION_SCRIPT)))";
        var info = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var token in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)) }) info.ArgumentList.Add(token);
        info.Environment["OOPZ_PROJECTION_SCRIPT"] = Path.Combine(AppContext.BaseDirectory, "automation", "oopz.ps1");
        info.Environment["OOPZ_PROJECTION_CONTEXT"] = JsonSerializer.Serialize(new { action, settings, player = player.ToInt64(), locateDomain, readOnly });
        using var process = Process.Start(info) ?? throw new InvalidOperationException("无法启动 Oopz 桌面脚本。");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(action == "scan" ? 12 : 35));
            var text = await output;
            await error;
            return JsonSerializer.Deserialize<OopzResult>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new(false, "Oopz 桌面脚本没有返回可用状态。", []);
        }
        catch (JsonException) { return new(false, "Oopz 桌面脚本没有返回可用状态。", []); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
