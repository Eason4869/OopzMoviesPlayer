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
    readonly string automation = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "automation", "player.js"));
    string? oopzInspection;

    public BrowserWindow(AppFiles files, Site site, bool login)
    {
        (this.files, this.site, this.login) = (files, site, login);
        Text = login ? "Oopz放映员 · " + site.Name + "登录" : "Oopz放映员 · 播放器";
        if (site == VideoSite.OopzWeb && Screen.PrimaryScreen is { } screen) Size = screen.WorkingArea.Size;
        WindowState = FormWindowState.Maximized;
        Icon = Program.BrandIcon;
        KeyPreview = true;
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape && full) FullScreen(false); };
        Controls.Add(view);
    }

    public void PresentLogin()
    {
        if (!Visible) Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        ActiveControl = view;
        view.Focus();
    }

    public async Task Open(Uri address, bool freshDocument = false)
    {
        activeMediaPath = null;
        if (!site.Allows(address, login)) throw new InvalidOperationException("该地址不属于当前视频源。");
        if (view.CoreWebView2 is null)
        {
            _ = view.Handle;
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: files.BrowserData(site.Key));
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
                if (!await completion.Task.WaitAsync(TimeSpan.FromSeconds(30))) throw new InvalidOperationException("网页加载失败，请检查网络和登录状态。");
            }
            finally { view.CoreWebView2.NavigationCompleted -= Navigated; }
        }
    }

    void Configure(CoreWebView2 web, CoreWebView2Environment environment)
    {
        web.Settings.AreHostObjectsAllowed = false;
        web.Settings.IsWebMessageEnabled = false;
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

    bool CanNavigate(string raw) => login && raw == "about:blank" || Uri.TryCreate(raw, UriKind.Absolute, out var address) && site.Allows(address, login);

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
        var quality = await Run("quality-anchor");
        if (quality.ValueKind == JsonValueKind.Object)
        {
            await view.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new
            {
                type = "mouseMoved", x = Number(quality, "x"), y = Number(quality, "y")
            }));
            await Task.Delay(290, stop);
        }
        await Run("quality");
        await Task.Delay(950, stop);
        await Run("sound");
        await Run("fill");
        FullScreen(true);
        var firstSample = await Run("state");
        await Task.Delay(1100, stop);
        var secondSample = await Run("state");
        if (!Playing(secondSample) || Number(secondSample, "time") <= Number(firstSample, "time") || !Flag(secondSample, "fills"))
            throw new InvalidOperationException("未确认画面全屏且播放进度在前进，已暂停共享步骤。");
        if (Flag(secondSample, "muted") || Number(secondSample, "volume") <= 0)
            throw new InvalidOperationException("播放器仍处于静音状态，已暂停共享步骤。");
        await Run("arm-end");
        activeMediaPath = view.Source?.AbsolutePath;
        var height = Number(secondSample, "height");
        return height > 0 ? $"{site.Name} · {height:0}p" : site.Name;
    }

    static bool Playing(JsonElement value) => Flag(value, "playing") && !Flag(value, "ad");
    public async Task<bool> SetPaused(bool pause) => (await Run(pause ? "pause" : "resume")).ValueKind == JsonValueKind.True;
    public async Task<bool> Ended() => activeMediaPath is not null && view.CoreWebView2 is not null &&
        (view.Source?.AbsolutePath != activeMediaPath || Flag(await Run("state"), "ended"));
    static bool Flag(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.True;
    static double Number(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var item) && item.TryGetDouble(out var number) ? number : 0;

    public async Task<OopzResult> InspectOopz(AppSettings settings, bool locate, bool discover = false)
    {
        return await ReadOopz(new { domain = settings.Domain, textChannel = settings.TextChannel, locate, discover });
    }

    public async Task ReplyOopz(AppSettings settings, string message)
    {
        var channel = await InspectOopz(settings, locate: true);
        for (var attempt = 0; !channel.Ok && attempt < 3; attempt++)
        {
            await Task.Delay(350);
            channel = await InspectOopz(settings, locate: true);
        }
        if (!channel.Ok) throw new InvalidOperationException(channel.Message);

        var replyId = Guid.NewGuid().ToString("N");
        Task<OopzResult> Check(string phase, int baseline = 0) => ReadOopz(new
        {
            domain = settings.Domain, textChannel = settings.TextChannel, replyPhase = phase, message, replyId, baseline
        });
        var focus = await Check("focus");
        if (!focus.Ok) throw new InvalidOperationException(focus.Message);
        var web = view.CoreWebView2;
        await web.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text = message }));
        var pending = await Check("validate");
        if (!pending.Ok) throw new InvalidOperationException(pending.Message);
        foreach (var type in new[] { "keyDown", "keyUp" })
        {
            var enter = JsonSerializer.Serialize(new { type, key = "Enter", code = "Enter", windowsVirtualKeyCode = 13, text = type == "keyDown" ? "\r" : "" });
            await web.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", enter);
        }
        for (var attempt = 0; attempt < 8; attempt++)
        {
            await Task.Delay(450);
            if ((await Check("confirm", focus.MatchingReplies)).Ok) return;
        }
        throw new InvalidOperationException("已提交帮助文字，网页还未确认频道收到回复。");
    }

    async Task<OopzResult> ReadOopz(object scope)
    {
        if (site != VideoSite.OopzWeb || view.CoreWebView2 is null || view.Source?.Host != "web.oopz.cn")
            return new(false, "等待内置 Oopz 网页加载。", []);
        if (Visible) return new(false, "请在网页完成登录，然后收起登录窗口。", []);
        oopzInspection ??= File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "automation", "oopz-web.js"));
        var value = await Evaluate($"({oopzInspection})({JsonSerializer.Serialize(scope)})");
        return value.Deserialize<OopzResult>(new JsonSerializerOptions(JsonSerializerDefaults.Web)) ??
            new(false, "Oopz 网页未显示可读取的频道内容。", []);
    }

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
