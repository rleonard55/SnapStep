using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SnapStep.Studio;

internal sealed record ReleaseUpdate(Version Version, Uri Download, string FileName, long Size, byte[] Sha256);

internal sealed class ReleaseUpdates(HttpClient client)
{
    internal static readonly Uri Feed = new("https://api.github.com/repos/rleonard55/SnapStep/releases/latest");
    private const string Releases = "https://github.com/rleonard55/SnapStep/releases/download/";
    private const int MetadataLimit = 1024 * 1024;
    private const int InstallerLimit = 512 * 1024 * 1024;

    private sealed record Asset(string? Name, string? State, long Size, string? Digest);
    private sealed record Release([property: JsonPropertyName("tag_name")] string? Tag, bool Draft, bool Prerelease, Asset[]? Assets);

    internal async Task<ReleaseUpdate?> CheckAsync(Version installed, CancellationToken cancellation, bool allowSameVersion = false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var ct = timeout.Token;
        using var request = new HttpRequestMessage(HttpMethod.Get, Feed);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MetadataLimit) throw new InvalidDataException("Release metadata is too large.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var bytes = new byte[MetadataLimit + 1];
        int length = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken: ct).ConfigureAwait(false);
        if (length > MetadataLimit) throw new InvalidDataException("Release metadata is too large.");
        var release = JsonSerializer.Deserialize<Release>(bytes.AsSpan(0, length), JsonSerializerOptions.Web);
        if (release is not { Draft: false, Prerelease: false, Tag: { Length: > 1 and < 25 } tag } || tag[0] != 'v' ||
            !Version.TryParse(tag.AsSpan(1), out var version) || version.Build < 0 || version.Revision != -1 ||
            tag != $"v{version}" || version < installed || version == installed && !allowSameVersion) return null;

        string name = $"SnapStep-{version}-x64.msi";
        var assets = release.Assets?.Where(asset => asset?.Name == name).Take(2).ToArray();
        if (assets is not [Asset { State: "uploaded", Size: > 0 and <= InstallerLimit, Digest: { Length: 71 } digest } installer] ||
            !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest.AsSpan(7).ToArray().All(Uri.IsHexDigit))
            throw new InvalidDataException("The release does not have a verifiable Windows installer.");
        return new(version, new Uri(Releases + tag + "/" + name), name, installer.Size, Convert.FromHexString(digest.AsSpan(7)));
    }

    internal async Task<string> DownloadAsync(ReleaseUpdate update, string folder, CancellationToken cancellation)
    {
        Directory.CreateDirectory(folder);
        ProjectFolders.CheckLocation(folder);
        string temp = Path.Combine(folder, $".update-{Guid.NewGuid():N}.tmp");
        string destination = Path.Combine(folder, update.FileName);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var ct = timeout.Token;
        try
        {
            using var response = await OpenInstallerAsync(update.Download, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is { } advertised && advertised != update.Size)
                throw new InvalidDataException("The installer size does not match the release.");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                var buffer = new byte[65536];
                long total = 0;
                int read;
                while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > update.Size) throw new InvalidDataException("The installer size does not match the release.");
                    hash.AppendData(buffer.AsSpan(0, read));
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
                if (total != update.Size || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), update.Sha256))
                    throw new InvalidDataException("The installer failed its SHA-256 check.");
            }
            File.Move(temp, destination, overwrite: true);
            return destination;
        }
        finally { File.Delete(temp); }
    }

    private async Task<HttpResponseMessage> OpenInstallerAsync(Uri uri, CancellationToken ct)
    {
        for (int redirects = 0; redirects < 4; redirects++)
        {
            var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308)) return response;
            using (response)
            {
                var location = response.Headers.Location;
                if (location == null || !Uri.TryCreate(uri, location, out var next) || next.Scheme != Uri.UriSchemeHttps ||
                    !next.IsDefaultPort || next.UserInfo.Length != 0 || next.Host is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                    throw new InvalidDataException("The installer redirected outside GitHub release storage.");
                uri = next;
            }
        }
        throw new InvalidDataException("The installer exceeded the redirect limit.");
    }
}
