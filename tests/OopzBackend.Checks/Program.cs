using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

if (args is ["--inspect-profile", var profile])
{
    var savedSession = new OopzSessionStore(profile).Load();
    var savedLogin = new OopzCredentialStore(profile).Load();
    Console.WriteLine(JsonSerializer.Serialize(new { credentialPresent = savedLogin is not null,
        phoneSuffix = savedLogin?.Phone.Length >= 4 ? savedLogin.Phone[^4..] : "",
        accountId = savedSession?.Person ?? "", sessionUsable = savedSession?.Usable == true }));
    return;
}
if (args is ["--inspect-public", var publicProfile])
{
    var active = new OopzSessionStore(publicProfile).Load() ?? throw new Exception("No saved session");
    using var realApi = OopzApi.Create();
    var result = await realApi.Get(active, "/client/v1/person/v2/selfDetail?uid=" + Uri.EscapeDataString(active.Person), CancellationToken.None);
    var data = result.GetProperty("data");
    Console.WriteLine(JsonSerializer.Serialize(new { fields = data.EnumerateObject().Select(p => p.Name),
        publicIdentity = data.EnumerateObject().Where(p => p.Name is "uid" or "pid" or "id" or "personCode" or "name" or "nickName" or "nickname").ToDictionary(p=>p.Name,p=>p.Value) }));
    return;
}

AccountRoleChecks.Run();
AudioPacketChecks.Run();
await DesktopLifecycleChecks.Run();
DiagnosticLogChecks.Run();

var helpLines = ProjectionCommand.HelpText.Split('\n');
Check(helpLines.Contains("%点播 片名 集数 |使用默认源点播") &&
    helpLines.Contains("%帮助 |显示帮助菜单") &&
    helpLines.All(line => line.StartsWith('%') && line.Split(" |").Length == 2), "one pipe-delimited command per help line");
Check(ProjectionCommand.Parse("％点播 凡人修仙传 ３８") is { Title: "凡人修仙传", Episode: 38 }, "numeric episode is separate from search title");
Check(ProjectionCommand.Parse("%腾讯点播 蜘蛛侠：英雄远征 原版") is { Title: "蜘蛛侠:英雄远征", Original: true, Site: "tencent" }, "original edition is separate from search title");
Check(ProjectionCommand.Parse("%点播 \"速度与激情 7\"") is { Title: "速度与激情 7", Episode: null }, "quoted titles preserve numeric suffixes");
Check(ProjectionCommand.Parse("%点播 https://www.bilibili.com/video/BV1234567890?p=38") is { Title: "https://www.bilibili.com/video/BV1234567890?p=38", Episode: null }, "direct link keeps its playback parameters");
Check(ProjectionCommand.Parse("%下一部")?.Kind.ToString() == "Next" &&
    ProjectionCommand.Parse("%下一集")?.Kind.ToString() == "NextEpisode", "queue advance and episode advance are distinct");
Check(ProjectionCommand.Parse("%查看列队")?.Kind.ToString() == "Queue" &&
    ProjectionCommand.Parse("%查看队列")?.Kind.ToString() == "Queue", "both queue spellings are accepted");
Check(ProjectionRequest.QueueText("凡人修仙传 · 第 38 集", true,
    [new("蜘蛛侠：英雄远征", "tencent", Original: true), new("凡人修仙传", "bili", Episode: 39)]) ==
    "已暂停｜凡人修仙传 · 第 38 集\n待播列队\n1. 蜘蛛侠：英雄远征 · 原版 · 腾讯视频\n2. 凡人修仙传 · 第 39 集 · B 站",
    "queue shows paused item and pending entries with source, edition, and episode");
Check(ProjectionRequest.QueueText("", false, []) == "当前没有播放内容\n待播列队为空", "empty list has a clear reply");
await PortableUpdateChecks.Run();

