using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using VideoSite = Site;

sealed class BrowserWindow : Form
{
    readonly AppFiles files;
    readonly Site site;
    readonly bool login;
    readonly WebView2 view = new() { Dock = DockStyle.Fill };
    bool full;
    string? activeMediaPath;
    string audioToken = Guid.NewGuid().ToString("N");
    readonly System.Windows.Forms.Timer audioTimer = new() { Interval = 1000 };
    NativeAudioOutput? audio;
    bool checkingAudio;
    bool browserClosed;
    DateTime? audioUnhealthySince;
    string? audioError;
    public event Action<string>? AudioFailed;
    readonly string automation = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "automation", "player.js"));
    readonly string audioScript = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "automation", "audio.js"));
    readonly string audioWorklet = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "automation", "audio-worklet.js"));
    public BrowserWindow(AppFiles files, Site site, bool login)
    {
        (this.files, this.site, this.login) = (files, site, login);
        Text = login ? "Oopz放映员 · " + site.Name + "登录" : "Oopz放映员 · 播放器";
        WindowState = FormWindowState.Maximized;
        Icon = Program.BrandIcon;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape && full) FullScreen(false); };
        Controls.Add(view);
        audioTimer.Tick += async (_, _) =>
        {
            if (checkingAudio || audio is null || browserClosed || IsDisposed || view.CoreWebView2 is null) return;
            checkingAudio = true;
            try
            {
                var connected = await ConnectAudio();
                if (browserClosed || IsDisposed || audio is null) return;
                if (connected && audioError is null && DateTime.UtcNow - audio.LastPacketUtc < TimeSpan.FromSeconds(3)) audioUnhealthySince = null;
                else
                {
                    audioUnhealthySince ??= DateTime.UtcNow;
                    if (DateTime.UtcNow - audioUnhealthySince > TimeSpan.FromSeconds(5)) throw new InvalidOperationException();
                }
            }
            catch (Exception)
            {
                if (browserClosed || IsDisposed) return;
                audioError = "播放器音频连接中断，已暂停影片，请重新点播。";
                audioTimer.Stop();
                try { await Run("pause"); } catch (Exception) { }
                if (!browserClosed && !IsDisposed) AudioFailed?.Invoke(audioError);
            }
            finally { checkingAudio = false; }
        };
        FormClosed += (_, _) =>
        {
            browserClosed = true; audioTimer.Stop(); audioTimer.Dispose();
            try { audio?.Dispose(); } catch (InvalidOperationException) { }
            audio = null;
        };
    }

    public async Task Open(Uri address, bool freshDocument = false)
    {
        activeMediaPath = null;
        audioTimer.Stop();
        audioToken = Guid.NewGuid().ToString("N");
        audio?.Reset();
        if (!site.Allows(address, login)) throw new InvalidOperationException("该地址不属于当前视频源。");
        if (view.CoreWebView2 is null)
        {
            _ = view.Handle;
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: files.BrowserData(site.Key))
                .WaitAsync(TimeSpan.FromSeconds(25));
            await view.EnsureCoreWebView2Async(environment);
            var browser = view.CoreWebView2 ?? throw new InvalidOperationException("播放器初始化失败。");
            Configure(browser, environment);
            browser.ContainsFullScreenElementChanged += (_, _) => FullScreen(browser.ContainsFullScreenElement);
        }
        if (full) FullScreen(false);
        if (freshDocument && login) await Navigate("about:blank");
        await Navigate(address.AbsoluteUri);

        async Task Navigate(string url)
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Navigated(object? sender, CoreWebView2NavigationCompletedEventArgs e) => completion.TrySetResult(e.IsSuccess);
            view.CoreWebView2.NavigationCompleted += Navigated;
            try
            {
                view.CoreWebView2.Navigate(url);
                if (!await completion.Task.WaitAsync(TimeSpan.FromSeconds(35))) throw new InvalidOperationException("网页加载失败，请检查网络和登录状态。");
            }
            finally { view.CoreWebView2.NavigationCompleted -= Navigated; }
        }
    }

    void Configure(CoreWebView2 web, CoreWebView2Environment environment)
    {
        web.Settings.AreHostObjectsAllowed = false;
        web.Settings.IsWebMessageEnabled = !login;
        if (!login) web.WebMessageReceived += ReceiveAudio;
        web.Settings.IsPasswordAutosaveEnabled = false;
        web.Settings.IsGeneralAutofillEnabled = false;
        web.DownloadStarting += (_, e) => e.Cancel = true;
        web.NavigationStarting += (_, e) => e.Cancel = !CanNavigate(e.Uri);
        web.NewWindowRequested += async (_, e) =>
        {
            e.Handled = true;
            if (!CanNavigate(e.Uri)) return;
            if (!login) { web.Navigate(e.Uri); return; }
            var deferral = e.GetDeferral();
            Form? dialog = null;
            try
            {
                dialog = new Form { Text = site.Name + "官方登录", Width = 880, Height = 700, StartPosition = FormStartPosition.CenterParent };
                var child = new WebView2 { Dock = DockStyle.Fill };
                dialog.Controls.Add(child);
                dialog.Show(this);
                await child.EnsureCoreWebView2Async(environment);
                Configure(child.CoreWebView2, environment);
                child.CoreWebView2.WindowCloseRequested += (_, _) => dialog.Close();
                e.NewWindow = child.CoreWebView2;
            }
            catch (Exception) { dialog?.Close(); }
            finally { deferral.Complete(); }
        };
    }

    bool CanNavigate(string raw) => login && raw == "about:blank" || Uri.TryCreate(raw, UriKind.Absolute, out var address) &&
        site.Allows(address, login);

    async Task<JsonElement> Run(string action, string argument = "")
    {
        var inputs = JsonSerializer.Serialize(new { action, argument, site = site.Key });
        return await Evaluate($"({automation})({inputs})");
    }

    async Task<JsonElement> Evaluate(string expression)
    {
        var response = await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new
        {
            expression, userGesture = true, returnByValue = true, awaitPromise = true
        })).WaitAsync(TimeSpan.FromSeconds(8));
        using var json = JsonDocument.Parse(response);
        if (json.RootElement.TryGetProperty("result", out var result) && result.TryGetProperty("value", out var value)) return value.Clone();
        return JsonSerializer.SerializeToElement<object?>(null);
    }

    public async Task<string> Play(string request, bool search, CancellationToken stop)
    {
        if (search)
        {
            var selected = false;
            for (var attempt = 0; attempt < 8; attempt++)
            {
                await Task.Delay(1000, stop);
                var result = await Run("select", request);
                if (result.ValueKind == JsonValueKind.String && result.GetString() == "selected") { selected = true; break; }
            }
            if (!selected) throw new InvalidOperationException("未找到相关视频。可以换一个片名或使用播放链接。");
            await Task.Delay(2500, stop);
        }
        for (var attempt = 0; attempt < 23; attempt++)
        {
            stop.ThrowIfCancellationRequested();
            var first = await Run("state");
            if (Playing(first)) break;
            // Let a site's normal advertisement or login prompt resolve before touching programme controls.
            if (attempt is 1 or 12 && !Flag(first, "ad")) await Run("play");
            if (attempt == 22) throw new InvalidOperationException(site.Name + "未确认正片开播，请检查登录、片源或会员权限。");
            await Task.Delay(2650, stop);
        }
        await PreferQuality(stop);
        await Run("sound");
        audio ??= new NativeAudioOutput();
        audioError = null;
        var packets = audio.InputPackets;
        var signalPackets = audio.SignalPackets;
        if (!await ConnectAudio()) throw new InvalidOperationException(audioError = "未能连接播放器声音输出。");
        for (var attempt = 0; attempt < 20 && audio.InputPackets == packets; attempt++) await Task.Delay(100, stop);
        if (audio.InputPackets == packets || audioError is not null) throw new InvalidOperationException(audioError ??= "播放器尚未输出有效音轨数据，当前片源可能不支持程序声音共享。");
        audioUnhealthySince = null;
        audioTimer.Start();
        await Run("fill");
        for (var attempt = 0; attempt < 12; attempt++)
        {
            await Task.Delay(100, stop);
            if (view.CoreWebView2.ContainsFullScreenElement && Flag(await Run("state"), "fills")) break;
            // A separate user-gesture evaluation lets the native Fullscreen API recover
            // when a site's button did not enter playback fullscreen.
            if (attempt == 3) await Run("fullscreen");
        }
        var firstSample = await Run("state");
        await Task.Delay(1100, stop);
        var secondSample = await Run("state");
        if (!view.CoreWebView2.ContainsFullScreenElement || !Playing(secondSample) || Number(secondSample, "time") <= Number(firstSample, "time") || !Flag(secondSample, "fills"))
            throw new InvalidOperationException("未确认画面全屏且播放进度在前进，已暂停共享步骤。");
        if (Flag(secondSample, "muted") || Number(secondSample, "volume") <= 0)
            throw new InvalidOperationException("播放器仍处于静音状态，已暂停共享步骤。");
        await Run("arm-end");
        activeMediaPath = view.Source?.AbsolutePath;
        var height = Number(secondSample, "height");
        var format = height > 0 ? $"{site.Name} · {height:0}p" : site.Name;
        return audio.SignalPackets > signalPackets ? format : format + " · 音频信号待确认";
    }

    async Task ShowQuality(CancellationToken stop)
    {
        var quality = await Run("quality-anchor");
        if (quality.ValueKind == JsonValueKind.Object)
        {
            await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
            {
                type = "mouseMoved", x = Number(quality, "x"), y = Number(quality, "y")
            }));
            await Task.Delay(290, stop);
        }
    }

    async Task<bool> ConnectAudio()
    {
        var inputs = JsonSerializer.Serialize(new { token = audioToken, worklet = audioWorklet });
        return (await Evaluate($"({audioScript})({inputs})")).ValueKind == JsonValueKind.True;
    }

    void ReceiveAudio(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (audio is null || !Uri.TryCreate(e.Source, UriKind.Absolute, out var origin) || !site.Allows(origin, login: false)) return;
        if (!NativeAudioPacket.TryParse(e.WebMessageAsJson, audioToken, out var bytes, out var hasInput)) return;
        try { audio.Write(bytes, hasInput); }
        catch (InvalidOperationException) { audioError = "播放器本地音频输出失败。"; }
    }

    async Task PreferQuality(CancellationToken stop)
    {
        try
        {
            await ShowQuality(stop);
            var expectedHeight = Number(await Run("quality"), "target");
            if (expectedHeight <= 0) return;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                await Task.Delay(1000, stop);
                if (Number(await Run("state"), "height") == expectedHeight) return;
            }
        }
        catch (Exception error) when (error is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        stop.ThrowIfCancellationRequested();
        // Quality is a preference; playback/fullscreen/audio are verified independently.
        try { await ShowQuality(stop); await Run("quality-auto"); }
        catch (Exception error) when (error is TimeoutException or InvalidOperationException or System.Runtime.InteropServices.COMException) { }
    }

    static bool Playing(JsonElement value) => Flag(value, "playing") && !Flag(value, "ad");
    public async Task<bool> SetPaused(bool pause) => (pause || audioError is null) &&
        (await Run(pause ? "pause" : "resume")).ValueKind == JsonValueKind.True;
    public async Task<bool> Ended() => activeMediaPath is not null && view.CoreWebView2 is not null &&
        (view.Source?.AbsolutePath != activeMediaPath || Flag(await Run("state"), "ended"));
    static bool Flag(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.True;
    static double Number(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var item) && item.TryGetDouble(out var number) ? number : 0;

    void FullScreen(bool enabled)
    {
        if (full == enabled) return;
        full = enabled;
        var screen = Screen.FromControl(this).Bounds;
        WindowState = FormWindowState.Normal;
        FormBorderStyle = enabled ? FormBorderStyle.None : FormBorderStyle.Sizable;
        if (enabled) Bounds = screen;
        else WindowState = FormWindowState.Maximized;
    }
}
