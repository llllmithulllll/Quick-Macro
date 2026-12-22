using System.Net.Http;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace QuickMacro.Services;

public sealed class UpdateService
{
    private const string Repo = "llllmithulllll/Quick-Macro";
    public const string Releases = "https://github.com/" + Repo + "/releases";
    private const string Api = "https://api.github.com/repos/" + Repo + "/releases";
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(25) };
    private static readonly Regex Installer = new(
        @"^QuickMacro-Setup-v(?<version>\d+\.\d+\.\d+(?:-(?:ci\.\d+\.\d+|beta\.\d+|rc\.\d+))?)-win-x64\.exe$",
        RegexOptions.CultureInvariant);
    private readonly HttpClient _client;
    public UpdateService() : this(Client) { }
    internal UpdateService(HttpClient client) => _client = client;

    public sealed record Package(string Version, string Url, string Digest, long Size);

    // Use a numeric run and attempt so ci.10.1 sorts after ci.9.2.
    private static (Version Core, int Stage, int Number, int Attempt) Rank(string value)
    {
        var parts = value.Split('-', 2);
        var core = Version.Parse(parts[0]);
        if (parts.Length == 1) return (core, 3, 0, 0);
        var suffix = parts[1].Split('.');
        int stage = suffix[0] switch { "beta" => 0, "ci" => 1, "rc" => 2, _ => -1 };
        return (core, stage, suffix.Length > 1 ? int.Parse(suffix[1]) : 0,
            suffix.Length > 2 ? int.Parse(suffix[2]) : 0);
    }

    internal static Package? Select(JsonElement releases, string current)
    {
        var best = Rank(current);
        Package? result = null;
        foreach (var release in releases.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean()) continue;
            var preview = release.GetProperty("prerelease").GetBoolean();
            if (preview && !current.Contains('-')) continue;
            var tag = release.GetProperty("tag_name").GetString();
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                var match = Installer.Match(name);
                if (!match.Success) continue;
                var version = match.Groups["version"].Value;
                if (preview != version.Contains('-')) continue;
                if (version.Contains("-ci."))
                {
                    if (tag is null || !Regex.IsMatch(tag, @"^ci-[0-9]+-[0-9]+$")) continue;
                }
                else if (tag != "v" + version) continue;
                var url = $"{Releases}/download/{tag}/{name}";
                if (asset.GetProperty("browser_download_url").GetString() != url) continue;
                var rank = Rank(version);
                if (rank.CompareTo(best) <= 0) continue;
                if (!asset.TryGetProperty("digest", out var field) || field.GetString() is not string digest ||
                    !Regex.IsMatch(digest, @"^sha256:[0-9a-fA-F]{64}$"))
                    throw new InvalidDataException("GitHub did not provide a valid installer checksum.");
                var size = asset.GetProperty("size").GetInt64();
                if (size is <= 0 or > 536870912) throw new InvalidDataException("Unexpected installer size.");
                best = rank;
                result = new Package(version, url, digest[7..], size);
            }
        }
        return result;
    }

    public async Task<Package?> CheckAsync(string current, CancellationToken token)
    {
        var preview = current.Contains('-');
        using var request = new HttpRequestMessage(HttpMethod.Get, Api + (preview ? "?per_page=30" : "/latest"));
        request.Headers.UserAgent.ParseAdd("QuickMacro-Updater/1.0");
        using var response = await _client.SendAsync(request, token);
        if (!preview && response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(token);
        using var releases = JsonDocument.Parse(preview ? json : "[" + json + "]");
        return Select(releases.RootElement, current);
    }

    internal async Task CopyVerifiedAsync(Package package, Stream destination, IProgress<int> progress, CancellationToken token)
    {
        using var response = await _client.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, token);
        response.EnsureSuccessStatusCode();
        await using var source = await response.Content.ReadAsStreamAsync(token);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int last = -1;
        while (true)
        {
            var count = await source.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count == 0) break;
            total += count;
            if (total > package.Size) throw new InvalidDataException("Installer exceeds expected size.");
            hash.AppendData(buffer, 0, count);
            await destination.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            int percent = (int)(100 * total / package.Size);
            if (percent != last) progress.Report(last = percent);
        }
        if (total != package.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(package.Digest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Installer verification failed. No changes were made.");
    }

    public static void RemoveDownload(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void CleanDownloads()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(Cache, "Setup-*.exe"))
                if (Path.GetFileNameWithoutExtension(file) is { Length: 38 } name && Guid.TryParseExact(name[6..], "N", out _))
                    RemoveDownload(file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Cache => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QuickMacro", "Updates");

    public async Task<string> DownloadAsync(Package package, IProgress<int> progress, CancellationToken token)
    {
        var dir = Cache;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"Setup-{Guid.NewGuid():N}.exe");
        try
        {
            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            await CopyVerifiedAsync(package, file, progress, token);
            return path;
        }
        catch
        {
            RemoveDownload(path);
            throw;
        }
    }
}
