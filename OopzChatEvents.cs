using System.Text.Json;

sealed record OopzChatAddress(string Area, string Channel)
{
    public static bool IsIdentifier(string value) => value.Length is > 0 and <= 128 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

}

sealed record OopzChatEvent(OopzChatAddress Address, string Id, string Text);

sealed class OopzChatInbox
{
    readonly HashSet<string> sockets = new(StringComparer.Ordinal);
    readonly HashSet<string> connected = new(StringComparer.Ordinal);
    readonly Queue<OopzChatEvent> incoming = new();
    readonly Queue<(OopzChatAddress Address, string Id)> recent = new();
    readonly HashSet<(OopzChatAddress Address, string Id)> known = new();

    public bool Connected => connected.Count > 0;

    public void Open(string requestId, string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
            uri is { Scheme: "wss", IsDefaultPort: true, UserInfo.Length: 0 } &&
            (uri.Host == "oopz.cn" || uri.Host.EndsWith(".oopz.cn", StringComparison.OrdinalIgnoreCase))) sockets.Add(requestId);
    }

    public void Handshake(string requestId)
    {
        if (sockets.Contains(requestId)) connected.Add(requestId);
    }

    public void Close(string requestId)
    {
        sockets.Remove(requestId);
        connected.Remove(requestId);
    }

    public void Receive(string requestId, string payload)
    {
        if (!sockets.Contains(requestId) || payload.Length is 0 or > 96_000) return;
        connected.Add(requestId);
        try
        {
            using var json = JsonDocument.Parse(payload);
            var root = json.RootElement;
            var eventType = Field(root, "event");
            if (eventType != "9") return;
            var body = ObjectField(root, "body");
            var data = ObjectField(body, "data");
            var area = Field(data, "area");
            var channel = Field(data, "channel");
            var id = Field(data, "messageId");
            var text = Field(data, "text");
            if (text.Length == 0) text = Field(data, "content");
            text = text.Trim();
            if (!OopzChatAddress.IsIdentifier(area) || !OopzChatAddress.IsIdentifier(channel) || id.Length is 0 or > 128 ||
                text.Length is 0 or > 610 || text[0] is not ('%' or '％')) return;

            var address = new OopzChatAddress(area, channel);
            if (!known.Add((address, id))) return;
            recent.Enqueue((address, id));
            if (recent.Count > 512) known.Remove(recent.Dequeue());
            incoming.Enqueue(new(address, id, text));
            if (incoming.Count > 128) incoming.Dequeue();
        }
        catch (JsonException) { }
    }

    public IReadOnlyList<OopzChatEvent> Drain(OopzChatAddress address)
    {
        var messages = new List<OopzChatEvent>();
        while (incoming.TryDequeue(out var message))
            if (message.Address == address) messages.Add(message);
        return messages;
    }

    static JsonElement ObjectField(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return default;
        if (value.ValueKind == JsonValueKind.Object) return value;
        if (value.ValueKind != JsonValueKind.String) return default;
        using var decoded = JsonDocument.Parse(value.GetString()!);
        return decoded.RootElement.Clone();
    }

    static string Field(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return "";
        return value.ValueKind switch { JsonValueKind.String => value.GetString() ?? "", JsonValueKind.Number => value.GetRawText(), _ => "" };
    }
}
