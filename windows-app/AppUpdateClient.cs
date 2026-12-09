using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NexaRemote.App;

internal sealed class AppUpdateClient : IDisposable
{
    private const string ManifestAddress = "https://cslink.web.id/nexa-remote/latest.json";
    private const string InstallerPathPrefix = "/nexa-remote/releases/";
    private const long MaximumManifestBytes = 64 * 1024;
    private const long MaximumInstallerBytes = 250 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly HttpClient httpClient;

    public AppUpdateClient()
    {
        httpClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromMinutes(5),
        };
    }

    public async Task<AppUpdateManifest?> CheckAsync(
        int currentBuildNumber,
        CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync(
            ManifestAddress,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        EnsureSuccess(response);
        var content = await ReadBoundedTextAsync(response, MaximumManifestBytes, cancellationToken);
        AppUpdateManifest manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<AppUpdateManifest>(content, JsonOptions)
                ?? throw new InvalidDataException("The update manifest is empty.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The update manifest is not valid JSON.", ex);
        }

        ValidateManifest(manifest);
        return manifest.BuildNumber > currentBuildNumber ? manifest : null;
    }

    public async Task<string> DownloadInstallerAsync(
        AppUpdateManifest manifest,
        IProgress<AppUpdateProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ValidateManifest(manifest);
        using var response = await httpClient.GetAsync(
            manifest.DownloadUrl,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        EnsureSuccess(response);
        if (response.Content.Headers.ContentLength is long contentLength &&
            (contentLength < 1 || contentLength > MaximumInstallerBytes))
        {
            throw new InvalidDataException("The update installer has an invalid file size.");
        }

        var updateDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NexaRemote",
            "Updates");
        Directory.CreateDirectory(updateDirectory);
        var installerPath = Path.Combine(
            updateDirectory,
            $"NexaRemoteSetup-build-{manifest.BuildNumber}.exe");
        var temporaryPath = Path.Combine(updateDirectory, $"{Guid.NewGuid():N}.download");
        var expectedBytes = response.Content.Headers.ContentLength;
        var completed = false;
        var lastReport = 0L;
        long totalBytes = 0;
        try
        {
            progress?.Report(new AppUpdateProgress("download", 0, expectedBytes));
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            {
                await using (var destination = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 64 * 1024,
                    useAsync: true))
                {
                    var buffer = new byte[64 * 1024];
                    int bytesRead;
                    while ((bytesRead = await source.ReadAsync(buffer, cancellationToken)) > 0)
                    {
                        totalBytes += bytesRead;
                        if (totalBytes > MaximumInstallerBytes)
                        {
                            throw new InvalidDataException("The update installer exceeds the maximum allowed size.");
                        }

                        hash.AppendData(buffer, 0, bytesRead);
                        await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);

                        var now = Environment.TickCount64;
                        if (now - lastReport >= 120 || totalBytes == expectedBytes)
                        {
                            lastReport = now;
                            progress?.Report(new AppUpdateProgress("download", totalBytes, expectedBytes));
                        }
                    }

                    await destination.FlushAsync(cancellationToken);
                }
            }

            if (expectedBytes is long expected && totalBytes != expected)
            {
                throw new InvalidDataException(
                    $"The update installer download was incomplete ({totalBytes} of {expected} bytes).");
            }

            progress?.Report(new AppUpdateProgress("verify", totalBytes, expectedBytes));
            var actualHash = Convert.ToHexString(hash.GetHashAndReset());
            if (!string.Equals(actualHash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The update installer did not match the SHA-256 hash in the manifest.");
            }

            File.Move(temporaryPath, installerPath, overwrite: true);
            completed = true;
            progress?.Report(new AppUpdateProgress("done", totalBytes, expectedBytes));
            return installerPath;
        }
        finally
        {
            if (!completed && File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public void Dispose() => httpClient.Dispose();

    private static async Task<string> ReadBoundedTextAsync(
        HttpResponseMessage response,
        long maximumBytes,
        CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength is long contentLength && contentLength > maximumBytes)
        {
            throw new InvalidDataException("The update manifest is larger than expected.");
        }

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var destination = new MemoryStream();
        var buffer = new byte[4096];
        int bytesRead;
        while ((bytesRead = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (destination.Length + bytesRead > maximumBytes)
            {
                throw new InvalidDataException("The update manifest is larger than expected.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
        }

        return Encoding.UTF8.GetString(destination.ToArray());
    }

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var statusCode = (int)response.StatusCode;
        if (statusCode is >= 300 and < 400)
        {
            throw new HttpRequestException("The update server redirected the request; redirects are not accepted.");
        }

        throw new HttpRequestException(
            $"The update server returned HTTP {statusCode} ({response.ReasonPhrase}).",
            inner: null,
            statusCode: response.StatusCode);
    }

    private static void ValidateManifest(AppUpdateManifest manifest)
    {
        if (manifest.BuildNumber < 1 ||
            string.IsNullOrWhiteSpace(manifest.Version) ||
            !Version.TryParse(manifest.Version, out _) ||
            string.IsNullOrWhiteSpace(manifest.ReleaseNotes) ||
            manifest.ReleaseNotes.Length > 4000 ||
            string.IsNullOrWhiteSpace(manifest.Sha256) ||
            manifest.Sha256.Length != 64 ||
            !manifest.Sha256.All(Uri.IsHexDigit))
        {
            throw new InvalidDataException("The update manifest contains invalid or incomplete release information.");
        }

        if (!Uri.TryCreate(manifest.DownloadUrl, UriKind.Absolute, out var downloadUri) ||
            downloadUri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(downloadUri.Host, "cslink.web.id", StringComparison.OrdinalIgnoreCase) ||
            downloadUri.Port != 443 ||
            downloadUri.UserInfo.Length != 0 ||
            !string.Equals(
                downloadUri.AbsolutePath,
                $"{InstallerPathPrefix}NexaRemoteSetup-build-{manifest.BuildNumber}.exe",
                StringComparison.Ordinal))
        {
            throw new InvalidDataException("The update manifest points to an untrusted installer location.");
        }
    }
}

internal sealed record AppUpdateManifest(
    int BuildNumber,
    string Version,
    string DownloadUrl,
    string Sha256,
    string ReleaseNotes);

internal sealed record AppUpdateProgress(
    string Stage,
    long ReceivedBytes,
    long? TotalBytes);
