using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using QuickMacro.Services;
using Xunit;

namespace QuickMacro.Tests;

public class UpdateTests
{
    private static object Release(string version, string? host = null, bool draft = false)
    {
        string tag = version.Contains("-ci.") ? "ci-123-1" : "v" + version;
        string name = $"QuickMacro-Setup-v{version}-win-x64.exe";
        return new { tag_name = tag, prerelease = version.Contains('-'), draft, assets = new[]
        {
            new { name, browser_download_url = $"{host ?? UpdateService.Releases}/download/{tag}/{name}",
                digest = "sha256:" + new string('a', 64), size = 500 }
        }};
    }

    [Theory]
    [InlineData("1.0.0-ci.9.2", "1.0.0-ci.10.1")]
    [InlineData("1.0.0-ci.10.1", null)]
    [InlineData("1.0.0", null)]
    [InlineData("0.9.0", "0.9.1")]
    public void PicksNewestCompatibleInstaller(string current, string? expected)
    {
        var releases = JsonSerializer.SerializeToElement(new[] { Release("1.0.0-ci.10.1"),
            Release("0.9.1"), Release("2.0.0", "https://example.org"), Release("3.0.0", draft: true) });
        Assert.Equal(expected, UpdateService.Select(releases, current)?.Version);
    }

    [Fact]
    public void MissingChecksumRejectsUpdate()
    {
        var data = JsonSerializer.Serialize(new[] { Release("1.0.0") }).Replace("sha256:", "missing:");
        using var json = JsonDocument.Parse(data);
        Assert.Throws<InvalidDataException>(() => UpdateService.Select(json.RootElement, "1.0.0-ci.2.1"));
    }

    private sealed class FakeHandler(byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(payload) });
    }

    [Theory]
    [InlineData("good", true)]
    [InlineData("evil", false)]
    [InlineData("goo", false)]
    [InlineData("good!", false)]
    public async Task VerifiesInstallerBeforeLaunch(string body, bool valid)
    {
        using var client = new HttpClient(new FakeHandler(System.Text.Encoding.ASCII.GetBytes(body)));
        var service = new UpdateService(client);
        var package = new UpdateService.Package("1.0.0", "https://example.org/setup.exe",
            Convert.ToHexString(SHA256.HashData("good"u8)), 4);
        using var dest = new MemoryStream();
        var copy = service.CopyVerifiedAsync(package, dest, new Progress<int>(), CancellationToken.None);
        if (!valid) await Assert.ThrowsAsync<InvalidDataException>(() => copy);
        else { await copy; Assert.Equal(4, dest.Length); }
    }
}
