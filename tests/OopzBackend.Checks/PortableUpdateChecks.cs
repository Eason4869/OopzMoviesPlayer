using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

static class PortableUpdateChecks
{
    const string Api = "https://api.github.com/repos/Eason4869/OopzMoviesPlayer/releases/latest";
    const string Official = "https://github.com/Eason4869/OopzMoviesPlayer/releases/download/v0.2.3/OopzMoviesPlayer.exe";
    const string Cdn = "https://release-assets.githubusercontent.com/github-production-release-asset/12/34?download=1";
    static readonly byte[] Download = "portable executable bytes"u8.ToArray();
    static readonly string Digest = "sha256:" + Convert.ToHexString(SHA256.HashData(Download)).ToLowerInvariant();

    public static async Task Run()
    {
        using var newer = Metadata();
        var release = await newer.CheckAsync(new(0, 2, 2, 0)) ?? throw new Exception("Newer stable release not detected");
        Check(release.Version == new Version(0, 2, 3) && release.Tag == "v0.2.3" && release.DownloadUrl.AbsoluteUri == Official,
            "release uses the pinned Windows package");
        Check(await newer.CheckAsync(new(0, 2, 3, 0)) is null && await newer.CheckAsync(new(0, 3, 0)) is null,
            "do not offer the same version or a downgrade");
        using var prerelease = Metadata(prerelease: true);
        using var draft = Metadata(draft: true);
        using var unrecognizedTag = Metadata(tag: "v0.2.3-beta.1");
        Check(await prerelease.CheckAsync(new(0, 2, 2)) is null && await draft.CheckAsync(new(0, 2, 2)) is null &&
            await unrecognizedTag.CheckAsync(new(0, 2, 2)) is null, "drafts, prereleases and suffixed tags are ignored");
        foreach (var invalid in new[]
        {
            Metadata(digest: null),
            Metadata(digest: "sha256:" + new string('g', 64)),
            Metadata(size: 0),
            Metadata(duplicate: true),
            Metadata(url: Official + "?source=elsewhere"),
            Metadata(url: Official.Replace("/v0.2.3/", "/v0.2.2/")),
            Metadata(url: Official.Replace("github.com/", "github.com.attacker.invalid/"))
        })
        {
            using (invalid)
                await Fails(() => invalid.CheckAsync(new(0, 2, 2)), "reject untrusted package metadata");
        }

        var directory = Path.Combine(Path.GetTempPath(), $"OopzUpdateChecks-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var target = Path.Combine(directory, "renamed app.exe");
            await File.WriteAllTextAsync(target, "original executable");
            using var redirected = Package(Download, Cdn);
            using (var stage = await redirected.StageAsync(release, target))
            {
                var temporary = Directory.GetFiles(directory).Single(path => path != target);
                Check((await File.ReadAllBytesAsync(temporary)).SequenceEqual(Download), "verified bytes staged beside the original");
                Check(await File.ReadAllTextAsync(target) == "original executable", "staging leaves the original intact");
            }
            Check(Directory.GetFiles(directory).SequenceEqual(new[] { target }), "disposing an unlaunched stage removes it");

            foreach (var invalid in new[]
            {
                Package(Download, "http://release-assets.githubusercontent.com/github-production-release-asset/12/34"),
                Package(Download, "https://release-assets.githubusercontent.com.attacker.invalid/github-production-release-asset/12/34"),
                Package(Download, "https://release-assets.githubusercontent.com/unrelated/12/34"),
                Package(Download, Cdn.Replace(".com/", ".com:444/")),
                Package(Download, Cdn.Replace("https://", "https://spoof@")),
                Package(Download[..^1]),
                Package(Download.Concat(new byte[] { 0 }).ToArray()),
                Package(new byte[Download.Length])
            })
            {
                using (invalid)
                    await Fails(async () => { using var stage = await invalid.StageAsync(release, target); },
                        "reject untrusted redirect, file length, or digest");
                Check(Directory.GetFiles(directory).SequenceEqual(new[] { target }), "failed stage is cleaned up");
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
        if (OperatingSystem.IsWindows()) await CheckHelper();
        Console.WriteLine("PASS portable update release selection, verified staging, and replacement recovery");
    }

    static PortableUpdate Metadata(string? digest = "valid", int? size = null, string url = Official,
        string tag = "v0.2.3", bool draft = false, bool prerelease = false, bool duplicate = false)
    {
        var asset = new { name = "OopzMoviesPlayer.exe", state = "uploaded", size = size ?? Download.Length,
            digest = digest == "valid" ? Digest : digest, browser_download_url = url };
        var json = JsonSerializer.Serialize(new { draft, prerelease, tag_name = tag, assets = duplicate ? new[] { asset, asset } : new[] { asset } });
        return new(new ResponseHandler(request =>
        {
            Check(request.RequestUri?.AbsoluteUri == Api && request.Method == HttpMethod.Get, "query the pinned latest release API");
            return new(HttpStatusCode.OK) { Content = new StringContent(json) };
        }));
    }

    static PortableUpdate Package(byte[] contents, string? redirect = null) =>
        new(new ResponseHandler(request =>
        {
            if (request.RequestUri?.AbsoluteUri == Official)
            {
                if (redirect is null) return new(HttpStatusCode.OK) { Content = new ByteArrayContent(contents) };
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = new(redirect);
                return response;
            }
            Check(request.RequestUri?.AbsoluteUri == Cdn, "never request an untrusted redirect destination");
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(contents) };
        }));

    static async Task CheckHelper()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"OopzUpdateChecks-{Guid.NewGuid():N}");
        var dataRoot = Path.Combine(directory, "用户 资料");
        var executable = Path.Combine(directory, "renamed app.exe");
        Directory.CreateDirectory(dataRoot);
        try
        {
            var oldBinary = Path.Combine(directory, "old-fixture.exe");
            var newBinary = Path.Combine(directory, "new-fixture.exe");
            var badBinary = Path.Combine(directory, "quick-exit-fixture.exe");
            await CompileFixture(oldBinary, "old", wait: true);
            await CompileFixture(newBinary, "new", wait: true);
            await CompileFixture(badBinary, "bad", wait: false);

            File.Copy(oldBinary, executable);
            var originalHash = Hash(executable);
            var staged = Path.Combine(directory, "verified.download");
            File.Copy(newBinary, staged);
            using var owner = StartFixture(executable, dataRoot);
            using (var helper = StagedPortableUpdate.StartHelper(owner, executable, staged, originalHash, Hash(staged),
                       dataRoot + Path.DirectorySeparatorChar))
            {
                await Task.Delay(700);
                Check(!owner.HasExited && !helper.HasExited && Hash(executable) == originalHash,
                    "helper waits for the running app to exit");
                owner.Kill();
                await helper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
                if (helper.ExitCode != 0)
                    throw new Exception("Replacement failed with exit code " + helper.ExitCode + ". " + PortableUpdate.TakeFailure(dataRoot));
            }
            Check(Hash(executable) == Hash(newBinary) && !File.Exists(staged), "the updated executable replaces the original");
            Check(File.ReadAllText(Path.Combine(dataRoot, "launch.txt")) == "new", "restart preserves the Unicode data root");
            Check(PortableUpdate.TakeFailure(dataRoot) is null, "successful install records no error");

            using var active = FindRestarts(executable).Single();
            File.Copy(badBinary, staged);
            using var rollback = StagedPortableUpdate.StartHelper(active, executable, staged, Hash(executable), Hash(staged), dataRoot);
            active.Kill();
            await rollback.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Check(rollback.ExitCode != 0 && Hash(executable) == Hash(newBinary), "restore the previous executable after immediate restart failure");
            Check(PortableUpdate.TakeFailure(dataRoot) is { Length: > 0 } && PortableUpdate.TakeFailure(dataRoot) is null,
                "restart error is surfaced once");
            using var restored = FindRestarts(executable).Single();
            Check(!restored.HasExited, "re-launch the restored executable");
        }
        finally
        {
            foreach (var process in FindRestarts(executable))
            {
                using (process)
                {
                    if (!process.HasExited) process.Kill();
                    await process.WaitForExitAsync();
                }
            }
            Directory.Delete(directory, recursive: true);
        }
    }

    static IEnumerable<Process> FindRestarts(string executable)
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
        {
            if (process.MainModule?.FileName.Equals(executable, StringComparison.OrdinalIgnoreCase) == true)
                yield return process;
            else
                process.Dispose();
        }
    }

    static Process StartFixture(string executable, string dataRoot)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--data-dir");
        start.ArgumentList.Add(dataRoot);
        return Process.Start(start) ?? throw new Exception("Could not start test owner process");
    }

    static async Task CompileFixture(string path, string identity, bool wait)
    {
        var code = $$"""
            public static class Entry {
                public static void Main(string[] args) {
                    if (args.Length != 2 || args[0] != "--data-dir") System.Environment.Exit(5);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(args[1], "launch.txt"), "{{identity}}");
                    {{(wait ? "System.Threading.Thread.Sleep(60000);" : "System.Environment.Exit(9);")}}
                }
            }
            """;
        var source = Path.ChangeExtension(path, ".cs");
        await File.WriteAllTextAsync(source, code);
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe")) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("/nologo");
        start.ArgumentList.Add("/out:" + path);
        start.ArgumentList.Add(source);
        using var compiler = Process.Start(start) ?? throw new Exception("Could not start fixture compiler");
        await compiler.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
        Check(compiler.ExitCode == 0, "fixture compiler");
    }

    static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    static async Task Fails(Func<Task> action, string description)
    {
        try { await action(); }
        catch (InvalidDataException) { return; }
        throw new Exception(description);
    }

    static void Check(bool valid, string description)
    {
        if (!valid) throw new Exception(description);
    }

    sealed class ResponseHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
