using System.Net;

static class DiagnosticLogChecks
{
    public static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "oopz-diagnostics-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var log = new DiagnosticLog(root);
            log.Write("info", "监听", "开始监听文字频道。", "频道 12345");
            var safe = DiagnosticLog.Describe(new HttpRequestException("token=do-not-store", null, HttpStatusCode.ServiceUnavailable));
            log.Write("warning", "监听", "连接中断。", safe);
            File.AppendAllLines(Path.Combine(root, "diagnostics.jsonl"), ["{}", "{\"time\":"]);
            var entries = new DiagnosticLog(root).Read().Entries;
            Assert(entries.Length == 2 && entries[0].Level == "warning" && entries[0].Detail.Contains("503") &&
                !entries[0].Detail.Contains("do-not-store") && entries[1].Detail == "频道 12345", "persist newest first without raw exception content");

            Parallel.For(0, 540, entry => log.Write("info", "监听", "诊断 " + entry, new string('a', 720)));
            log.Write("info", "监听", "最后一条");
            var reopened = new DiagnosticLog(root).Read();
            Assert(reopened.Entries.Length == 500 && reopened.Entries[0].Message == "最后一条" && !reopened.StorageUnavailable,
                "bound stored history while preserving the newest events on restart");

            var nonDirectory = Path.Combine(root, "blocked");
            File.WriteAllText(nonDirectory, "test");
            var unavailable = new DiagnosticLog(nonDirectory);
            unavailable.Write("error", "监听", "测试日志");
            var transient = unavailable.Read();
            Assert(transient.Entries.Length == 1 && transient.StorageUnavailable, "failed log storage leaves diagnostics available in memory");
            Console.WriteLine("PASS diagnostic persistence, retention, safe error descriptions and unavailable storage");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
