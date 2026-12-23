using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jarvis;

/// <summary>
/// Looks for a newer release on GitHub, and downloads it when asked to. This is the only part of Jarvis that uses the
/// network. It sends nothing about the user or the PC. A download counts only if it carries a signature made with the
/// project's own key, so neither GitHub nor anyone on the way can slip in another program. Lives on the UI thread.
/// </summary>
public sealed partial class Updates : IDisposable
{
    public sealed record Release(Version Version, string Page, string Program, string Signature, long Size)
    {
        public string Name => $"v{Version}";
    }

    private const string FileName = "Jarvis.exe";
    private readonly HttpClient _web;
    private readonly RSA _key;
    private readonly string _program;
    private readonly (Version Number, bool Finished) _have;
    private readonly CancellationTokenSource _closing = new();
    private Release? _downloaded;
    private DateTime _asked;
    private bool _busy;

    /// <summary>"owner/name" on GitHub, or null if this copy was built without one.</summary>
    public string? Repository { get; }
    public Release? Newer { get; private set; }
    /// <summary>How far the download is, 0 to 1, or null if none is running.</summary>
    public double? Progress { get; private set; }
    /// <summary>What the last check or download came to, in words for the user.</summary>
    public string Status { get; private set; }
    /// <summary>False when Jarvis runs from its many build files, which one downloaded file can't replace.</summary>
    public bool CanInstall { get; }

    public event Action? Changed;
    /// <summary>The new program lies next to the old one, checked. The app has to close for the swap.</summary>
    public event Action? Ready;

