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
    public static Version Version { get; } = typeof(Program).Assembly.GetName().Version ?? new(0, 0, 0);
#if PORTABLE_BUILD
    public static bool IsPortable => true;
#else
    public static bool IsPortable => false;
#endif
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
        var openOopzLogin = args.Contains("--oopz-login", StringComparer.Ordinal);
        using var dashboard = new Dashboard(new AppFiles(root, browserData), verify, openOopzLogin);
        using var context = new ApplicationContext();
        dashboard.FormClosed += (_, _) => context.ExitThread();
        void StartDashboard(object? sender, EventArgs e)
        {
            Application.Idle -= StartDashboard;
            dashboard.Start(openOopzLogin);
        }
        Application.Idle += StartDashboard;
        try { Application.Run(context); }
        finally { Application.Idle -= StartDashboard; }
    }
}

sealed record LiveVerification(string Command, string? MediaUrl, bool AutoSend = false, bool AudioProbe = false)
{
    public string Message => Command.TrimStart().StartsWith('%') ? Command : "%点播 " + Command;
}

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
    readonly Queue<(OopzChatAddress Address, string Text)> channelReplies = new();
    readonly OopzCredentialStore oopzCredentials;
    readonly DiagnosticLog diagnostics;
    readonly PortableUpdate updater = new();
    readonly CancellationTokenSource lifetime = new();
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
    bool sendingReplies;
    bool selfChecking;
    Task? selfCheckTask;
    DateTimeOffset? selfCheckedAt;
    SelfCheckItem[] selfCheck = [];
    bool checkingUpdate;
    PortableUpdateRelease? availableUpdate;
    string updateMessage = "等待检查更新";
    DateTimeOffset nextDiscovery;
    bool verificationClaimed;
    AppSettings? playbackClient;
    string service = "正在启动";
    (string Message, string Detail)? listenerIssue;
    string nowPlaying = "";
    ProjectionRequest? currentRequest;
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
        diagnostics = new(files.Root);
        backend = new(commandProfile, oopzCredentials, diagnostics);
        this.verification = verification;
        settings = files.Load();
        Text = "Oopz放映员";
        var desktopArea = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(1280, 800);
        var restoredSize = new Size(Math.Min(1280, desktopArea.Width * 9 / 10), Math.Min(840, desktopArea.Height * 9 / 10));
        MinimumSize = new Size(Math.Min(650, restoredSize.Width), Math.Min(500, restoredSize.Height));
        StartPosition = FormStartPosition.CenterScreen;
        Size = restoredSize;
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
        };
        timer.Tick += async (_, _) => await Tick();
        Resize += (_, _) => { if (WindowState == FormWindowState.Minimized) Hide(); };
        FormClosing += CloseDashboard;
        FormClosed += async (_, _) =>
        {
            closing = true;
            lifetime.Cancel();
            updater.Dispose();
            lifetime.Dispose();
            tray.Dispose(); menu.Dispose(); timer.Dispose(); playback?.Cancel(); player?.Close();
            await backend.DisposeAsync();
        };
    }

    public void Start(bool openOopzLogin)
    {
        if (settings.StartInTray && !openOopzLogin)
            _ = Handle; // Keep a hidden handle so closing from the tray runs the normal shutdown path.
        else
            RestoreDashboard();

        service = !settings.Configured ? "请先设置放映频道" : settings.AutoStart ? "正在检查 Oopz" : "监听已暂停";
        diagnostics.Write("info", "应用", $"放映员 {Program.Version.ToString(3)} 已启动。", service);
        timer.Start();
        if (verification is null)
        {
            _ = RunSelfCheck();
            _ = CheckForUpdates(automatic: true);
        }
    }

    void RestoreDashboard() { WindowState = FormWindowState.Maximized; Show(); Activate(); }

    async void CloseDashboard(object? sender, FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !exitRequested)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        if ((!broadcast && !busy && playbackClient is null && !selfChecking) || closing || e.CloseReason == CloseReason.WindowsShutDown) return;
        e.Cancel = true;
        closing = true;
        timer.Stop();
        try
        {
            if (selfCheckTask is { } check) await check;
            await Stop(clearQueue: true);
        }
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
                case "init":
                    SendSettings(); SendStatus(); SendSelfCheck(); SendUpdate();
                    break;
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
                    await PrepareDesktop(settings, lifetime.Token, activate: true);
                    service = "正在检查 Oopz";
                    SendStatus();
                    break;
                case "login-oopz":
                    await ConfigureOopzCredentials();
                    break;
                case "identify-b":
                    if (busy || broadcast || playbackClient is not null || ending is not null)
                        throw new InvalidOperationException("请在放映结束后识别或切换放映账号。");
                    var scope = settings;
                    var account = await PrepareDesktop(scope, lifetime.Token, identify: true);
                    if (account == await backend.PublicAccountId(lifetime.Token)) throw new InvalidOperationException("客户端与指令账号是同一个账号，请先在客户端切换为另一个放映账号。");
                    if (busy || broadcast || playbackClient is not null || scope.ClientPath != settings.ClientPath)
                        throw new InvalidOperationException("放映已开始或客户端路径已改变，请稍后重新识别。");
                    settings = (settings with { BroadcastAccountId = account! }).Validate(requireChannel: false);
                    files.Save(settings); SendSettings();
                    Send("notice", "已绑定当前客户端为放映账号：" + account);
                    break;
                case "discover-rooms": await DiscoverRooms(true); break;
                case "minimize-client":
                    OopzDesktop.Minimize();
                    service = "Oopz 桌面客户端已最小化";
                    SendStatus();
                    break;
                case "close-client":
                case "quit-client":
                    if (broadcast || busy || playbackClient is not null) await Stop(clearQueue: true);
                    await desktop.WaitAsync(lifetime.Token);
                    try
                    {
                        if (Read(root, "action") == "quit-client") await OopzDesktop.Exit(settings);
                        else OopzDesktop.CloseWindow();
                    }
                    finally { desktop.Release(); }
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
                case "self-check": await RunSelfCheck(); break;
                case "diagnostics": Send("diagnostics", diagnostics.Read()); break;
                case "check-updates": await CheckForUpdates(automatic: false); break;
                case "install-update": await InstallUpdate(); break;
                case "refresh": await Tick(); SendStatus(); break;
            }
        }
        catch (Exception error) { Send("error", error.Message); }
    }

    static string Read(JsonElement payload, string key) => payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    static bool ReadFlag(JsonElement payload, string key) => payload.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.True;

    void SendSettings() => Send("settings", new { settings, configured = settings.Configured, startupEnabled = WindowsStartup.IsEnabled() });

    void SendUpdate() => Send("update", new { version = Program.Version.ToString(3), message = updateMessage,
        checking = checkingUpdate, available = availableUpdate is not null, canInstall = Program.IsPortable });

    async Task CheckForUpdates(bool automatic)
    {
        if (closing || checkingUpdate) return;
        checkingUpdate = true;
        updateMessage = "正在检查更新";
        SendUpdate();
        var token = lifetime.Token;
        try
        {
            if (automatic && PortableUpdate.TakeFailure(files.Root) is { } failure)
                Send("error", failure);
            availableUpdate = await updater.CheckAsync(Program.Version, token);
            if (closing || token.IsCancellationRequested) return;
            updateMessage = availableUpdate is null ? "当前已是最新版本" : $"可更新到 {availableUpdate.Tag}";
            if (availableUpdate is not null)
            {
                if (!Program.IsPortable) updateMessage += "。请通过 GitHub 下载便携版。";
                else if (automatic && !Visible) tray.ShowBalloonTip(4500, Text, updateMessage, ToolTipIcon.Info);
                else if (automatic) Send("notice", updateMessage + "，可在设置中下载。");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { updateMessage = $"检查更新失败。{error.Message}"; }
        finally
        {
            checkingUpdate = false;
            if (!closing) SendUpdate();
        }
    }

    bool CanRestartForUpdate => !busy && !broadcast && !selfChecking && playbackClient is null && ending is null && requests.Count == 0 &&
        (currentRequest is null || player is null || player.IsDisposed) && !authenticating;

    async Task InstallUpdate()
    {
        if (closing || checkingUpdate || !Program.IsPortable || availableUpdate is not { } release) return;
        if (!CanRestartForUpdate)
        {
            updateMessage = "请在放映结束、列队清空后更新。";
            SendUpdate();
            return;
        }
        checkingUpdate = true;
        try
        {
            if (MessageBox.Show(this, $"下载 {release.Tag} 并重启 Oopz 放映员？", Text,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK || closing) return;
            if (!CanRestartForUpdate)
            {
                updateMessage = "请在放映结束、列队清空后更新。";
                return;
            }
            updateMessage = $"正在下载并校验 {release.Tag}";
            SendUpdate();
            var token = lifetime.Token;
            using var staged = await updater.StageAsync(release, Program.ExecutablePath, token);
            if (closing || token.IsCancellationRequested) return;
            if (!CanRestartForUpdate)
            {
                updateMessage = "检测到放映活动，请结束后再更新。";
                return;
            }
            staged.Launch(files.Root);
            closing = true;
            exitRequested = true;
            timer.Stop();
            Close();
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception error) { updateMessage = $"更新失败。{error.Message}"; }
        finally
        {
            checkingUpdate = false;
            if (!closing) SendUpdate();
        }
    }

    void SendSelfCheck() => Send("self-check", new { running = selfChecking, checkedAt = selfCheckedAt, items = selfCheck });

    Task RunSelfCheck()
    {
        if (selfChecking || closing) return Task.CompletedTask;
        if (busy || broadcast || playbackClient is not null || ending is not null)
        {
            Send("notice", "请在放映结束后运行自检。");
            return Task.CompletedTask;
        }
        return selfCheckTask = CheckConfiguration();
    }

    async Task CheckConfiguration()
    {
        selfChecking = true;
        SendSelfCheck();
        var scope = settings;
        try
        {
            var path = OopzDesktop.Find(scope);
            var pathReady = File.Exists(path) && Path.GetFileName(path).ToLowerInvariant() is "oopz-runner.exe" or "oopz.exe";
            var items = new List<SelfCheckItem>
            {
                new("客户端路径", pathReady, pathReady ? path : "未找到有效路径。请在 Oopz 管理中设置客户端路径。")
            };
            await CheckDesktop(scope, items, lifetime.Token);

            var bound = !string.IsNullOrEmpty(scope.BroadcastAccountId);
            var sameAccount = bound && scope.BroadcastAccountId == backend.AccountId;
            items.Add(new("放映账号绑定", bound && !sameAccount, sameAccount ? "放映账号与指令账号相同，请切换账号。"
                : bound ? "已保存放映账号。实际登录账号会在开播前核验。" : "请在 Oopz 管理中识别并绑定客户端账号。"));
            items.Add(new("指令账号连接", backend.Connected, backend.Connected ? "已连接指令频道。" : backend.Status));
            var channel = scope.ChatAddress is { } address && backend.Directory.Find(scope.Domain, scope.TextChannel) == address;
            items.Add(new("文字频道", channel, channel ? "已确认保存的域和文字频道。"
                : scope.Configured ? "等待指令账号连接并核对频道。" : "请先配置放映域、文字频道和语音频道。"));
            items.Add(new("放映语音频道", scope.Configured, scope.Configured ? $"已配置 {scope.VoiceChannel}。" : "请设置放映语音频道。"));
            selfCheck = [.. items];
            var pending = items.Count(item => !item.Ok);
            diagnostics.Write(pending == 0 ? "info" : "warning", "自检", "Oopz 自检已完成。",
                pending == 0 ? "全部通过。" : $"待检查项目：{string.Join("、", items.Where(item => !item.Ok).Select(item => item.Name))}。");
        }
        catch (Exception error)
        {
            selfCheck = [new("运行自检", false, error.Message)];
            diagnostics.Write("error", "自检", "运行自检失败。", DiagnosticLog.Describe(error));
        }
        finally
        {
            selfCheckedAt = DateTimeOffset.Now;
            selfChecking = false;
            if (!closing && !IsDisposed) { SendSelfCheck(); StartNext(); SendStatus(); }
        }
    }

    async Task CheckDesktop(AppSettings scope, List<SelfCheckItem> items, CancellationToken stop)
    {
        await desktop.WaitAsync(stop);
        try
        {
            var existing = OopzDesktop.HasProcess;
            bool processReady = false, windowReady = false;
            OopzResult? recognized = null;
            string? exitFailure = null;
            try
            {
                await OopzDesktop.WithSelfCheckClient(
                    opened => OopzDesktop.EnsureWindow(scope, stop, activate: false, existing ? null : opened),
                    async started =>
                    {
                        processReady = OopzDesktop.HasProcess;
                        windowReady = OopzDesktop.IsRunning;
                        if (started)
                        {
                            diagnostics.Write("info", "自检", "已启动 Oopz 客户端，正在读取界面。");
                            await OopzDesktop.IdentifyWithRetry(true, token => OopzDesktop.Run("identity", scope, stop: token), stop);
                        }
                        recognized = await OopzDesktop.Run("self-check", scope, stop: stop, readOnly: true);
                    },
                    async () =>
                    {
                        try
                        {
                            await OopzDesktop.Exit(scope);
                            diagnostics.Write("info", "自检", "已关闭自检启动的 Oopz 客户端。");
                        }
                        catch (Exception error)
                        {
                            exitFailure = error.Message;
                            diagnostics.Write("error", "自检", "关闭自检启动的客户端失败。", DiagnosticLog.Describe(error));
                        }
                    });
            }
            catch (Exception error)
            {
                recognized = new(false, error.Message, []);
                diagnostics.Write("warning", "自检", "客户端检查未完成。", DiagnosticLog.Describe(error));
            }
            items.Add(new("客户端进程", processReady, processReady ? "已检测到 Oopz 进程。" : "未确认 Oopz 进程就绪。"));
            items.Add(new("客户端窗口", windowReady, windowReady ? "已找到客户端主窗口。" : "未确认客户端主窗口就绪。"));
            items.Add(new("客户端界面识别", recognized?.Ok == true, recognized?.Message ?? "未确认客户端界面。"));
            if (exitFailure is not null) items.Add(new("退出客户端", false, exitFailure));
        }
        finally { desktop.Release(); }
    }

    async Task Tick()
    {
        if (scanning || closing) return;
        scanning = true;
        try
        {
            if (broadcast && !busy && ending is null && (player is null || player.IsDisposed ||
                ((!settings.ContinueBilibili || currentSite != VideoSite.Bili || requests.Count > 0) && !paused && await player.Ended())))
                await Stop();
            StartNext();
            if (!settings.Configured)
            {
                if (Visible && DateTimeOffset.UtcNow >= nextDiscovery) await DiscoverRooms();
                service = "请先设置放映频道";
                ReportListenerIssue("等待配置放映频道。", level: "info");
                SendStatus();
                return;
            }
            if (!settings.AutoStart)
            {
                await backend.StopListening();
                service = "监听已暂停";
                ReportListenerIssue("已暂停后台监听。", level: "info");
                SendStatus();
                return;
            }
            if (authenticating) return;
            var scope = settings;
            await backend.RefreshDirectory();
            if (scope != settings) return;
            var target = backend.Directory.Find(scope.Domain, scope.TextChannel);
            if (target is null)
            {
                await backend.StopListening();
                embeddedReady = false;
                service = "未在已登录账号中找到所选域和文字频道，请刷新列表。";
                ReportListenerIssue(service);
                SendStatus();
                return;
            }
            if (scope.ChatAddress != target)
            {
                scope = scope with { AreaId = target.Area, TextChannelId = target.Channel };
                files.Save(scope); settings = scope; SendSettings();
            }
            await backend.Listen(target);
            listenerIssue = null; // Connection and retry events are recorded by the WebSocket worker.
            embeddedReady = backend.Connected;
            service = backend.Status;
            if (!embeddedReady) { Proof("等待频道", service); SendStatus(); return; }
            if (verification is { AutoSend: true } && verificationMessageId is null)
            {
                // Only the explicit --verify-send diagnostic may emit a test command.
                verificationMessageId = "pending";
                verificationMessageId = await backend.Send(target, verification.Message);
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
                var wanted = ProjectionCommand.Parse(verification.Message);
                var exact = received.Where(item => !verification.AutoSend || item.Id == verificationMessageId)
                    .Select(item => ProjectionCommand.Parse(item.Text))
                    .FirstOrDefault(item => item?.Kind == CommandKind.Request && wanted?.Kind == CommandKind.Request &&
                        EquivalentCommand(item.Title, wanted.Title) && item.Episode == wanted.Episode &&
                        item.Original == wanted.Original && (wanted.Site is null || item.Site == wanted.Site));
                if (exact is not null)
                {
                    verificationClaimed = true;
                    Proof("识别指定点播", exact.Title);
                    Submit(new(exact.Title, exact.Site ?? settings.Site, VerifiedUrl: verification.MediaUrl,
                        RequireSite: exact.Site is not null, Episode: exact.Episode, Original: exact.Original));
                    return;
                }
                Proof("等待指定点播", verification.Command);
                SendStatus();
                return;
            }
            foreach (var message in received)
            {
                if (scope != settings || closing) break;
                if (ProjectionCommand.Parse(message.Text) is not { } command)
                {
                    diagnostics.Write("warning", "频道指令", "忽略无法识别的指令。");
                    continue;
                }
                try { await HandleCommand(command, scope, message.Address); }
                catch (Exception error)
                {
                    service = error.Message;
                    diagnostics.Write("error", "频道指令", $"处理 {command.Kind} 指令失败。", DiagnosticLog.Describe(error));
                    Send("error", service);
                }
            }
            StartNext();
            SendStatus();
        }
        catch (Exception error)
        {
            service = error.Message;
            ReportListenerIssue("后台监听检查失败。", DiagnosticLog.Describe(error));
            SendStatus();
        }
        finally { scanning = false; }
    }

    void ReportListenerIssue(string message, string detail = "", string level = "warning")
    {
        if (listenerIssue == (message, detail)) return;
        listenerIssue = (message, detail);
        diagnostics.Write(level, "监听", message, detail);
    }

    async Task HandleCommand(ProjectionCommand command, AppSettings scope, OopzChatAddress address)
    {
        diagnostics.Write("info", "频道指令", $"收到 {command.Kind} 指令。");
        switch (command.Kind)
        {
            case CommandKind.Request:
                RequestFromChat(command, scope, address);
                break;
            case CommandKind.Pause: await SetPaused(true); break;
            case CommandKind.Resume: await SetPaused(false); break;
            case CommandKind.Stop: await Stop(clearQueue: true); break;
            case CommandKind.Next: await Stop(); StartNext(); break;
            case CommandKind.NextEpisode:
                if (busy || ending is not null)
                {
                    ReplyInChannel(address, "播放器正在处理上一条指令，请稍后再切集。");
                    break;
                }
                if (currentRequest is not { } request || player is not { IsDisposed: false } window)
                {
                    ReplyInChannel(address, "当前没有可以切集的播放内容。");
                    break;
                }
                starting = SwitchEpisode(address, request, window);
                break;
            case CommandKind.Queue:
                ReplyInChannel(address, ProjectionRequest.QueueText(nowPlaying, paused, requests));
                break;
            case CommandKind.Help:
                if (!CanReply(address))
                    throw new InvalidOperationException("帮助回复目标已改变，未发送。");
                var receipt = await backend.Send(address, ProjectionCommand.HelpText);
                Proof("帮助发送回执", receipt);
                var confirmed = await backend.ContainsReply(address, receipt, ProjectionCommand.HelpText);
                Proof(confirmed ? "帮助回读成功" : "帮助尚未回读", receipt);
                Send("notice", confirmed ? "已确认帮助回复出现在目标文字频道。" : "帮助已获发送回执，频道回读尚未确认。");
                break;
        }
    }

    bool CanReply(OopzChatAddress address) => !closing && settings.ChatAddress == address &&
        backend.Directory.Find(settings.Domain, settings.TextChannel) == address;

    void ReplyInChannel(OopzChatAddress address, string message)
    {
        if (!CanReply(address)) return;
        if (channelReplies.Count >= 64)
        {
            diagnostics.Write("warning", "频道回复", "回复队列已满。", "本条回复未发送。");
            Send("error", "频道回复正在积压，请稍后重试。");
            return;
        }
        channelReplies.Enqueue((address, message));
        if (!sendingReplies) _ = SendChannelReplies();
    }

    async Task SendChannelReplies()
    {
        sendingReplies = true;
        var token = lifetime.Token;
        try
        {
            while (!closing && channelReplies.TryDequeue(out var reply))
            {
                if (!CanReply(reply.Address)) continue;
                try
                {
                    await backend.Send(reply.Address, reply.Text, token);
                    diagnostics.Write("info", "频道回复", "已收到频道回复的发送回执。");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception error)
                {
                    diagnostics.Write("error", "频道回复", "发送频道回复失败。", DiagnosticLog.Describe(error));
                    if (!closing) Send("error", $"频道回复失败。{error.Message}");
                }
            }
        }
        finally { sendingReplies = false; }
    }

    void RequestFromChat(ProjectionCommand command, AppSettings scope, OopzChatAddress address)
    {
        ProjectionRequest request;
        try
        {
            var resolved = VideoSite.Resolve(command.Title, command.Site ?? scope.Site);
            if (command.Site is not null && command.Site != resolved.Site.Key)
                throw new InvalidOperationException("播放链接与指令指定的视频来源不符。");
            request = new(command.Title, resolved.Site.Key, RequireSite: command.Site is not null,
                Episode: command.Episode, Original: command.Original, ReplyTo: address);
            Enqueue(request);
        }
        catch (InvalidOperationException error)
        {
            ReplyInChannel(address, error.Message);
            return;
        }
        var position = requests.Count;
        var startsNow = ending is null && playbackClient is null && !busy && !broadcast && !selfChecking && position == 1;
        ReplyInChannel(address, (startsNow ? "正在准备播放" : $"已加入列队第 {position} 位") + $"｜{request.DisplayName()}");
        StartNext();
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
        if (closing || ending is not null || busy || broadcast || selfChecking || playbackClient is not null || !requests.TryDequeue(out var request)) return;
        starting = Play(request, settings);
    }

    async Task Play(ProjectionRequest request, AppSettings scope)
    {
        busy = true;
        playback = new CancellationTokenSource();
        var token = playback.Token;
        nowPlaying = "";
        currentRequest = null;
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
            if (!request.Preview) await PrepareDesktop(scope, token, forPlayback: true);
            BrowserWindow window;
            PlayerPlayback result;
            try { (window, result) = await PreparePlayer(request, resolved, token); }
            catch (PlaybackSelectionException) when (request.Original && resolved.Search && !request.RequireSite)
            {
                token.ThrowIfCancellationRequested();
                var other = resolved.Site == VideoSite.Bili ? VideoSite.Tencent : VideoSite.Bili;
                service = $"正在从 {other.Name} 查找原版";
                SendStatus();
                (window, result) = await PreparePlayer(request, VideoSite.Resolve(request.Title, other.Key), token);
            }
            var format = result.Format;
            Proof("开播和播放器全屏", format);
            nowPlaying = request.DisplayName(result.Episode.Length == 0 ? null : result.Episode);
            currentRequest = request;
            service = format;
            if (pauseOnStart && await window.SetPaused(true)) paused = true;
            token.ThrowIfCancellationRequested();
            if (!request.Preview)
            {
                if (!await window.SetPaused(true)) throw new InvalidOperationException("未能在共享前暂停视频，已暂停共享步骤。");
                paused = true;
                Proof("等待共享", "视频已暂停，保留播放全屏");
                if (!OopzDesktop.IsRunning) await PrepareDesktop(scope, token, forPlayback: true);
                // Keep the fullscreen source rendered while exposing the desktop controls.
                // Minimizing it can make Oopz omit the window from its source list.
                window.SendToBack();
                var share = await Desktop("share", scope, window.Handle, token, locateDomain: true);
                if (!share.Ok) throw new InvalidOperationException(share.Message);
                Proof("进房并共享", share.Message);
                broadcast = true;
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
                if (!await window.SetPaused(pauseOnStart)) throw new InvalidOperationException("共享已启动，但播放器未能恢复播放。");
                paused = pauseOnStart;
                Proof("共享后播放", paused ? "按指令保持暂停" : "已自动继续播放");
            }
            Send("notice", request.Preview ? "已打开全屏播放器" : "Oopz 已开始共享桌面播放器");
            if (request.ReplyTo is { } replyTo) ReplyInChannel(replyTo, $"已开播｜{nowPlaying} · {format}");
            if (verification is { AutoSend: true } && scope.ChatAddress is { } address)
                Proof("共享中发送帮助测试", await backend.Send(address, "%帮助"));
        }
        catch (OperationCanceledException) { service = "放映已取消"; }
        catch (Exception error)
        {
            if (!broadcast && verification is null) { player?.Close(); player = null; nowPlaying = ""; currentRequest = null; }
            service = error.Message;
            Proof("链路中断", service);
            Send("error", service);
            if (!token.IsCancellationRequested && request.ReplyTo is { } replyTo)
                ReplyInChannel(replyTo, error is PlaybackSelectionException ? error.Message
                    : $"未能开始放映｜{request.DisplayName()}。请在放映员窗口查看原因。");
        }
        finally
        {
            if (!broadcast && !token.IsCancellationRequested)
            {
                try { await ExitPlaybackClient(); }
                catch (Exception error)
                {
                    service = $"{service} · {error.Message}";
                    Send("error", service);
                }
            }
            playback.Dispose(); playback = null; busy = false; SendStatus();
        }
    }

    async Task<(BrowserWindow Window, PlayerPlayback Result)> PreparePlayer(ProjectionRequest request,
        (VideoSite Site, Uri Url, bool Search) resolved, CancellationToken token)
    {
        if (player is null || player.IsDisposed || currentSite != resolved.Site)
        {
            player?.Close();
            player = new BrowserWindow(files, resolved.Site, login: false);
            player.FormClosed += (closed, _) =>
            {
                if (!ReferenceEquals(player, closed) || busy || currentRequest?.Preview != true) return;
                player = null; currentRequest = null; nowPlaying = ""; paused = false; SendStatus();
            };
            player.AudioFailed += error =>
            {
                if (closing) return;
                service = error; paused = true; Send("error", error); SendStatus();
            };
            currentSite = resolved.Site;
        }
        var window = player;
        window.Show();
        window.Activate();
        await window.Open(resolved.Url, stop: token);
        return (window, await window.Play(request, resolved.Search, resolved.Url, token));
    }

    async Task SwitchEpisode(OopzChatAddress address, ProjectionRequest request, BrowserWindow window)
    {
        busy = true;
        pauseOnStart = paused;
        playback = new CancellationTokenSource();
        var token = playback.Token;
        var switching = false;
        var keepCover = false;
        try
        {
            var choice = await window.FindNextEpisode(request.Original);
            token.ThrowIfCancellationRequested();
            if (choice is null)
            {
                await ApplyPauseIntent();
                ReplyInChannel(address, "当前播放源没有可用的下一集。");
                return;
            }
            switching = true;
            service = "正在切换下一集";
            SendStatus();
            window.ShowTransition(true);
            var result = await window.SwitchEpisode(choice, request.Original, token);
            paused = false;
            await ApplyPauseIntent();
            token.ThrowIfCancellationRequested();
            nowPlaying = request.DisplayName(result.Episode);
            service = result.Format;
            window.ShowTransition(false);
            ReplyInChannel(address, $"已切到下一集｜{nowPlaying}" + (paused ? "（已暂停）" : ""));
        }
        catch (Exception) when (token.IsCancellationRequested) { keepCover = switching; }
        catch (Exception error)
        {
            service = error.Message;
            if (switching)
            {
                try { paused = await window.SetPaused(true); }
                catch (Exception) { paused = false; }
                keepCover = !paused;
                nowPlaying = request.DisplayName("") + "（切集未确认）";
            }
            Send("error", service);
            ReplyInChannel(address, "切换下一集失败，请在放映员窗口查看原因。");
        }
        finally
        {
            if (!window.IsDisposed && !keepCover) window.ShowTransition(false);
            playback.Dispose(); playback = null; busy = false; SendStatus();
        }

        async Task ApplyPauseIntent()
        {
            while (paused != pauseOnStart)
            {
                token.ThrowIfCancellationRequested();
                var requested = pauseOnStart;
                if (!await window.SetPaused(requested)) throw new InvalidOperationException("未能设定切集后的播放状态。");
                paused = requested;
            }
        }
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
        try { await ExitPlaybackClient(); }
        catch
        {
            if (player is { IsDisposed: false } && await player.SetPaused(true)) paused = true;
            throw;
        }
        player?.Close();
        player = null;
        nowPlaying = "";
        currentRequest = null;
        paused = false;
        service = "放映已结束";
    }

    async Task<string?> PrepareDesktop(AppSettings scope, CancellationToken stop, bool activate = false,
        bool identify = false, bool forPlayback = false)
    {
        await desktop.WaitAsync(stop);
        try
        {
            var started = await OopzDesktop.EnsureWindow(scope, stop, activate,
                forPlayback ? () => playbackClient = scope : null);
            if (!started && !identify && !forPlayback) return null;
            var result = await OopzDesktop.IdentifyWithRetry(started,
                token => OopzDesktop.Run("identity", scope, stop: token), stop);
            if (!result.Ok || string.IsNullOrEmpty(result.AccountId)) throw new InvalidOperationException(result.Message);
            if (forPlayback)
            {
                if (result.AccountId != scope.BroadcastAccountId)
                    throw new InvalidOperationException("当前客户端账号与绑定的放映账号不同，未进行共享。");
                playbackClient = scope;
            }
            return result.AccountId;
        }
        finally { desktop.Release(); }
    }

    async Task ExitPlaybackClient()
    {
        if (playbackClient is not { } scope) return;
        await desktop.WaitAsync();
        try
        {
            await OopzDesktop.StopAndExit(async () =>
            {
                if (!broadcast || !OopzDesktop.HasProcess) return;
                var state = await OopzDesktop.Run("stop", scope);
                if (!state.Ok) throw new InvalidOperationException(state.Message);
                broadcast = false;
                Proof("结束共享", state.Message);
            }, () => OopzDesktop.Exit(scope));
            broadcast = false;
            playbackClient = null;
            Proof("退出客户端", "已确认 Oopz 桌面客户端退出。");
        }
        finally { desktop.Release(); }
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
    void Send(string type, object value)
    {
        if (!ui.IsDisposed) ui.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type, value }, Json));
    }
    void Proof(string phase, string detail)
    {
        if (verification is null) return;
        Directory.CreateDirectory(files.Root);
        File.AppendAllText(Path.Combine(files.Root, "live-proof.jsonl"), JsonSerializer.Serialize(new { time = DateTimeOffset.Now, phase, detail }, Json) + Environment.NewLine);
    }
}

