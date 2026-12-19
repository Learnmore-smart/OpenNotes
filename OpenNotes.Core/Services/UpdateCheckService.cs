#nullable enable

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace Caelum.Services;

public enum UpdateCheckFailureKind
{
    Network,
    Timeout,
    HttpStatus,
    InvalidResponse
}

public sealed record UpdateCheckResult(
    Version InstalledVersion,
    Version LatestVersion,
    Uri ReleaseUri)
{
    public bool IsUpdateAvailable => LatestVersion > InstalledVersion;
    internal UpdateInstaller? Installer { get; init; }
}

internal sealed record UpdateInstaller(Uri DownloadUri, string Sha256, long Size);

public sealed class UpdateCheckException : Exception
{
    public UpdateCheckException(
        UpdateCheckFailureKind kind,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
    }

    public UpdateCheckFailureKind Kind { get; }
}

public sealed class UpdateCheckService
{
    private const long MaxInstallerBytes = 256 * 1024 * 1024;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan BackgroundCheckInterval = TimeSpan.FromHours(6);
    private static readonly string[] TrustedReleasePathPrefixes =
    {
        "/Learnmore-smart/OpenNotes/releases/",
        "/Learnmore-smart/Windows-Notes/releases/"
    };

    private readonly HttpClient _httpClient;
    private readonly TimeSpan _requestTimeout;

    public static readonly Uri LatestReleaseApiUri =
        new("https://api.github.com/repos/Learnmore-smart/OpenNotes/releases/latest");

    internal static readonly Uri LegacyLatestReleaseApiUri =
        new("https://api.github.com/repos/Learnmore-smart/Windows-Notes/releases/latest");

    public UpdateCheckService(HttpClient? httpClient = null)
        : this(httpClient ?? new HttpClient(), DefaultTimeout)
    {
    }

    internal UpdateCheckService(HttpClient httpClient, TimeSpan requestTimeout)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        if (requestTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(requestTimeout));

