using System.Text;
using System.Text.RegularExpressions;

enum CommandKind { Request, Pause, Resume, Stop, Next, Help }

sealed record ProjectionCommand(CommandKind Kind, string Title = "", string? Site = null)
{
    public const string HelpText = "Oopz放映员指令\n" +
        "%暂停：暂停当前影片\n" +
        "%播放：继续播放\n" +
        "%停止：停止放映并清空队列\n" +
        "%下一部：跳到队列下一部\n" +
        "%点播 片名：使用默认来源\n" +
        "%腾讯点播 片名：腾讯视频\n" +
        "%B站点播 片名：B 站\n" +
        "%帮助：显示指令";

    static readonly Regex RequestPattern = new(@"^%\s*(?:(腾\s*讯|b\s*站)\s*)?点\s*播\s*(\S.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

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
            "帮助" => CommandKind.Help,
            _ => (CommandKind?)null
        };
        if (control is { } kind) return new(kind);
        var match = RequestPattern.Match(normalized);
        if (!match.Success || match.Groups[2].Value.Length > 600) return null;
        var source = match.Groups[1].Value;
        return new(CommandKind.Request, match.Groups[2].Value.Trim(), source.Length == 0 ? null : source[0] == '腾' ? "tencent" : "bili");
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

sealed record ProjectionRequest(string Title, string Site, bool Preview = false, string? VerifiedUrl = null, bool RequireSite = false);