sealed record OopzDomain(string Id, string Name, string[] TextChannels, string[] VoiceChannels);
sealed record OopzResult(bool Ok, string Message, string[] Commands, OopzDomain[]? Domains = null, string? AccountId = null);
sealed record SelfCheckItem(string Name, bool Ok, string Detail);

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
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Oopz"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Oopz"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Oopz")
        }.SelectMany(folder => new[] { Path.Combine(folder, "oopz-runner.exe"), Path.Combine(folder, "oopz.exe") })
            .FirstOrDefault(File.Exists) ?? "";
    }

    static bool Open(AppSettings settings, bool activate)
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
            return false;
        }
        var path = Find(settings);
        if (!File.Exists(path) || Path.GetFileName(path).ToLowerInvariant() is not ("oopz-runner.exe" or "oopz.exe")) throw new InvalidOperationException("请在 Oopz 管理中设置客户端路径。");
        Process.Start(new ProcessStartInfo(path) { WorkingDirectory = Path.GetDirectoryName(path), UseShellExecute = true })?.Dispose();
        return true;
    }

    public static void Minimize()
    {
        if (!Any(Process.GetProcessesByName("oopz"), process => process.MainWindowHandle != IntPtr.Zero && ShowWindowAsync(process.MainWindowHandle, 6)))
            throw new InvalidOperationException("当前没有可最小化的 Oopz 窗口。");
    }

    public static void CloseWindow() => Any(Process.GetProcessesByName("oopz"), process => process.CloseMainWindow());

    public static async Task<bool> EnsureWindow(AppSettings settings, CancellationToken stop, bool activate, Action? onLaunch)
    {
        stop.ThrowIfCancellationRequested();
        if (!Open(settings, activate)) return false;
        onLaunch?.Invoke();
        for (var attempt = 0; attempt < 20; attempt++)
        {
            await Task.Delay(950, stop);
            if (IsRunning) return true;
        }
        throw new InvalidOperationException("等待 Oopz 桌面客户端启动超时。");
    }

    internal static async Task WithSelfCheckClient(Func<Action, Task> open, Func<bool, Task> inspect, Func<Task> exit)
    {
        var owned = false;
        try
        {
            await open(() => owned = true);
            await inspect(owned);
        }
        finally { if (owned) await exit(); }
    }

    internal static async Task<OopzResult> IdentifyWithRetry(bool started,
        Func<CancellationToken, Task<OopzResult>> identifyOnce, CancellationToken stop)
    {
        var minimum = started ? 2 : 1;
        OopzResult result = new(false, "尚未识别到放映账号。", []);
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            if (attempt > 1) await Task.Delay(450, stop);
            stop.ThrowIfCancellationRequested();
            try { result = await identifyOnce(stop); }
            catch (TimeoutException) { result = new(false, "识别客户端账号超时，请检查 Oopz 启动弹窗。", []); }
            if (attempt >= minimum && result.Ok && !string.IsNullOrEmpty(result.AccountId)) return result;
        }
        return result;
    }

    internal static async Task StopAndExit(Func<Task> stopShare, Func<Task> exitClient)
    {
        Exception? stopError = null;
        try { await stopShare(); }
        catch (Exception error) { stopError = error; }
        try { await exitClient(); }
        catch (Exception error) when (stopError is not null)
        {
            throw new InvalidOperationException($"{stopError.Message} · {error.Message}", error);
        }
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

    public static async Task<OopzResult> Run(string action, AppSettings settings, IntPtr player = default, bool locateDomain = false,
        bool readOnly = false, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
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
            var seconds = action switch { "scan" or "self-check" => 12, "share" => 55, _ => 35 };
            await process.WaitForExitAsync(stop).WaitAsync(TimeSpan.FromSeconds(seconds), stop);
            var text = await output;
            await error;
            return JsonSerializer.Deserialize<OopzResult>(text, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new(false, "Oopz 桌面脚本没有返回可用状态。", []);
        }
        catch (JsonException) { return new(false, "Oopz 桌面脚本没有返回可用状态。", []); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
