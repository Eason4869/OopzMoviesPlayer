using System.Text;
using System.Text.RegularExpressions;
using VideoSite = Site;

enum CommandKind { Request, Pause, Resume, Stop, Next, NextEpisode, Queue, Help }

sealed record ProjectionCommand(CommandKind Kind, string Title = "", string? Site = null, int? Episode = null, bool Original = false)
{
    public const string HelpText = "%帮助 |显示帮助菜单\n" +
        "%暂停 |暂停当前播放内容\n" +
        "%播放 |继续当前播放内容\n" +
        "%停止 |停止放映并清空列队\n" +
        "%下一部 |播放列队中的下一部\n" +
        "%下一集 |切到当前播放源的下一集\n" +
        "%查看列队 |查看当前播放内容和待播列表\n" +
        "%点播 片名 |使用默认源点播\n" +
        "%点播 片名 集数 |使用默认源点播\n" +
        "%点播 片名 原版 |点播原声版本\n" +
        "%点播 链接 |使用支持的视频源直链点播\n" +
        "%点播 \"片名 7\" |保留片名结尾的数字\n" +
        "%腾讯点播 片名 |使用腾讯视频点播\n" +
        "%B站点播 片名 |使用 B 站点播";

    static readonly Regex RequestPattern = new(@"^%\s*(?:(腾\s*讯|b\s*站)\s*)?点\s*播\s*(\S.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex EpisodeSuffix = new(@"\s+(?:第\s*)?([0-9]{1,6})\s*(?:集|话)?$", RegexOptions.CultureInvariant);

    public static ProjectionCommand? Parse(string line)
    {
        var normalized = line.Normalize(NormalizationForm.FormKC).Trim();
        if (normalized.Length is 0 or > 610 || normalized[0] != '%') return null;
        var control = normalized[1..].Trim() switch
        {
            "暂停" => CommandKind.Pause,
            "播放" => CommandKind.Resume,
            "停止" => CommandKind.Stop,
            "下一部" => CommandKind.Next,
            "下一集" => CommandKind.NextEpisode,
            "查看列队" or "查看队列" => CommandKind.Queue,
            "帮助" => CommandKind.Help,
            _ => (CommandKind?)null
        };
        if (control is { } kind) return new(kind);
        var match = RequestPattern.Match(normalized);
        if (!match.Success || match.Groups[2].Value.Length > 600) return null;
        var source = match.Groups[1].Value;
        var title = match.Groups[2].Value.Trim();
        var original = title.EndsWith(" 原版", StringComparison.Ordinal);
        if (original) title = title[..^3].TrimEnd();
        var selection = EpisodeSuffix.Match(title);
        int? episode = null;
        if (selection.Success && int.TryParse(selection.Groups[1].Value, out var number) && number > 0)
        {
            episode = number;
            title = title[..selection.Index].TrimEnd();
        }
        if (title is ['"', .., '"']) title = title[1..^1].Trim();
        return title.Length == 0 ? null : new(CommandKind.Request, title,
            source.Length == 0 ? null : source[0] == '腾' ? "tencent" : "bili", episode, original);
    }

    public static IEnumerable<string> NewLines(string[] previous, string[] current)
    {
        // At the bottom of a scrolling message list, old messages move out at the top.
        // A shorter view of the same messages can also occur when the window changes size.
        if (current.Length == 0 || previous.Length == 0) return current;
        var remaining = Math.Min(previous.Length, current.Length);
        while (remaining > 0 && !previous.AsSpan(previous.Length - remaining).SequenceEqual(current.AsSpan(0, remaining))) remaining--;
        if (remaining > 0) return current.Skip(remaining);
        for (var index = 0; index <= previous.Length - current.Length; index++)
            if (previous.AsSpan(index, current.Length).SequenceEqual(current)) return [];
        // Losing the whole visible batch is ambiguous, such as when someone scrolls upwards.
        return [];
    }
}

sealed record ProjectionRequest(string Title, string Site, bool Preview = false, string? VerifiedUrl = null,
    bool RequireSite = false, int? Episode = null, bool Original = false, OopzChatAddress? ReplyTo = null)
{
    public string DisplayName(string? selectedEpisode = null)
    {
        var title = Uri.TryCreate(Title, UriKind.Absolute, out var address) && address.Scheme == "https"
            ? address.Host + address.AbsolutePath : Title;
        if (title.Length > 64) title = title[..64] + "…";
        var episode = selectedEpisode ?? (Episode is { } number ? $"第 {number} 集" : "");
        return title + (episode.Length > 0 ? $" · {episode}" : "") + (Original ? " · 原版" : "");
    }

    public static string QueueText(string current, bool paused, IEnumerable<ProjectionRequest> pending)
    {
        var status = current.Length == 0 ? "当前没有播放内容" : $"{(paused ? "已暂停" : "当前播放")}｜{current}";
        var lines = pending.Select((request, index) =>
            $"{index + 1}. {request.DisplayName()} · {VideoSite.FromKey(request.Site).Name}").ToArray();
        return lines.Length == 0 ? status + "\n待播列队为空" : status + "\n待播列队\n" + string.Join('\n', lines);
    }
}