    public Updates() : this(typeof(Updates).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "RepositoryUrl")?.Value,
        typeof(Updates).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion, Environment.ProcessPath ?? "", OwnKey(), null) { }

    internal Updates(string? address, string version, string program, RSA key, HttpMessageHandler? web)
    {
        (Repository, _have, _program, _key) = (RepositoryOf(address), Parse(version), program, key);
        _web = web is null ? new HttpClient() : new HttpClient(web);
        _web.Timeout = TimeSpan.FromSeconds(30);
        _web.MaxResponseContentBufferSize = 5_000_000;
        _web.DefaultRequestHeaders.UserAgent.ParseAdd("Jarvis"); // GitHub refuses requests without one
        CanInstall = Path.GetFileName(program).Equals(FileName, StringComparison.OrdinalIgnoreCase) && !File.Exists(Path.ChangeExtension(program, ".dll"));
        Status = Repository is null ? "This copy was built without a GitHub address, so it can't look for updates." : "Not checked yet.";
    }

    internal static RSA OwnKey()
    {
        using var stream = typeof(Updates).Assembly.GetManifestResourceStream("signing-key")!;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        using var certificate = X509CertificateLoader.LoadCertificate(bytes);
        return certificate.GetRSAPublicKey()!;
    }

    [GeneratedRegex(@"^https://github\.com/([\w.-]+/[\w.-]+?)(\.git)?/?$", RegexOptions.IgnoreCase)] private static partial Regex Address();
    internal static string? RepositoryOf(string? address) => address is not null && Address().Match(address) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>"1.4+commit" is a release, "1.4-dev+commit" comes before it.</summary>
    internal static (Version Number, bool Finished) Parse(string version)
    {
        string[] parts = version.Split('+')[0].Split('-', 2);
        return (Version.TryParse(parts[0], out var v) ? new Version(v.Major, v.Minor) : new Version(0, 0), parts.Length == 1);
    }

    internal static bool IsNewer(Version release, (Version Number, bool Finished) have) => release > have.Number || (release == have.Number && !have.Finished);

    /// <summary>Reads GitHub's answer. Null if the release has no program that Jarvis could check and install.</summary>
    internal static Release? Read(string json)
    {
        using var answer = JsonDocument.Parse(json);
        var release = answer.RootElement;
        if (Tag().Match(release.GetProperty("tag_name").GetString() ?? "") is not { Success: true } tag || !Version.TryParse(tag.Groups[1].Value, out var version)) return null;
        string page = release.GetProperty("html_url").GetString() ?? "", program = "", signature = "";
        long size = 0;
        foreach (var file in release.GetProperty("assets").EnumerateArray())
        {
            string name = file.GetProperty("name").GetString() ?? "", address = file.GetProperty("browser_download_url").GetString() ?? "";
            if (name == FileName) (program, size) = (address, file.GetProperty("size").GetInt64());
            else if (name == FileName + ".sig") signature = address;
        }
        return new[] { page, program, signature }.All(a => a.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) && size > 0 ? new(version, page, program, signature, size) : null;
    }

    [GeneratedRegex(@"^v(\d{1,6}\.\d{1,6})$")] private static partial Regex Tag();

    /// <summary>Whether a day has passed since GitHub last answered.</summary>
    public bool Due => Repository is not null && !_busy && DateTime.UtcNow - _asked > TimeSpan.FromDays(1);

    public async Task CheckAsync()
    {
        if (Repository is null || _busy) return;
        _busy = true;
        Say("Looking for updates.");
        try
        {
            using var answer = await _web.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", _closing.Token);
            if (answer.StatusCode == HttpStatusCode.NotFound)
            {
                (Newer, _asked) = (null, DateTime.UtcNow);
                Say("There are no public releases on GitHub.");
            }
            else if (answer.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) Say("GitHub is busy. Jarvis tries again later.");
            else
            {
                answer.EnsureSuccessStatusCode();
                var latest = Read(await answer.Content.ReadAsStringAsync(_closing.Token));
                Newer = latest is not null && IsNewer(latest.Version, _have) ? latest : null;
                _asked = DateTime.UtcNow;
                Say(Newer is { } newer ? $"Jarvis {newer.Name} is available." : $"Jarvis is up to date. Checked at {DateTime.Now:t}.");
                if (Newer is not null) Log.Write($"Update found: {Newer.Name}");
            }
        }
        catch (Exception e) when (!_closing.IsCancellationRequested)
        {
            Log.Write($"Update check: {e.Message}");
            Say("GitHub can't be reached. Jarvis tries again later.");
        }
        catch { /* closing */ }
        finally { _busy = false; }
    }

    /// <summary>Downloads and checks the newer release, then raises <see cref="Ready"/>.</summary>
    public async Task InstallAsync()
    {
        if (Newer is not { } release || _busy || !CanInstall) return;
        if (_downloaded != release)
        {
            _busy = true;
            try
            {
                await DownloadAsync(release);
                _downloaded = release;
                Say($"Jarvis {release.Name} is ready.");
            }
            catch (Exception e)
            {
                try { File.Delete(_program + ".new"); } catch { }
                if (_closing.IsCancellationRequested) return;
                Log.Write($"Update download: {e.GetType().Name}, {e.Message}");
                Say(e switch
                {
                    InvalidDataException => e.Message,
                    UnauthorizedAccessException => "Windows blocks writing next to Jarvis.exe. Move it to another folder, or download the update yourself.",
                    IOException when (uint)e.HResult == 0x80070070 => "The drive is full. Free up space and try again.",
                    _ => "The download was interrupted. Try again.",
                });
                return;
            }
            finally { (_busy, Progress) = (false, null); Changed?.Invoke(); }
        }
        Ready?.Invoke();
    }

    private async Task DownloadAsync(Release release)
    {
        string target = _program + ".new";
        (Progress, Status) = (0, $"Downloading Jarvis {release.Name}.");
        Changed?.Invoke();
        await using (var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            byte[] signature = await _web.GetByteArrayAsync(release.Signature, _closing.Token);
            using var answer = await _web.GetAsync(release.Program, HttpCompletionOption.ResponseHeadersRead, _closing.Token);
            answer.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var stream = await answer.Content.ReadAsStreamAsync(_closing.Token);
            var buffer = new byte[1 << 17];
            long done = 0;
            while (true)
            {
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
                patience.CancelAfter(TimeSpan.FromSeconds(60));
                int n = await stream.ReadAsync(buffer, patience.Token);
                if (n == 0) break;
                if ((done += n) > release.Size) break;
                hash.AppendData(buffer, 0, n);
                await file.WriteAsync(buffer.AsMemory(0, n), _closing.Token);
                double now = Math.Floor(done * 100.0 / release.Size) / 100;
                if (now != Progress) { Progress = now; Changed?.Invoke(); }
            }
            if (done != release.Size) throw new IOException("The file has the wrong size.");
            if (!_key.VerifyHash(hash.GetHashAndReset(), signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new InvalidDataException("The download doesn't carry this project's signature, so it was thrown away.");
        }
        // An old release is signed just as well. It must not come back under a new number.
        if (Parse(FileVersionInfo.GetVersionInfo(target).ProductVersion ?? "") != (release.Version, true))
            throw new InvalidDataException("The download is another version than it claims, so it was thrown away.");
    }

    /// <summary>
    /// Puts the downloaded program in the place of the running one. Only for the very end of the old program: .NET loads
    /// parts of a single-file program from its path when they are first needed, and would find the new file there.
    /// </summary>
    internal static void Swap(string program)
    {
        File.Delete(program + ".old");
        File.Move(program, program + ".old");
        try { File.Move(program + ".new", program); }
        catch { File.Move(program + ".old", program); throw; }
    }

    internal static void SwapBack(string program)
    {
        File.Delete(program);
        File.Move(program + ".old", program);
    }

    /// <summary>Removes what an update left behind. The old program may need a moment to end.</summary>
    internal static async Task CleanUpAsync(string program)
    {
        try { File.Delete(program + ".new"); } catch { }
        if (!File.Exists(program + ".old")) return;
        for (int i = 0; i < 20 && File.Exists(program + ".old"); i++)
        {
            try { File.Delete(program + ".old"); } catch { await Task.Delay(1000); }
        }
        // .NET unpacks some DLLs of every version into a folder of its own in Temp, and never removes them.
        try
        {
            var loaded = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Select(m => m.FileName);
            foreach (string folder in Unused(Directory.GetDirectories(Path.Combine(Path.GetTempPath(), ".net", "Jarvis")), loaded)) Directory.Delete(folder, true);
        }
        catch (Exception e) { Log.Write($"Clean up: {e.Message}"); }
    }

    /// <summary>
    /// The folders that none of the loaded files came from. Goes by the folder's own name, which is different for every
    /// version, because Windows may spell the way there differently, such as C:\Users\SOMEON~1.
    /// </summary>
    internal static List<string> Unused(IEnumerable<string> folders, IEnumerable<string> loaded)
    {
        var inUse = loaded.Select(f => Path.GetFileName(Path.GetDirectoryName(f))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. folders.Where(f => !inUse.Contains(Path.GetFileName(f)))];
    }

    internal void Say(string status) { Status = status; Changed?.Invoke(); }

    public void Dispose() { _closing.Cancel(); _web.Dispose(); }
}
