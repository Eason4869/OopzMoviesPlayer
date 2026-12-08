using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

// Protocol adaptation of Ooptra (MIT). See third_party/Ooptra/NOTICE.txt.
sealed class OopzAuthenticationException(string message) : Exception(message);
sealed class OopzPermissionException(int statusCode) : InvalidOperationException("Oopz 拒绝了当前操作，请检查频道权限或账号验证要求；已有登录会话已保留。")
{
    public int StatusCode { get; } = statusCode;
}

sealed class OopzSession
{
    public string Device { get; init; } = "";
    public string Person { get; init; } = "";
    public string Token { get; init; } = "";
    public DateTimeOffset Expires { get; init; }
    public bool RequiresLogin { get; init; }
    public bool Usable => !RequiresLogin && Device.Length > 0 && Person.Length > 0 && Token.Length > 0 && Expires > DateTimeOffset.UtcNow.AddMinutes(5);
}

sealed class OopzApi : IDisposable
{
    internal static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    readonly HttpClient http;
    readonly RSA signing = RSA.Create();
    readonly RSA encryption = RSA.Create();
    readonly object signingLock = new();
    readonly bool ownsHttp;
    const string LoginPath = "/client/v1/login/v2/login";

    public OopzApi(HttpClient http, string pem, string modulus, bool ownsHttp = false)
    {
        this.http = http;
        this.ownsHttp = ownsHttp;
        signing.ImportFromPem(pem);
        encryption.ImportParameters(new RSAParameters { Modulus = Decode64(modulus), Exponent = [1, 0, 1] });
    }