        _httpClient = httpClient;
        _requestTimeout = requestTimeout;
    }

    public async Task<UpdateCheckResult> CheckAsync(
        Version installedVersion,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(installedVersion);
        Version normalizedInstalled = NormalizeVersion(installedVersion);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_requestTimeout);

        try
        {
            HttpResponseMessage response = await SendLatestReleaseRequestAsync(
                LatestReleaseApiUri,
                normalizedInstalled,
                timeout.Token).ConfigureAwait(false);
            try
            {
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    response.Dispose();
                    response = await SendLatestReleaseRequestAsync(
                        LegacyLatestReleaseApiUri,
                        normalizedInstalled,
                        timeout.Token).ConfigureAwait(false);
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new UpdateCheckException(
                        UpdateCheckFailureKind.HttpStatus,
                        $"GitHub returned HTTP {(int)response.StatusCode}.");
                }

                string json = await response.Content
                    .ReadAsStringAsync(timeout.Token)
                    .ConfigureAwait(false);
                return ParseResponse(json, normalizedInstalled);
            }
            finally
            {
                response.Dispose();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new UpdateCheckException(
                UpdateCheckFailureKind.Timeout,
                "The update request timed out.",
                ex);
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateCheckException(
                UpdateCheckFailureKind.Network,
                "The update request could not reach GitHub.",
                ex);
        }
    }

    internal static bool IsInstalledCopy() => Directory
        .EnumerateFiles(AppContext.BaseDirectory, "unins*.exe")
        .Any(path => File.Exists(Path.ChangeExtension(path, ".dat")));

    internal async Task<string> DownloadInstallerAsync(
        UpdateCheckResult update, CancellationToken cancellationToken)
    {
        if (!update.IsUpdateAvailable || update.Installer is not { } installer)
            throw new InvalidOperationException("No verified installer is available.");

        string path = Path.Combine(Path.GetTempPath(), $"OpenNotes-Setup-{Guid.NewGuid():N}.exe");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        bool verified = false;
        try
        {
            using var response = await _httpClient.GetAsync(installer.DownloadUri,
                HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var finalUri = response.RequestMessage?.RequestUri ?? installer.DownloadUri;
            if (finalUri.Scheme != Uri.UriSchemeHttps || !finalUri.IsDefaultPort
                || (finalUri.Host != "github.com" && finalUri.Host != "release-assets.githubusercontent.com"
                    && finalUri.Host != "objects.githubusercontent.com")
                || (response.Content.Headers.ContentLength is long length && length != installer.Size))
            {
                throw new InvalidDataException("The installer download did not match its release metadata.");
            }

            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, useAsync: true);
            using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            long remaining = installer.Size;
            int read;
            while ((read = await input.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
            {
                remaining -= read;
                if (remaining < 0)
                    throw new InvalidDataException("The installer download exceeded its release size.");
                sha256.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
            }

            await output.FlushAsync(timeout.Token).ConfigureAwait(false);
            if (remaining != 0 || !Convert.ToHexString(sha256.GetHashAndReset())
                .Equals(installer.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("The installer download failed its SHA-256 check.");
            }

            verified = true;
            return path;
        }
        finally
        {
            if (!verified)
                File.Delete(path);
        }
    }

    internal static void LaunchInstaller(string path)
    {
        using var installer = Process.Start(new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true,
            Arguments = "/NOFORCECLOSEAPPLICATIONS /NORESTART"
        });
    }

    internal static Version ParseReleaseVersion(string tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            throw new FormatException("The release tag is empty.");

        string normalized = tag.Trim();
        if (normalized.StartsWith('v') || normalized.StartsWith('V'))
            normalized = normalized[1..];

        string[] parts = normalized.Split('.');
        if (parts.Length is < 2 or > 4)
            throw new FormatException("The release tag must have two to four parts.");

        var values = new int[4];
        for (int index = 0; index < parts.Length; index++)
        {
            if (!int.TryParse(parts[index], out int value) || value < 0)
                throw new FormatException("The release tag contains a non-numeric part.");

            values[index] = value;
        }

        return new Version(values[0], values[1], values[2], values[3]);
    }

    internal static bool IsTrustedReleaseUri(Uri? uri)
    {
        if (uri is not { IsAbsoluteUri: true } ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (string prefix in TrustedReleasePathPrefixes)
        {
            if (uri.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private async Task<HttpResponseMessage> SendLatestReleaseRequestAsync(
        Uri requestUri,
        Version installedVersion,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        // Announce the caller's real channel: the WPF shell reports its 5.x
        // assembly version, the WinUI shell its 6.x one — the shared
        // ProductInfo.Version constant would mislabel the WinUI requests.
        request.Headers.UserAgent.ParseAdd($"OpenNotes/{installedVersion}");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static UpdateCheckResult ParseResponse(
        string json,
        Version installedVersion)
    {
        try
        {
            var release = JsonSerializer.Deserialize<LatestReleaseResponse>(json);
            Version latestVersion = ParseReleaseVersion(release?.TagName ?? string.Empty);
            if (!Uri.TryCreate(release?.HtmlUrl, UriKind.Absolute, out Uri? releaseUri) ||
                !IsTrustedReleaseUri(releaseUri))
            {
                throw new FormatException("The release URL is missing or untrusted.");
            }

            return new UpdateCheckResult(installedVersion, latestVersion, releaseUri)
            {
                Installer = GetInstaller(release!, releaseUri)
            };
        }
        catch (Exception ex) when (
            ex is JsonException or FormatException or OverflowException)
        {
            throw new UpdateCheckException(
                UpdateCheckFailureKind.InvalidResponse,
                "GitHub returned an invalid release response.",
                ex);
        }
    }

    private static UpdateInstaller? GetInstaller(LatestReleaseResponse release, Uri releaseUri)
    {
        if (release.Prerelease || release.Draft || release.Assets is not { } assets)
            return null;

        string tag = release.TagName!.Trim();
        string name = $"OpenNotes-Setup-{tag.TrimStart('v', 'V')}.exe";
        string releasePrefix = releaseUri.AbsolutePath[..releaseUri.AbsolutePath.IndexOf("/releases/",
            StringComparison.OrdinalIgnoreCase)];
        string expectedPath = $"{releasePrefix}/releases/download/{tag}/{name}";
        foreach (var asset in assets)
        {
            if (asset?.Name != name || asset.Size is <= 0 or > MaxInstallerBytes
                || asset.Digest is not { Length: 71 } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal)
                || !digest[7..].All(Uri.IsHexDigit)
                || !Uri.TryCreate(asset.DownloadUrl, UriKind.Absolute, out Uri? downloadUri)
                || !IsTrustedReleaseUri(downloadUri) || !downloadUri.IsDefaultPort
                || downloadUri.UserInfo.Length != 0 || downloadUri.Query.Length != 0 || downloadUri.Fragment.Length != 0
                || !downloadUri.AbsolutePath.Equals(expectedPath, StringComparison.Ordinal))
            {
                continue;
            }

            return new UpdateInstaller(downloadUri, digest[7..], asset.Size);
        }

        return null;
    }

    private static Version NormalizeVersion(Version version)
    {
        return new Version(
            version.Major,
            version.Minor,
            Math.Max(version.Build, 0),
            Math.Max(version.Revision, 0));
    }

    private sealed class LatestReleaseResponse
    {
        [JsonPropertyName("tag_name")]
        public string? TagName { get; init; }

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; init; }

        [JsonPropertyName("prerelease")]
        public bool Prerelease { get; init; }

        [JsonPropertyName("draft")]
        public bool Draft { get; init; }

        [JsonPropertyName("assets")]
        public ReleaseAsset?[]? Assets { get; init; }
    }

    private sealed class ReleaseAsset
    {
        [JsonPropertyName("name")]
        public string? Name { get; init; }

        [JsonPropertyName("browser_download_url")]
        public string? DownloadUrl { get; init; }

        [JsonPropertyName("digest")]
        public string? Digest { get; init; }

        [JsonPropertyName("size")]
        public long Size { get; init; }
    }
}
