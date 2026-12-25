using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CaptionStudio.App.Services.Abstractions;
using CaptionStudio.App.Services.Setup;
using Xunit;

namespace CaptionStudio.Tests;

public class AppUpdaterTests
{
    private const string DownloadUrl =
        "https://github.com/tobadagon/GreenCaptionStudio/releases/download/v2.0.0/GreenCaptionStudio-Setup-2.0.0.exe";
    private const string ExpectedName = "GreenCaptionStudio-Setup-2.0.0.exe";
    private const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly Version Current = new(1, 0, 0);

    [Theory]
    [InlineData("2.0.0")]
    [InlineData("v2.0.0")]
    public async Task CheckAsync_NewerVersion_ReturnsAvailableAndSendsHeaders(string tag)
    {
        var handler = Replying(HttpStatusCode.OK, ReleaseJson(tag));
        using var http = new HttpClient(handler);
        var updater = new AppUpdater(http, new Version(1, 9, 9), "unused");

        UpdateCheck result = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(UpdateCheckResult.Available, result.Result);
        Assert.NotNull(result.Update);
        Assert.Equal(new Version(2, 0, 0), result.Update.Version);
        Assert.Equal(new Uri(DownloadUrl), result.Update.Address);
        Assert.Equal(Hash, result.Update.Sha256);

        HttpRequestMessage request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(
            "https://api.github.com/repos/tobadagon/GreenCaptionStudio/releases/latest",
            request.RequestUri!.ToString());
        Assert.Equal("GreenCaptionStudio", Assert.Single(request.Headers.GetValues("User-Agent")));
        Assert.Equal("application/vnd.github+json", Assert.Single(request.Headers.GetValues("Accept")));
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("v0.9.9")]
    public async Task CheckAsync_SameOrOlderVersion_ReturnsUpToDate(string tag)
    {
        var handler = Replying(HttpStatusCode.OK, ReleaseJson(tag));
        using var http = new HttpClient(handler);
        var updater = new AppUpdater(http, Current, "unused");

        UpdateCheck result = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(UpdateCheckResult.UpToDate, result.Result);
        Assert.Null(result.Update);
    }

    [Fact]
    public async Task CheckAsync_NotFound_ReturnsNoRelease()
    {
        var handler = Replying(HttpStatusCode.NotFound, string.Empty);
        using var http = new HttpClient(handler);
        var updater = new AppUpdater(http, Current, "unused");

        UpdateCheck result = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(UpdateCheckResult.NoRelease, result.Result);
        Assert.Null(result.Update);
    }

    [Fact]
    public async Task CheckAsync_ConnectionFailure_ReturnsNoInternet()
    {
        var handler = new FakeHandler((_, _) => throw new HttpRequestException("offline"));
        using var http = new HttpClient(handler);
        var updater = new AppUpdater(http, Current, "unused");

        UpdateCheck result = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(UpdateCheckResult.NoInternet, result.Result);
        Assert.Null(result.Update);
    }

    [Fact]
    public async Task CheckAsync_Status500_ReturnsFailed()
    {
        var handler = Replying(HttpStatusCode.InternalServerError, string.Empty);
        using var http = new HttpClient(handler);
        var updater = new AppUpdater(http, Current, "unused");

        UpdateCheck result = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(UpdateCheckResult.Failed, result.Result);
        Assert.Null(result.Update);
    }

    [Fact]
    public async Task CheckAsync_BadJson_ReturnsFailed()
    {
        var handler = Replying(HttpStatusCode.OK, "not json");
        using var http = new HttpClient(handler);
        var updater = new AppUpdater(http, Current, "unused");

        UpdateCheck result = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(UpdateCheckResult.Failed, result.Result);
        Assert.Null(result.Update);
    }