    public static OopzApi Create()
    {
        using var stream = typeof(OopzApi).Assembly.GetManifestResourceStream("Ooptra.login-material.json")
            ?? throw new InvalidOperationException("缺少内置 Oopz 登录组件。");
        using var data = JsonDocument.Parse(stream);
        var handler = new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All };
        return new(new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 2_000_000 },
            Restore(data.RootElement.GetProperty("signing").GetString()!), Restore(data.RootElement.GetProperty("modulus").GetString()!), true);
    }

    static string Restore(string encoded)
    {
        var bytes = Decode64(new string(encoded.Reverse().ToArray()));
        var key = "oopz-sdk-login-bundle"u8;
        for (var index = 0; index < bytes.Length; index++) bytes[index] ^= key[index % key.Length];
        using var zipped = new MemoryStream(bytes);
        using var inflate = new ZLibStream(zipped, CompressionMode.Decompress);
        using var reader = new StreamReader(inflate);
        return reader.ReadToEnd();
    }

    static byte[] Decode64(string value) => Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/').PadRight((value.Length + 3) / 4 * 4, '='));

    public async Task<OopzSession> Login(OopzLoginCredentials credentials, string device, CancellationToken stop)
    {
        if (credentials.Phone.Length != 11 || !credentials.Phone.All(char.IsAsciiDigit) || credentials.Password.Length is 0 or > 256)
            throw new InvalidOperationException("请输入有效的手机号和密码。");
        string code;
        lock (signingLock) code = Convert.ToBase64String(encryption.Encrypt(Encoding.UTF8.GetBytes(credentials.Password), RSAEncryptionPadding.OaepSHA256));
        var body = new { auto = true, code, loginType = "PASSWORD", phone = credentials.Phone, autoRegister = false,
            deviceId = device, deviceRam = "TBD", deviceProcessor = "0", loggedIn = device,
            osEdition = "web", osVersion = "web/BrowserName.chrome", resolution = "TBD", graphics = "TBD", clientVersion = "0.73.817" };
        var root = await Request(null, device, HttpMethod.Post, LoginPath, body, stop);
        var data = root.GetProperty("data");
        var person = OopzDirectory.StringField(data, "uid");
        var token = OopzDirectory.StringField(data, "signature");
        if (!OopzChatAddress.IsIdentifier(person) || token.Length == 0) throw new OopzAuthenticationException("登录响应缺少有效的账号会话。");
        var expires = DateTimeOffset.UtcNow.AddMinutes(30);
        try
        {
            using var claims = JsonDocument.Parse(Decode64(token.Split('.')[1]));
            if (claims.RootElement.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var seconds)) expires = DateTimeOffset.FromUnixTimeSeconds(seconds);
        }
        catch (Exception error) when (error is JsonException or FormatException or IndexOutOfRangeException or ArgumentOutOfRangeException) { }
        return new() { Device = device, Person = person, Token = token, Expires = expires };
    }

    public Task<JsonElement> Get(OopzSession session, string path, CancellationToken stop) => Request(session, session.Device, HttpMethod.Get, path, null, stop);

    public async Task<string> Send(OopzSession session, OopzChatAddress address, string text, CancellationToken stop)
    {
        if (!OopzChatAddress.IsIdentifier(address.Area) || !OopzChatAddress.IsIdentifier(address.Channel) || text.Length is 0 or > 4000)
            throw new InvalidOperationException("发送目标或文字无效。");
        var micros = (DateTimeOffset.UtcNow.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10;
        var clientId = ((micros % 10_000_000_000_000) * 100 + RandomNumberGenerator.GetInt32(10, 100)).ToString();
        var body = new { message = new { area = address.Area, channel = address.Channel, target = "", text, content = text,
            clientMessageId = clientId, timestamp = micros.ToString(), isMentionAll = false, mentionList = Array.Empty<object>(),
            styleTags = Array.Empty<string>(), referenceMessageId = (string?)null, animated = false, displayName = "", duration = 0, attachments = Array.Empty<object>() } };
        var root = await Request(session, session.Device, HttpMethod.Post, "/im/session/v2/sendGimMessage", body, stop);
        var id = OopzDirectory.StringField(root.GetProperty("data"), "messageId");
        if (!OopzChatAddress.IsIdentifier(id)) throw new InvalidOperationException("Oopz 未返回发送回执，未自动重试以避免重复发信。");
        return id;
    }

    async Task<JsonElement> Request(OopzSession? session, string device, HttpMethod method, string path, object? body, CancellationToken stop)
    {
        if (!path.StartsWith('/') || path.StartsWith("//") || path.Contains('#')) throw new ArgumentException("Invalid API path");
        var bodyText = body is null ? "" : JsonSerializer.Serialize(body, Json);
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString();
        var digest = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(path + bodyText))).ToLowerInvariant();
        string signature;
        lock (signingLock) signature = Convert.ToBase64String(signing.SignData(Encoding.UTF8.GetBytes(digest + timestamp), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        using var request = new HttpRequestMessage(method, "https://gateway.oopz.cn" + path);
        void Header(string key, string value) => request.Headers.TryAddWithoutValidation(key, value);
        Header("Oopz-Sign", signature); Header("Oopz-Time", timestamp); Header("Oopz-Request-Id", Guid.NewGuid().ToString());
        Header("Oopz-App-Version-Number", "73817"); Header("Oopz-Channel", "Web"); Header("Oopz-Device-Id", device);
        Header("Oopz-Platform", "windows"); Header("Oopz-Web", "true"); Header("Origin", "https://web.oopz.cn");
        Header("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/147.0.0.0 Safari/537.36");
        if (session is not null) { Header("Oopz-Person", session.Person); Header("Oopz-Signature", session.Token); }
        if (body is not null) request.Content = new StringContent(bodyText, Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, stop);
        if ((int)response.StatusCode == 401 || session is null && (int)response.StatusCode is 403 or 428)
            throw new OopzAuthenticationException("Oopz 会话认证未通过，请重新登录。");
        if ((int)response.StatusCode is 403 or 428)
            throw new OopzPermissionException((int)response.StatusCode);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"Oopz 接口请求失败（HTTP {(int)response.StatusCode}）。", null, response.StatusCode);
        using var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(stop));
        var root = payload.RootElement;
        if (!root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.True)
        {
            if (session is null) throw new OopzAuthenticationException("Oopz 登录被拒绝，请检查账号密码或账号验证限制。");
            throw new InvalidOperationException("Oopz 未接受该操作，请检查账号及频道权限。");
        }
        return root.Clone();
    }

    public void Dispose() { signing.Dispose(); encryption.Dispose(); if (ownsHttp) http.Dispose(); }
}
