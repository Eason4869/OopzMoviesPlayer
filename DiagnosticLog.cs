using System.Net.WebSockets;
using System.Text.Json;

sealed record DiagnosticEntry(DateTimeOffset Time, string Level, string Category, string Message, string Detail);
sealed record DiagnosticSnapshot(DiagnosticEntry[] Entries, bool StorageUnavailable);

sealed class DiagnosticLog
{
    const int MaxEntries = 500;
    const int MaxFileBytes = 256 * 1024;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    readonly string root;
    readonly string path;
    readonly string previous;
    readonly object gate = new();
    readonly Queue<DiagnosticEntry> entries = new();
    bool storageUnavailable;

    public DiagnosticLog(string root)
    {
        this.root = root;
        path = Path.Combine(root, "diagnostics.jsonl");
        previous = Path.Combine(root, "diagnostics.previous.jsonl");
        Load(previous);
        Load(path);
    }

    public void Write(string level, string category, string message, string detail = "")
    {
        lock (gate)
        {
            var item = new DiagnosticEntry(DateTimeOffset.Now, level, category, message, detail);
            Remember(item);
            try
            {
                Directory.CreateDirectory(root);
                var file = new FileInfo(path);
                if (file.Exists && file.Length >= MaxFileBytes) File.Move(path, previous, overwrite: true);
                File.AppendAllText(path, JsonSerializer.Serialize(item, Json) + Environment.NewLine);
                storageUnavailable = false;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { storageUnavailable = true; }
        }
    }

    public DiagnosticSnapshot Read()
    {
        lock (gate) return new(entries.Reverse().ToArray(), storageUnavailable);
    }

    void Load(string file)
    {
        if (!File.Exists(file)) return;
        try
        {
            foreach (var line in File.ReadLines(file))
            {
                try
                {
                    if (JsonSerializer.Deserialize<DiagnosticEntry>(line, Json) is { Message: not null, Detail: not null, Category: not null } item &&
                        item.Time != default && item.Level is "info" or "warning" or "error") Remember(item);
                }
                catch (JsonException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { storageUnavailable = true; }
    }

    void Remember(DiagnosticEntry item)
    {
        entries.Enqueue(item);
        if (entries.Count > MaxEntries) entries.Dequeue();
    }

    // Keep wire payloads, credentials and unfiltered exception messages out of diagnostics.
    public static string Describe(Exception error) => error switch
    {
        OopzAuthenticationException => "Oopz 认证失败",
        OopzPermissionException permission => $"HTTP {permission.StatusCode}，请检查频道权限或账号验证要求。",
        HttpRequestException { StatusCode: { } code } => $"HTTP {(int)code}",
        HttpRequestException => "HTTP 请求失败",
        WebSocketException socket => $"WebSocket {socket.WebSocketErrorCode}",
        TimeoutException or OperationCanceledException => "操作超时或已取消",
        JsonException => "服务响应格式无效",
        _ => error.GetType().Name
    };
}
