using System.Text.Json;

sealed class OopzDirectory
{
    sealed record Area(string Id, string Code, string Name, string Home);
    sealed record Channel(string Id, string Name, string Type);

    readonly Dictionary<string, Area> areas = new(StringComparer.Ordinal);
    readonly Dictionary<string, Channel[]> channels = new(StringComparer.Ordinal);
    public string[] AreaIds => areas.Keys.ToArray();

    public static bool IsAreaList(string path) => path.EndsWith("/userSubscribeArea/v1/list", StringComparison.Ordinal) ||
        path == "/trs/subscribe/v1/list";

    public IReadOnlyList<OopzDomain> Available => areas.Values.Select(area =>
    {
        var entries = Channels(area);
        return new OopzDomain(area.Code, area.Name, entries.Where(item => item.Type == "TEXT").Select(item => item.Name).Distinct().ToArray(),
            entries.Where(item => item.Type == "VOICE").Select(item => item.Name).Distinct().ToArray());
    }).ToArray();

    public OopzChatAddress? Find(string code, string name)
    {
        var candidates = areas.Values.Where(area => area.Code == code).SelectMany(area => Channels(area)
            .Where(item => item.Type == "TEXT" && item.Name == name).Select(item => new OopzChatAddress(area.Id, item.Id))).Distinct().Take(2).ToArray();
        return candidates.Length == 1 ? candidates[0] : null;
    }

    public void Read(string path, string areaId, string body)
    {
        if (body.Length > 2_000_000) return;
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data)) return;
            if (path.EndsWith("/area/v3/info", StringComparison.Ordinal) && data.ValueKind == JsonValueKind.Object)
                AddArea(data);
            else if (IsAreaList(path) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var row in data.EnumerateArray()) AddArea(row);
            }
            else if (path.EndsWith("/area/v1/detail/v1/channels", StringComparison.Ordinal) &&
                OopzChatAddress.IsIdentifier(areaId) && data.ValueKind == JsonValueKind.Array)
            {
                var found = new List<Channel>();
                foreach (var group in data.EnumerateArray())
                {
                    if (group.ValueKind != JsonValueKind.Object || !group.TryGetProperty("channels", out var members) || members.ValueKind != JsonValueKind.Array) continue;
                    foreach (var member in members.EnumerateArray())
                    {
                        var id = StringField(member, "id");
                        var name = StringField(member, "name");
                        var type = StringField(member, "type");
                        if (StringField(member, "areaId") == areaId && OopzChatAddress.IsIdentifier(id) && name.Length is > 0 and <= 120 && type is "TEXT" or "VOICE")
                            found.Add(new(id, name, type));
                    }
                }
                channels[areaId] = found.ToArray();
            }
        }
        catch (JsonException) { }
    }

    void AddArea(JsonElement item)
    {
        var id = StringField(item, "id");
        var code = StringField(item, "code");
        var name = StringField(item, "name");
        var home = StringField(item, "homePageChannelId");
        if (!OopzChatAddress.IsIdentifier(id) || code.Length is 0 or > 24 || !code.All(char.IsAsciiDigit) || name.Length is 0 or > 120) return;
        if (home.Length == 0 && areas.TryGetValue(id, out var previous)) home = previous.Home;
        areas[id] = new(id, code, name, home);
    }

    Channel[] Channels(Area area)
    {
        var entries = channels.GetValueOrDefault(area.Id) ?? [];
        return OopzChatAddress.IsIdentifier(area.Home) && !entries.Any(item => item.Id == area.Home)
            ? [.. entries, new(area.Home, "主页", "TEXT")] : entries;
    }

    public static string StringField(JsonElement value, string key)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(key, out var field)) return "";
        return field.ValueKind switch { JsonValueKind.String => field.GetString() ?? "", JsonValueKind.Number => field.GetRawText(), _ => "" };
    }
}
