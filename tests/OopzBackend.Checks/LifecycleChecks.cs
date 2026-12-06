using System.Net;
using System.Text.Json;

static class LifecycleChecks
{
    public static async Task Run(string signing, string modulus)
    {
        foreach (var forgetting in new[] { true, false })
        {
            var root = Path.Combine(Path.GetTempPath(), "OopzLifecycle-" + Guid.NewGuid().ToString("N"));
            var credentials = new OopzCredentialStore(root);
            var store = new OopzSessionStore(root);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            credentials.Save(new("10000000000", "dummy-test-password"));
            if (!forgetting) store.Save(new() { Device = "device", Person = "old-person", Token = "old-token", Expires = DateTimeOffset.UtcNow.AddHours(1) });
            using var client = new HttpClient(new FakeHandler(async request =>
            {
                if (request.RequestUri!.AbsolutePath.EndsWith("/login"))
                {
                    if (forgetting) { entered.TrySetResult(); await release.Task; }
                    return Reply(new { uid = "new-person", signature = "new-token" });
                }
                if (!forgetting && request.Headers.GetValues("Oopz-Signature").Single() == "old-token")
                {
                    entered.TrySetResult(); await release.Task;
                    return new(HttpStatusCode.Unauthorized);
                }
                return Reply(Array.Empty<object>());
            }));
            await using var backend = new OopzBackend(root, credentials, new OopzApi(client, signing, modulus));
            try
            {
                var refresh = backend.RefreshDirectory(true);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                if (forgetting)
                {
                    var forget = backend.Forget();
                    release.TrySetResult();
                    await Task.WhenAll(refresh, forget).WaitAsync(TimeSpan.FromSeconds(5));
                    if (store.Load() is not null || credentials.Load() is not null) throw new Exception("Forget resurrected the account session");
                }
                else
                {
                    await backend.Login(new("10000000000", "dummy-test-password"));
                    release.TrySetResult();
                    try { await refresh; throw new Exception("Expected old request rejection"); } catch (OopzAuthenticationException) { }
                    if (store.Load()?.Token != "new-token") throw new Exception("Old request invalidated the new account");
                }
            }
            finally
            {
                release.TrySetResult(); credentials.Forget(); store.Clear();
                if (Directory.Exists(root)) Directory.Delete(root);
            }
        }
        Console.WriteLine("PASS deferred auto-login versus forget, stale request versus account switch");
    }
    static HttpResponseMessage Reply(object data) => new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { status = true, data })) };
}
