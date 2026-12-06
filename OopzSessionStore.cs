using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Account sessions are encrypted for this Windows user; never copied into the build.
sealed class OopzSessionStore(string root)
{
    readonly string path = Path.Combine(root, "oopz-session.dat");
    readonly byte[] entropy = Encoding.UTF8.GetBytes("OopzMoviesPlayer/session/v1");
    public OopzSession? Load()
    {
        if (!File.Exists(path)) return null;
        try
        {
            if (new FileInfo(path).Length > 64_000) return null;
            var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), entropy, DataProtectionScope.CurrentUser);
            try { return JsonSerializer.Deserialize<OopzSession>(plain); }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception error) when (error is CryptographicException or JsonException or IOException) { return null; }
    }
    public void Save(OopzSession session)
    {
        Directory.CreateDirectory(root);
        var plain = JsonSerializer.SerializeToUtf8Bytes(session);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, ProtectedData.Protect(plain, entropy, DataProtectionScope.CurrentUser));
            File.Move(temporary, path, true);
        }
        finally { CryptographicOperations.ZeroMemory(plain); File.Delete(temporary); }
    }
    public void Clear() => File.Delete(path);
}
