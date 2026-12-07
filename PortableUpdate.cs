using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

sealed record PortableUpdateRelease(Version Version, string Tag, long Size, string Sha256, Uri DownloadUrl);

sealed class PortableUpdate : IDisposable
{
    const string AssetName = "OopzMoviesPlayer.exe";
    const string Repository = "Eason4869/OopzMoviesPlayer";
    const long MaximumSize = 512 * 1024 * 1024;
    static readonly Uri LatestRelease = new($"https://api.github.com/repos/{Repository}/releases/latest");
    readonly HttpClient client;

    public PortableUpdate() : this(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { }

    internal PortableUpdate(HttpMessageHandler handler)
    {
        client = new(handler) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("OopzMoviesPlayer-Update");
    }

    public async Task<PortableUpdateRelease?> CheckAsync(Version currentVersion, CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestRelease);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");
        using var response = await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var content = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(content, cancellationToken: timeout.Token).ConfigureAwait(false);
        var release = json.RootElement;
        if (release.ValueKind != JsonValueKind.Object || !ReadFlag(release, "draft", out var draft) ||
            !ReadFlag(release, "prerelease", out var prerelease))
            throw new InvalidDataException("GitHub 发行版信息无效。");
        var tag = ReadString(release, "tag_name");
        if (draft || prerelease || tag is null || !TryStableVersion(tag, out var version) ||
            version <= new Version(currentVersion.Major, currentVersion.Minor, Math.Max(0, currentVersion.Build)))
            return null;

        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("GitHub 发行版缺少下载文件信息。");
        var packages = assets.EnumerateArray().Where(asset => ReadString(asset, "name") == AssetName).Take(2).ToArray();
        if (packages.Length != 1)
            throw new InvalidDataException($"GitHub 发行版必须包含一份 {AssetName}。");
        var package = packages[0];
        var digest = ReadString(package, "digest");
        var url = AssetUrl(tag);
        if (ReadString(package, "state") != "uploaded" || ReadString(package, "browser_download_url") != url ||
            !package.TryGetProperty("size", out var bytes) || bytes.ValueKind != JsonValueKind.Number ||
            !bytes.TryGetInt64(out var size) || size is <= 0 or > MaximumSize ||
            digest is null || !digest.StartsWith("sha256:", StringComparison.Ordinal) || !IsSha256(digest[7..]))
            throw new InvalidDataException("GitHub 发行版的下载地址、文件大小或 SHA-256 校验值无效。");
        return new(version, tag, size, digest[7..].ToUpperInvariant(), new Uri(url));
    }

    public async Task<StagedPortableUpdate> StageAsync(PortableUpdateRelease release, string executablePath,
        CancellationToken cancellationToken = default)
    {
        if (!TryStableVersion(release.Tag, out var packageVersion) || packageVersion != release.Version ||
            release.DownloadUrl.OriginalString != AssetUrl(release.Tag) ||
            release.Size is <= 0 or > MaximumSize || !IsSha256(release.Sha256))
            throw new InvalidDataException("更新包信息无效。");
        var target = Path.GetFullPath(executablePath);
        if ((File.GetAttributes(target) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("无法更新当前程序文件。");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var token = timeout.Token;
        string originalHash;
        await using (var original = File.OpenRead(target))
            originalHash = Convert.ToHexString(await SHA256.HashDataAsync(original, token).ConfigureAwait(false));

        var staged = Path.Combine(Path.GetDirectoryName(target)!, $".oopz-update-{Guid.NewGuid():N}.download");
        var owned = false;
        try
        {
            await using var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            owned = true;
            using var response = await GetPackage(release.DownloadUrl, token).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength is long size && size != release.Size)
                throw new InvalidDataException("更新文件大小与发行版信息不一致。");
            await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[64 * 1024];
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            while (await input.ReadAsync(buffer, token).ConfigureAwait(false) is > 0 and var count)
            {
                total += count;
                if (total > release.Size) throw new InvalidDataException("更新文件大于发行版公布的大小。");
                hash.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            }
            if (total != release.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新文件大小或 SHA-256 校验不通过。");
            await output.FlushAsync(token).ConfigureAwait(false);
            return new(target, staged, originalHash, release.Sha256);
        }
        catch
        {
            if (owned) DeleteTemporaryFile(staged);
            throw;
        }
    }

    async Task<HttpResponseMessage> GetPackage(Uri url, CancellationToken cancellationToken)
    {
        for (var hops = 0; hops <= 4; hops++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or
                    HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                {
                    response.EnsureSuccessStatusCode();
                    throw new InvalidDataException("GitHub 未返回完整的更新文件。");
                }
                if (response.Headers.Location is not { IsAbsoluteUri: true } next || !IsReleaseCdn(next))
                    throw new InvalidDataException("更新下载被重定向到了未经验证的地址。");
                url = next;
            }
        }
        throw new InvalidDataException("更新下载重定向次数过多。");
    }

    static bool IsReleaseCdn(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0 || url.Fragment.Length != 0)
            return false;
        if (url.Host == "release-assets.githubusercontent.com")
            return url.AbsolutePath.StartsWith("/github-production-release-asset/", StringComparison.Ordinal);
        return url.Host == "objects.githubusercontent.com" &&
            url.AbsolutePath.StartsWith("/github-production-release-asset-", StringComparison.Ordinal);
    }

