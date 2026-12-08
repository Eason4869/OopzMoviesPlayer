using System.Net;

static class RejectionChecks
{
    public static async Task Run(string signing, string modulus)
    {
        var root = Path.Combine(Path.GetTempPath(), "OopzRejection-" + Guid.NewGuid().ToString("N"));
        var credentials = new OopzCredentialStore(root);
        var store = new OopzSessionStore(root);
        var diagnostics = new DiagnosticLog(root);
        credentials.Save(new("10000000000", "dummy-password"));
        store.Save(new() { Device = "stable-device", Person = "test-person", Token = "test-token", Expires = DateTimeOffset.UtcNow.AddHours(1) });
        var logins = 0;
        try
        {
            // A rejected session must not silently password-login on another tick or restart.
            for (var restart = 0; restart < 2; restart++)
            {
                using var http = new HttpClient(new FakeHandler(request =>
                {
                    if (request.RequestUri!.AbsolutePath.EndsWith("/login")) logins++;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                }));
                await using var backend = new OopzBackend(root, credentials, new OopzApi(http, signing, modulus), diagnostics);
                for (var tick = 0; tick < 2; tick++)
                    try { await backend.RefreshDirectory(true); } catch (OopzAuthenticationException) { }
            }
            if (logins != 0) throw new Exception("Rejected session automatically logged in again, risking a desktop kick loop");
            if (store.Load()?.Device != "stable-device") throw new Exception("Rejection lost the existing device identity");
            var records = new DiagnosticLog(root).Read().Entries;
            if (records.Length != 1 || records[0].Level != "warning" || !records[0].Message.Contains("已暂停自动登录"))
                throw new Exception("A rejected session should leave one persistent warning across ticks and restart");
            Console.WriteLine("PASS rejected session does not password-login across ticks or restart");
            store.Save(new() { Device = "stable-device", Person = "test-person", Token = "expired-token", Expires = DateTimeOffset.UtcNow.AddHours(-1) });
            logins = 0;
            for (var restart = 0; restart < 2; restart++)
            {
                using var http = new HttpClient(new FakeHandler(request =>
                {
                    if (request.RequestUri!.AbsolutePath.EndsWith("/login")) logins++;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
                }));
                await using var backend = new OopzBackend(root, credentials, new OopzApi(http, signing, modulus));
                try { await backend.RefreshDirectory(true); } catch (OopzAuthenticationException) { }
            }
            if (logins != 1) throw new Exception("Failed session renewal must remain rejected after restart");
            Console.WriteLine("PASS failed password renewal remains rejected after restart");
        }
        finally
        {
            credentials.Forget(); store.Clear();
            File.Delete(Path.Combine(root, "diagnostics.jsonl"));
            if (Directory.Exists(root)) Directory.Delete(root);
        }
    }
}
