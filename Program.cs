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
        var verify = command is { Length: > 0 } ? new LiveVerification(command, url) : null;
        var browserData = verify is null ? null : Option("--browser-data");
        Application.Run(new Dashboard(new AppFiles(root, browserData), verify));
    }
}

sealed record LiveVerification(string Command, string? MediaUrl);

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
    string[]? previous;
    BrowserWindow? player;
    BrowserWindow? embeddedOopz;
    Task? embeddedOpening;
    Site? currentSite;
    AppSettings settings;
    bool scanning;
    bool busy;
    bool broadcast;
    bool paused;
    bool pauseOnStart;
    bool closing;
    bool exitRequested;
    bool clientPaused;
    bool embeddedReady;
    bool discovering;
    DateTimeOffset nextClientLaunch;
    DateTimeOffset nextDomainLookup;
    DateTimeOffset nextDiscovery;
    bool verificationClaimed;
    AppSettings? broadcastSettings;
    string service = "正在启动";
    string nowPlaying = "";
    CancellationTokenSource? playback;
    Task? starting;
    Task? ending;
    readonly SemaphoreSlim desktop = new(1);

    public Dashboard(AppFiles files, LiveVerification? verification)
    {
        this.files = files;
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
            if (settings.StartInTray && settings.Configured) WindowState = FormWindowState.Minimized;
        };
        timer.Tick += async (_, _) => await Tick();
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) Hide(); };
        FormClosing += CloseDashboard;
        FormClosed += (_, _) => { tray.Dispose(); menu.Dispose(); timer.Dispose(); playback?.Cancel(); player?.Close(); embeddedOopz?.Dispose(); };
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
                    files.Save(next);
                    if (next.Domain != settings.Domain || next.TextChannel != settings.TextChannel || next.AutoStart != settings.AutoStart || next.EmbeddedListening != settings.EmbeddedListening) previous = null;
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
                    clientPaused = false;
                    OopzDesktop.Open(settings, activate: true);
                    service = "正在检查 Oopz";
                    SendStatus();
                    break;
                case "login-oopz":
                    await OpenEmbeddedOopz(show: true);
                    SendStatus();
                    break;
                case "discover-rooms": await DiscoverRooms(); break;
                case "minimize-client":
                    clientPaused = true;
                    OopzDesktop.Minimize();
                    service = "Oopz 已最小化，监听已暂停";
                    SendStatus();
                    break;
                case "close-client":
                case "quit-client":
                    clientPaused = true;
                    if (broadcast || busy) await Stop(clearQueue: true);
                    if (Read(root, "action") == "quit-client") await OopzDesktop.Exit(settings);
                    else OopzDesktop.CloseWindow();
                    service = "Oopz 已关闭，监听已暂停";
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
            if (clientPaused && !settings.EmbeddedListening) { SendStatus(); return; }
            if (!settings.Configured)
            {
                if (Visible && DateTimeOffset.UtcNow >= nextDiscovery) await DiscoverRooms();
                service = "请先设置放映频道";
                SendStatus();
                return;
            }
            if (!settings.AutoStart) { service = "监听已暂停"; SendStatus(); return; }
            var locateDomain = DateTimeOffset.UtcNow >= nextDomainLookup;
            if (locateDomain) nextDomainLookup = DateTimeOffset.UtcNow.AddSeconds(18);
            var scope = settings;
            OopzResult scan;
            if (scope.EmbeddedListening)
            {
                await OpenEmbeddedOopz(show: false);
                scan = await embeddedOopz!.InspectOopz(scope, locateDomain);
                embeddedReady = scan.Ok;
            }
            else
            {
                if (!OopzDesktop.IsRunning)
                {
                    if (DateTimeOffset.UtcNow < nextClientLaunch) return;
                    nextClientLaunch = DateTimeOffset.UtcNow.AddSeconds(12);
                    OopzDesktop.Open(scope, activate: false);
                }
                if (desktop.CurrentCount == 0) return;
                scan = await Desktop("scan", scope, locateDomain: locateDomain);
            }
            if (scope != settings) return;
            if (!scan.Ok) { previous = null; service = scan.Message; Proof("等待频道", service); SendStatus(); return; }
            service = scan.Message;
            if (verification is not null && !verificationClaimed)
            {
                var exact = scan.Commands.Select(ProjectionCommand.Parse).FirstOrDefault(item => item?.Kind == CommandKind.Request && EquivalentCommand(item.Title, verification.Command));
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
            if (verification is not null) { SendStatus(); return; }
            var added = previous is null ? [] : ProjectionCommand.NewLines(previous, scan.Commands).ToArray();
            previous = scan.Commands;
            foreach (var line in added)
            {
                if (scope != settings) break;
                if (ProjectionCommand.Parse(line) is not { } command) continue;
                try { await HandleCommand(command, scope); }
                catch (Exception error) { service = error.Message; Send("error", service); }
            }
            StartNext();
            SendStatus();
        }
        catch (Exception e) { service = e.Message; SendStatus(); }
        finally { scanning = false; }
    }

    async Task HandleCommand(ProjectionCommand command, AppSettings scope)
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
                await OpenEmbeddedOopz(show: false);
                await embeddedOopz!.ReplyOopz(scope, ProjectionCommand.HelpText);
                Send("notice", "已确认帮助回复出现在 Oopz 网页频道。");
                break;
        }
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

    async Task OpenEmbeddedOopz(bool show)
    {
        var address = new Uri(VideoSite.OopzWeb.Home + (show ? "#/login" : ""));
        if (embeddedOopz is null || embeddedOopz.IsDisposed)
        {
            var window = new BrowserWindow(files, VideoSite.OopzWeb, login: true) { ShowInTaskbar = show };
            window.FormClosing += (_, args) =>
            {
                if (args.CloseReason != CloseReason.UserClosing) return;
                args.Cancel = true;
                window.Hide();
                nextDiscovery = DateTimeOffset.MinValue;
                nextDomainLookup = DateTimeOffset.MinValue;
            };
            if (show) window.PresentLogin();
            embeddedOopz = window;
            embeddedOpening = window.Open(address);
        }
        else if (show && !embeddedOopz.Visible)
        {
            var window = embeddedOopz;
            var opening = embeddedOpening!;
            window.ShowInTaskbar = true;
            window.PresentLogin();
            // A fresh document releases the page semantics enabled by background monitoring.
            embeddedOpening = ReloadForLogin();

            async Task ReloadForLogin()
            {
                await opening;
                await window.Open(address, freshDocument: true);
            }
        }
        try
        {
            await embeddedOpening!;
            if (show && embeddedOopz.Visible) embeddedOopz.PresentLogin();
        }
        catch
        {
            embeddedOopz.Dispose();
            embeddedOopz = null;
            throw;
        }
    }

    async Task DiscoverRooms()
    {
        if (discovering) return;
        discovering = true;
        nextDiscovery = DateTimeOffset.UtcNow.AddSeconds(8);
        try
        {
            if (embeddedOopz is { Visible: true })
            {
                Send("directory", new OopzResult(false, "登录后请收起内置 Oopz 窗口，再识别频道。", []));
                return;
            }
            OopzResult? result = null;
            if (embeddedOopz is { IsDisposed: false })
            {
                try { result = await embeddedOopz.InspectOopz(settings, locate: false, discover: true); }
                catch (Exception) { }
            }
            if (result?.Domains is not { Length: > 0 } && OopzDesktop.IsRunning)
            {
                var detected = await Desktop("discover", settings, readOnly: true);
                if (result is null || detected.Ok) result = detected;
            }
            Send("directory", result ?? new OopzResult(false, "先登录内置 Oopz 并打开要使用的域。", []));
        }
        finally { discovering = false; }
    }

    static bool EquivalentCommand(string left, string right) => string.Concat(left.Normalize().Where(c => !char.IsWhiteSpace(c))) == string.Concat(right.Normalize().Where(c => !char.IsWhiteSpace(c)));

    void Enqueue(ProjectionRequest request)
    {
        if (!request.Preview && !settings.Configured) throw new InvalidOperationException("请先在 Oopz 管理中保存域和频道。");
        if (!request.Preview && clientPaused && !settings.EmbeddedListening) throw new InvalidOperationException("Oopz 自动控制已暂停，请先启动或恢复客户端。");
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
            var resolved = VideoSite.Resolve(request.VerifiedUrl ?? request.Title, request.Site);
            if (request.RequireSite && resolved.Site.Key != request.Site) throw new InvalidOperationException("播放链接与指令指定的视频来源不符。");
            if (player is null || player.IsDisposed || currentSite != resolved.Site)
            {
                player?.Close();
                player = new BrowserWindow(files, resolved.Site, login: false);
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
                await OopzDesktop.EnsureWindow(scope, token);
                var share = await Desktop("share", scope, player.Handle, token, locateDomain: true);
                if (!share.Ok) throw new InvalidOperationException(share.Message);
                Proof("进房并共享", share.Message);
                broadcast = true;
                broadcastSettings = scope;
            }
            token.ThrowIfCancellationRequested();
            if (paused != pauseOnStart && await player.SetPaused(pauseOnStart)) paused = pauseOnStart;
            Send("notice", request.Preview ? "已打开全屏播放器" : "Oopz 已开始共享桌面播放器");
        }
        catch (OperationCanceledException) { service = "放映已取消"; }
        catch (Exception error)
        {
            if (!broadcast) { player?.Close(); player = null; nowPlaying = ""; }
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

    void SendStatus() => Send("status", new { client = OopzDesktop.HasProcess, window = OopzDesktop.IsRunning, clientPaused, embeddedReady, path = OopzDesktop.Find(settings), service, nowPlaying, busy, broadcast, paused, queued = requests.Count });
    void Send(string type, object value) => ui.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type, value }, Json));
    void Proof(string phase, string detail)
    {
        if (verification is null) return;
        Directory.CreateDirectory(files.Root);
        File.AppendAllText(Path.Combine(files.Root, "live-proof.jsonl"), JsonSerializer.Serialize(new { time = DateTimeOffset.Now, phase, detail }, Json) + Environment.NewLine);
    }
}

sealed record OopzDomain(string Id, string Name, string[] TextChannels, string[] VoiceChannels);
sealed record OopzResult(bool Ok, string Message, string[] Commands, OopzDomain[]? Domains = null, int MatchingReplies = 0);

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
