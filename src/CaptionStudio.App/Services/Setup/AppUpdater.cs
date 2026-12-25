using System.Net;
using System.Net.Http;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using CaptionStudio.App.Services.Abstractions;

namespace CaptionStudio.App.Services.Setup;

public sealed class AppUpdater : IAppUpdater
{
    private const string LatestReleaseUrl =
        "https://api.github.com/repos/tobadagon/GreenCaptionStudio/releases/latest";
    private const string SetupNamePrefix = "GreenCaptionStudio-Setup-";
    private const string AssetPathPrefix = "/tobadagon/GreenCaptionStudio/releases/download/";
    private const string DigestPrefix = "sha256:";
    private const long MaxDownloadBytes = 300L * 1024 * 1024;

    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(10);

    private readonly HttpClient http;
    private readonly Version current;
    private readonly string downloadFolder;

    public AppUpdater(HttpClient http, Version current, string downloadFolder)
    {
        this.http = http ?? throw new ArgumentNullException(nameof(http));
        this.current = current ?? throw new ArgumentNullException(nameof(current));
        this.downloadFolder = downloadFolder ?? throw new ArgumentNullException(nameof(downloadFolder));
    }

    public async Task<UpdateCheck> CheckAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timeoutCts = new CancellationTokenSource(CheckTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestReleaseUrl);
            request.Headers.UserAgent.ParseAdd("GreenCaptionStudio");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var response = await http.SendAsync(request, linkedCts.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheck(UpdateCheckResult.NoRelease, null);
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheck(UpdateCheckResult.Failed, null);
            }

            string json = await response.Content.ReadAsStringAsync(linkedCts.Token).ConfigureAwait(false);
            return ParseCheck(json);
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new UpdateCheck(UpdateCheckResult.NoInternet, null);
        }
        catch (HttpRequestException ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ex.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheck(UpdateCheckResult.NoRelease, null);
            }

            return new UpdateCheck(ex.StatusCode is null ? UpdateCheckResult.NoInternet : UpdateCheckResult.Failed, null);
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new UpdateCheck(UpdateCheckResult.Failed, null);
        }
    }

    public async Task<string?> DownloadAsync(AppUpdate update, CancellationToken cancellationToken)
    {
        string? partPath = null;
        bool partCreated = false;

        try
        {
            if (update is null)
            {
                return null;
            }

            Directory.CreateDirectory(downloadFolder);
            string fileName = SetupFileName(update.Version);
            string finalPath = Path.GetFullPath(Path.Combine(downloadFolder, fileName));
            partPath = finalPath + ".part";

            using var timeoutCts = new CancellationTokenSource(DownloadTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
            using var request = new HttpRequestMessage(HttpMethod.Get, update.Address);
            using var response = await http.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                linkedCts.Token).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            using var input = await response.Content.ReadAsStreamAsync(linkedCts.Token).ConfigureAwait(false);
            using var output = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None);
            partCreated = true;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long total = 0;
            int read;

            while ((read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), linkedCts.Token).ConfigureAwait(false)) > 0)
            {
                if (read > MaxDownloadBytes - total)
                {
                    return null;
                }

                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), linkedCts.Token).ConfigureAwait(false);
                total += read;
            }

            await output.FlushAsync(linkedCts.Token).ConfigureAwait(false);
            string actualHash = Convert.ToHexString(hash.GetHashAndReset());
            if (!string.Equals(actualHash, update.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            output.Dispose();
            File.Move(partPath, finalPath, true);
            partCreated = false;
            return finalPath;
        }
        catch (OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        finally
        {
            if (partCreated && partPath is not null)
            {
                try
                {
                    File.Delete(partPath);
                }
                catch
                {
                    // Cleanup must not hide the download result or cancellation.
                }
            }
        }
    }

    private UpdateCheck ParseCheck(string json)
    {
        using var document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("tag_name", out JsonElement tagElement) ||
            tagElement.ValueKind != JsonValueKind.String)
        {
            return FailedCheck();
        }

        if (!TryParseVersion(tagElement.GetString(), out Version version))
        {
            return FailedCheck();
        }

        if (CompareVersions(version, current) <= 0)
        {
            return new UpdateCheck(UpdateCheckResult.UpToDate, null);
        }

        if (!root.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return FailedCheck();
        }

        string fileName = SetupFileName(version);
        AppUpdate? update = null;
        foreach (JsonElement asset in assets.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object ||
                !asset.TryGetProperty("name", out JsonElement nameElement) ||
                nameElement.ValueKind != JsonValueKind.String ||
                nameElement.GetString() != fileName)
            {
                continue;
            }

            if (update is not null || !TryReadAsset(asset, version, out AppUpdate parsed))
            {
                return FailedCheck();
            }

            update = parsed;
        }

        return update is null ? FailedCheck() : new UpdateCheck(UpdateCheckResult.Available, update);
    }

    private static bool TryReadAsset(JsonElement asset, Version version, out AppUpdate update)
    {
        update = null!;
        if (!asset.TryGetProperty("browser_download_url", out JsonElement urlElement) ||
            urlElement.ValueKind != JsonValueKind.String ||
            !asset.TryGetProperty("digest", out JsonElement digestElement) ||
            digestElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        string? url = urlElement.GetString();
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out Uri? address) || address is null ||
            !string.Equals(address.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(address.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            !address.AbsolutePath.StartsWith(AssetPathPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        string? digest = digestElement.GetString();
        if (digest is null || !digest.StartsWith(DigestPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        string hash = digest.Substring(DigestPrefix.Length);
        if (hash.Length != 64 || hash.Any(c => !Uri.IsHexDigit(c)))
        {
            return false;
        }

        update = new AppUpdate(version, address, hash);
        return true;
    }

    private static bool TryParseVersion(string? tag, out Version version)
    {
        version = null!;
        if (string.IsNullOrEmpty(tag))
        {
            return false;
        }

        if (tag[0] == 'v')
        {
            tag = tag.Substring(1);
        }

        string[] parts = tag.Split('.');
        if (parts.Length != 3 || parts.Any(part => part.Length == 0 || part.Any(c => c < '0' || c > '9')))
        {
            return false;
        }

        if (!Version.TryParse(tag, out Version? parsed) || parsed is null)
        {
            return false;
        }

        version = parsed;
        return true;
    }

    private static int CompareVersions(Version left, Version right)
    {
        int result = left.Major.CompareTo(right.Major);
        if (result != 0)
        {
            return result;
        }

        result = left.Minor.CompareTo(right.Minor);
        return result != 0 ? result : left.Build.CompareTo(right.Build);
    }

    private static string SetupFileName(Version version) => $"{SetupNamePrefix}{version.ToString(3)}.exe";

    private static UpdateCheck FailedCheck() => new(UpdateCheckResult.Failed, null);
}
