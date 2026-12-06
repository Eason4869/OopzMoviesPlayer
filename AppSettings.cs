using System.Text.Json;
using System.Text.Json.Serialization;

sealed record AppSettings
{
    string? broadcastAccount;
    string? legacyAccount;
    public string BroadcastAccount { get => broadcastAccount ?? legacyAccount ?? ""; init => broadcastAccount = value; }
    public string BroadcastAccountId { get; init; } = "";
    // Read pre-dual-account profiles; write only the explicit B role.
    [JsonPropertyName("Account"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyAccount { get => null; init => legacyAccount = value; }
    public string Domain { get; init; } = "";
    public string DomainLabel { get; init; } = "";
    public string TextChannel { get; init; } = "";
    public string AreaId { get; init; } = "";
    public string TextChannelId { get; init; } = "";
    public string VoiceChannel { get; init; } = "";
    public string ClientPath { get; init; } = "";
    public string Site { get; init; } = "bili";
    public bool AutoStart { get; init; } = true;
    public bool StartWithWindows { get; init; }
    public bool StartInTray { get; init; }
    public bool ContinueBilibili { get; init; }
    [JsonIgnore]
    public OopzChatAddress? ChatAddress => OopzChatAddress.IsIdentifier(AreaId ?? "") && OopzChatAddress.IsIdentifier(TextChannelId ?? "")
        ? new(AreaId!, TextChannelId!) : null;

    [JsonIgnore]
    public bool Configured => !string.IsNullOrWhiteSpace(Domain) && Domain.Length <= 24 && Domain.All(char.IsAsciiDigit) &&
        !string.IsNullOrWhiteSpace(TextChannel) && !string.IsNullOrWhiteSpace(VoiceChannel);

    public AppSettings Validate(bool requireChannel = true)
    {
        var next = this with { BroadcastAccount = BroadcastAccount.Trim(), Domain = Domain?.Trim() ?? "", DomainLabel = DomainLabel?.Trim() ?? "", TextChannel = TextChannel?.Trim() ?? "", VoiceChannel = VoiceChannel?.Trim() ?? "", ClientPath = ClientPath?.Trim() ?? "" };
        if (next.BroadcastAccount.Length > 60) throw new InvalidOperationException("放映账号 的显示名称过长。");
        if (!string.IsNullOrEmpty(next.BroadcastAccountId) && (next.BroadcastAccountId.Length is < 4 or > 20 || !next.BroadcastAccountId.All(char.IsAsciiDigit)))
            throw new InvalidOperationException("放映账号 的 ID 无效，请重新识别客户端账号。");
        if ((requireChannel || next.Domain.Length > 0 || next.TextChannel.Length > 0 || next.VoiceChannel.Length > 0) && !next.Configured)
            throw new InvalidOperationException("请从下拉列表选择 Oopz 域、文字频道和语音频道。");
        if (Site is not ("bili" or "tencent")) throw new InvalidOperationException("请选择支持的视频源。");
        return next;
    }
}

sealed class AppFiles(string root, string? browserDataOverride = null)
{
    public string Root { get; } = root;
    string SettingsFile => Path.Combine(Root, "settings.json");

    public AppSettings Load()
    {
        if (!File.Exists(SettingsFile)) return new();
        try { return (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile)) ?? new()).Validate(requireChannel: false); }
        catch (JsonException) { return new(); }
        catch (InvalidOperationException) { return new(); }
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Root);
        var temporary = SettingsFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, SettingsFile, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public string BrowserData(string site) => Path.Combine(browserDataOverride ?? Path.Combine(Root, "Browser"), site);
}

sealed record Site(string Key, string Name, string Home)
{
    public static Site Bili { get; } = new("bili", "B 站", "https://www.bilibili.com/");
    public static Site Tencent { get; } = new("tencent", "腾讯视频", "https://v.qq.com/");
    public static Site FromKey(string key) => key == Tencent.Key ? Tencent : Bili;
    public static bool On(string host, string domain) => host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);

    public static (Site Site, Uri Url, bool Search) Resolve(string text, string siteKey)
    {
        text = text.Trim();
        if (text.Length is 0 or > 600) throw new InvalidOperationException("请输入片名或 B 站、腾讯视频的播放链接。");
        if (Uri.TryCreate(text, UriKind.Absolute, out var url))
        {
            if (url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo.Length > 0) throw new InvalidOperationException("请输入网站提供的 HTTPS 播放链接。");
            if (On(url.Host, "bilibili.com") && (url.AbsolutePath.StartsWith("/video/") || url.AbsolutePath.StartsWith("/bangumi/play/"))) return (Bili, url, false);
            if (url.Host == "v.qq.com" && (url.AbsolutePath.StartsWith("/x/cover/") || url.AbsolutePath.StartsWith("/x/page/"))) return (Tencent, url, false);
            throw new InvalidOperationException("请粘贴 B 站或腾讯视频的正片页面链接。");
        }
        if (text.StartsWith("BV", StringComparison.OrdinalIgnoreCase) && text.Length == 12 && text.All(char.IsAsciiLetterOrDigit))
            return (Bili, new Uri(Bili.Home + "video/" + text), false);
        var site = FromKey(siteKey);
        var keyword = Uri.EscapeDataString(text);
        return (site, new Uri(site == Bili ? "https://search.bilibili.com/all?keyword=" + keyword : "https://v.qq.com/x/search/?q=" + keyword), true);
    }

    public bool Allows(Uri address, bool login) => address.Scheme == "https" && address.IsDefaultPort && address.UserInfo.Length == 0 &&
        (this == Bili ? On(address.Host, "bilibili.com") :
            address.Host == "v.qq.com" || login && (On(address.Host, "qq.com") || On(address.Host, "weixin.com")));
}