    [Theory]
    [InlineData("https://example.com/tobadagon/GreenCaptionStudio/releases/download/v2.0.0/setup.exe", Hash, ExpectedName)]
    [InlineData("http://github.com/tobadagon/GreenCaptionStudio/releases/download/v2.0.0/setup.exe", Hash, ExpectedName)]
    [InlineData(DownloadUrl, null, ExpectedName)]
    [InlineData(DownloadUrl, Hash, "GreenCaptionStudio-Setup-9.9.9.exe")]
    public async Task CheckAsync_InvalidOrMissingAsset_ReturnsFailed(string url, string? hash, string name)
    {
        var handler = Replying(HttpStatusCode.OK, ReleaseJson("v2.0.0", name, url, hash));
        using var http = new HttpClient(handler);
        var updater = new AppUpdater(http, Current, "unused");

        UpdateCheck result = await updater.CheckAsync(CancellationToken.None);

        Assert.Equal(UpdateCheckResult.Failed, result.Result);
        Assert.Null(result.Update);
    }

    [Fact]
    public async Task DownloadAsync_RightHash_MovesFileAndReturnsFullPath()
    {
        using var folder = new TempFolder();
        byte[] content = Encoding.UTF8.GetBytes("setup contents");
        string hash = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        var handler = BytesReplying(content);
        using var http = new HttpClient(handler);
        var updater = new AppUpdater(http, Current, folder.Folder);
        var update = new AppUpdate(new Version(2, 0, 0), new Uri(DownloadUrl), hash);

        string? path = await updater.DownloadAsync(update, CancellationToken.None);

        string expected = Path.GetFullPath(Path.Combine(folder.Folder, ExpectedName));
        Assert.Equal(expected, path);
        Assert.Equal(content, File.ReadAllBytes(expected));
        Assert.Empty(Directory.GetFiles(folder.Folder, "*.part"));
    }

    [Fact]
    public async Task DownloadAsync_WrongHash_ReturnsNullAndDeletesPart()
    {
        using var folder = new TempFolder();
        byte[] content = Encoding.UTF8.GetBytes("setup contents");
        var handler = BytesReplying(content);
        using var http = new HttpClient(handler);
        var updater = new AppUpdater(http, Current, folder.Folder);
        var update = new AppUpdate(new Version(2, 0, 0), new Uri(DownloadUrl), new string('0', 64));

        string? path = await updater.DownloadAsync(update, CancellationToken.None);

        Assert.Null(path);
        Assert.Empty(Directory.GetFiles(folder.Folder, "*.part"));
        Assert.False(File.Exists(Path.Combine(folder.Folder, ExpectedName)));
    }

    [Fact]
    public async Task DownloadAsync_NotFound_ReturnsNullAndLeavesNoPart()
    {
        using var folder = new TempFolder();
        var handler = Replying(HttpStatusCode.NotFound, string.Empty);
        using var http = new HttpClient(handler);
        var updater = new AppUpdater(http, Current, folder.Folder);
        var update = new AppUpdate(new Version(2, 0, 0), new Uri(DownloadUrl), Hash);

        string? path = await updater.DownloadAsync(update, CancellationToken.None);

        Assert.Null(path);
        Assert.Empty(Directory.GetFiles(folder.Folder, "*.part"));
    }

    private static string ReleaseJson(
        string tag,
        string? name = ExpectedName,
        string? url = DownloadUrl,
        string? hash = Hash)
    {
        var asset = new Dictionary<string, string?>
        {
            ["name"] = name,
            ["browser_download_url"] = url,
        };
        if (hash is not null)
        {
            asset["digest"] = "sha256:" + hash;
        }

        return JsonSerializer.Serialize(new { tag_name = tag, assets = new[] { asset } });
    }

    private static FakeHandler Replying(HttpStatusCode status, string body) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        }));

    private static FakeHandler BytesReplying(byte[] content) =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(content),
        }));

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond;

        public FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        {
            this.respond = respond;
        }

        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return respond(request, cancellationToken);
        }
    }

    private sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            Folder = Path.Combine(
                Path.GetTempPath(),
                "opencode",
                "CaptionStudio.AppUpdaterTests",
                Guid.NewGuid().ToString("N"));
        }

        public string Folder { get; }

        public void Dispose()
        {
            if (Directory.Exists(Folder))
            {
                Directory.Delete(Folder, true);
            }
        }
    }
}