using var signing = RSA.Create(2048);
using var encryption = RSA.Create(2048);
var modulus = Convert.ToBase64String(encryption.ExportParameters(false).Modulus!).TrimEnd('=').Replace('+', '-').Replace('/', '_');
var calls = new List<string>();
var reject = false;
var forbidden = false;
using var handler = new FakeHandler(async request =>
{
    var path = request.RequestUri!.PathAndQuery;
    var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync();
    var digest = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(path + body))).ToLowerInvariant();
    var signature = Convert.FromBase64String(request.Headers.GetValues("Oopz-Sign").Single());
    Check(signing.VerifyData(Encoding.UTF8.GetBytes(digest + request.Headers.GetValues("Oopz-Time").Single()), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), "exact URL/body signature");
    calls.Add(path);
    if (forbidden) return new(HttpStatusCode.Forbidden);
    if (reject) return new(HttpStatusCode.Unauthorized) { Content = new StringContent("{\"status\":false,\"message\":\"credential-looking-server-error\"}") };
    using var json = body.Length > 0 ? JsonDocument.Parse(body) : null;
    if (path.EndsWith("/login"))
    {
        var data = json!.RootElement;
        Check(Encoding.UTF8.GetString(encryption.Decrypt(Convert.FromBase64String(data.GetProperty("code").GetString()!), RSAEncryptionPadding.OaepSHA256)) == "test-password", "password encryption");
        Check(data.GetProperty("autoRegister").GetBoolean() == false, "login must not create an account");
        return Ok("{\"uid\":\"test-person\",\"signature\":\"test-session\"}");
    }
    Check(request.Headers.GetValues("Oopz-Signature").Single() == "test-session", "authenticated request");
    if (path.EndsWith("/sendGimMessage"))
    {
        var message = json!.RootElement.GetProperty("message");
        Check(message.GetProperty("area").GetString() == "test-area" && message.GetProperty("channel").GetString() == "test-home", "exact reply scope");
        Check(message.GetProperty("text").GetString() == ProjectionCommand.HelpText &&
            message.GetProperty("content").GetString() == ProjectionCommand.HelpText, "unicode help with line breaks in the message body");
        return Ok("{\"messageId\":\"receipt-1\"}");
    }
    return Ok("[]");
});
using var client = new HttpClient(handler);
using var api = new OopzApi(client, signing.ExportPkcs8PrivateKeyPem(), modulus);
var session = await api.Login(new("10000000000", "test-password"), "test-device", CancellationToken.None);
Check(session.Person == "test-person", "login receipt");
await api.Get(session, "/area/v3/info?area=test-area", CancellationToken.None);
Check(await api.Send(session, new("test-area", "test-home"), ProjectionCommand.HelpText, CancellationToken.None) == "receipt-1", "send receipt");
reject = true;
var count = calls.Count;
try { await api.Send(session, new("test-area", "test-home"), "%帮助", CancellationToken.None); throw new Exception("auth rejection not raised"); }
catch (OopzAuthenticationException error) { Check(!error.Message.Contains("credential-looking"), "server response redacted"); }
Check(calls.Count == count + 1, "no blind resend");
Console.WriteLine("PASS encrypted login, signed HTTP/query/body, exact-ID reply, receipt, redacted auth failure, no resend");
reject = false; forbidden = true;
try { await api.Send(session, new("test-area", "test-home"), "%帮助", CancellationToken.None); throw new Exception("Permission rejection missing"); }
catch (OopzAuthenticationException) { throw new Exception("A channel permission denial must not invalidate the account session"); }
catch (InvalidOperationException) { }
Console.WriteLine("PASS channel permission denial is separate from account authentication");
foreach (var raw in new[] { "{\"event\":21,\"body\":{\"checkRes\":false}}", "{\"event\":21,\"body\":\"{\\\"checkRes\\\":false}\"}" })
{
    try { OopzBackend.CheckAuth(raw); throw new Exception("WS rejection ignored"); }
    catch (OopzAuthenticationException) { }
}
OopzBackend.CheckAuth("{\"event\":1,\"body\":{}}");
var testRoot = Path.Combine(Path.GetTempPath(), "OopzBackendChecks-" + Guid.NewGuid().ToString("N"));
try
{
    var vault = new OopzSessionStore(testRoot);
    vault.Save(session);
    Check(vault.Load()?.Token == session.Token, "protected session roundtrip");
    Check(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(testRoot, "oopz-session.dat"))).Contains(session.Token), "no plaintext token");
    vault.Clear(); Check(vault.Load() is null, "session clear");
}
finally { if (Directory.Exists(testRoot)) Directory.Delete(testRoot); }
Console.WriteLine("PASS WebSocket auth rejection variants, encrypted session persistence and clearing");
await LifecycleChecks.Run(signing.ExportPkcs8PrivateKeyPem(), modulus);
await RejectionChecks.Run(signing.ExportPkcs8PrivateKeyPem(), modulus);

static HttpResponseMessage Ok(string data) => new(HttpStatusCode.OK) { Content = new StringContent("{\"status\":true,\"data\":" + data + "}") };
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> run) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => run(request);
}