    static string AssetUrl(string tag) => $"https://github.com/{Repository}/releases/download/{tag}/{AssetName}";

    static bool TryStableVersion(string tag, out Version version)
    {
        if (tag.Length > 1 && tag[0] == 'v' && Version.TryParse(tag.AsSpan(1), out var parsed) &&
            parsed.Build >= 0 && parsed.Revision == -1 && tag == "v" + parsed.ToString(3))
        {
            version = parsed;
            return true;
        }
        version = null!;
        return false;
    }

    static string? ReadString(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    static bool ReadFlag(JsonElement element, string property, out bool flag)
    {
        flag = false;
        if (!element.TryGetProperty(property, out var value) || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return false;
        flag = value.GetBoolean();
        return true;
    }

    static bool IsSha256(string digest) => digest.Length == 64 && digest.All(Uri.IsHexDigit);

    internal static string FailurePath(string dataRoot) => Path.Combine(dataRoot, "portable-update-error.txt");

    public static string? TakeFailure(string dataRoot)
    {
        var path = FailurePath(dataRoot);
        try
        {
            var message = File.ReadAllText(path);
            File.Delete(path);
            return message;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static void DeleteTemporaryFile(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose() => client.Dispose();
}

sealed class StagedPortableUpdate(string target, string staged, string originalHash, string stagedHash) : IDisposable
{
    bool disposed;
    bool handedOff;

    public void Launch(string dataRoot)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (handedOff) throw new InvalidOperationException("更新已启动。");
        using var owner = Process.GetCurrentProcess();
        using var helper = StartHelper(owner, target, staged, originalHash, stagedHash, dataRoot);
        handedOff = true;
    }

    internal static Process StartHelper(Process owner, string target, string staged, string originalHash,
        string stagedHash, string dataRoot)
    {
        var directory = Path.GetDirectoryName(target)!;
        if (!directory.Equals(Path.GetDirectoryName(staged), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("更新文件须与程序位于同一目录。");
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var start = new ProcessStartInfo(shell) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory };
        start.ArgumentList.Add("-NoLogo");
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand");
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(InstallScript)));
        var settings = new Dictionary<string, string>
        {
            ["OOPZ_UPDATE_OWNER"] = owner.Id.ToString(CultureInfo.InvariantCulture),
            ["OOPZ_UPDATE_OWNER_STARTED"] = owner.StartTime.ToUniversalTime().ToFileTimeUtc().ToString(CultureInfo.InvariantCulture),
            ["OOPZ_UPDATE_TARGET"] = target,
            ["OOPZ_UPDATE_STAGE"] = staged,
            ["OOPZ_UPDATE_ORIGINAL_HASH"] = originalHash,
            ["OOPZ_UPDATE_STAGED_HASH"] = stagedHash,
            ["OOPZ_UPDATE_ARGUMENTS"] = "--data-dir " + QuoteDirectory(Path.GetFullPath(dataRoot)),
            ["OOPZ_UPDATE_ERROR_PATH"] = PortableUpdate.FailurePath(Path.GetFullPath(dataRoot)),
            ["OOPZ_UPDATE_MUTEX"] = @"Local\OopzMoviesPlayer.Update." +
                Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(target.ToUpperInvariant())))
        };
        foreach (var (name, value) in settings) start.Environment[name] = value;
        return Process.Start(start) ?? throw new IOException("无法启动更新程序。");
    }

    static string QuoteDirectory(string path)
    {
        var trailingSlashes = path.Length - path.TrimEnd('\\').Length;
        if (path.Contains('"')) throw new ArgumentException("数据目录包含无效字符。", nameof(path));
        return "\"" + path + new string('\\', trailingSlashes) + "\"";
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (!handedOff) PortableUpdate.DeleteTemporaryFile(staged);
    }

    // The portable bundle exits before this independent process can replace its EXE.
    const string InstallScript = """
        $ErrorActionPreference = 'Stop'
        $ownerId = [int]$env:OOPZ_UPDATE_OWNER
        $ownerStarted = [long]$env:OOPZ_UPDATE_OWNER_STARTED
        $target = $env:OOPZ_UPDATE_TARGET
        $stage = $env:OOPZ_UPDATE_STAGE
        $oldHash = $env:OOPZ_UPDATE_ORIGINAL_HASH
        $newHash = $env:OOPZ_UPDATE_STAGED_HASH
        $restartArgs = $env:OOPZ_UPDATE_ARGUMENTS
        $errorPath = $env:OOPZ_UPDATE_ERROR_PATH
        $mutexName = $env:OOPZ_UPDATE_MUTEX
        Get-ChildItem Env:OOPZ_UPDATE_* | Remove-Item
        $backup = $stage + '.backup'
        $mutex = $null
        $locked = $false
        $canRestart = $false
        $installed = $false
        $step = '等待原程序退出'

        function Read-ExecutableHash([string]$path) {
            if (([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw '程序路径指向重解析点，更新已取消。'
            }
            $source = [IO.File]::OpenRead($path)
            $sha = [Security.Cryptography.SHA256]::Create()
            try { return [BitConverter]::ToString($sha.ComputeHash($source)).Replace('-', '') }
            finally { $source.Dispose(); $sha.Dispose() }
        }

        function Start-UpdatedApp {
            $start = New-Object Diagnostics.ProcessStartInfo
            $start.FileName = $target
            $start.Arguments = $restartArgs
            $start.WorkingDirectory = [IO.Path]::GetDirectoryName($target)
            $start.UseShellExecute = $false
            $start.CreateNoWindow = $true
            $next = [Diagnostics.Process]::Start($start)
            if ($null -eq $next) { throw '无法启动放映员。' }
            return $next
        }

        try {
            $owner = $null
            try { $owner = [Diagnostics.Process]::GetProcessById($ownerId) }
            catch [ArgumentException] { }
            if ($null -ne $owner) {
                try {
                    $sameProcess = $false
                    try { $sameProcess = $owner.StartTime.ToUniversalTime().ToFileTimeUtc() -eq $ownerStarted }
                    catch [InvalidOperationException] { if (-not $owner.HasExited) { throw } }
                    if ($sameProcess -and -not $owner.WaitForExit(45000)) { throw '等待放映员退出超时。' }
                }
                finally { $owner.Dispose() }
            }

            $step = '取得更新锁'
            $mutex = New-Object Threading.Mutex($false, $mutexName)
            try { $locked = $mutex.WaitOne(45000) }
            catch [Threading.AbandonedMutexException] { $locked = $true }
            if (-not $locked) { throw '等待另一个更新程序超时。' }
            $step = '校验程序文件'
            $currentHash = Read-ExecutableHash $target
            if ($currentHash -eq $newHash) { exit 0 }
            if ($currentHash -ne $oldHash) { throw '原程序文件已变动，请重新检查更新。' }
            $canRestart = $true
            if ((Read-ExecutableHash $stage) -ne $newHash) { throw '暂存文件的 SHA-256 校验不通过。' }
            $step = '替换程序文件'
            [IO.File]::Replace($stage, $target, $backup)
            $step = '重新启动放映员'
            $next = Start-UpdatedApp
            try {
                if ($next.WaitForExit(5000)) { throw '新版本启动后立即退出。' }
            }
            finally { $next.Dispose() }
            $installed = $true
            exit 0
        }
        catch {
            $failure = '自动更新失败。' + $step + '时发生错误。' + $_.Exception.GetBaseException().Message
            if ($canRestart) {
                try {
                    if ([IO.File]::Exists($backup)) {
                        if ([IO.File]::Exists($target)) { [IO.File]::Replace($backup, $target, [NullString]::Value) }
                        else { [IO.File]::Move($backup, $target) }
                    }
                    if ((Read-ExecutableHash $target) -ne $oldHash) { throw '无法确认旧版本文件完整。' }
                }
                catch {
                    $canRestart = $false
                    $failure += ' 旧版本恢复失败。' + $_.Exception.GetBaseException().Message
                    if ([IO.File]::Exists($backup)) { $failure += ' 旧版本备份位于 ' + $backup }
                }
            }
            try { [IO.File]::WriteAllText($errorPath, $failure) } catch { }
            if ($canRestart) {
                try { (Start-UpdatedApp).Dispose() }
                catch {
                    $failure += ' 请手动启动旧版本。' + $_.Exception.GetBaseException().Message
                    try { [IO.File]::WriteAllText($errorPath, $failure) } catch { }
                }
            }
            exit 1
        }
        finally {
            if ($installed) { try { [IO.File]::Delete($backup) } catch { } }
            try { [IO.File]::Delete($stage) } catch { }
            if ($locked) { $mutex.ReleaseMutex() }
            if ($null -ne $mutex) { $mutex.Dispose() }
        }
        """;
}
