using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using SnapStep.Studio;

namespace SnapStep.Tests;

public class ReleaseUpdateTests
{
    private static readonly Version Installed = new(2, 0, 0);
    private static readonly byte[] Installer = [1, 2, 3, 4];
    private static readonly string Digest = "sha256:" + Convert.ToHexString(SHA256.HashData(Installer));
    private const string AssetName = "SnapStep-2.0.1-x64.msi";
    private const string Download = "https://github.com/rleonard55/SnapStep/releases/download/v2.0.1/" + AssetName;

    [Theory]
    [InlineData("v2.0.0", false, false)]
    [InlineData("v1.9.9", false, false)]
    [InlineData("v2.0.1-preview.7", false, false)]
    [InlineData("v2.0.1", true, false)]
    [InlineData("v2.0.1", false, true)]
    public async Task SkipsIneligibleReleases(string tag, bool draft, bool prerelease)
    {
        using var client = new HttpClient(new Transport(_ => Metadata(tag, draft, prerelease)));
        Assert.Null(await new ReleaseUpdates(client).CheckAsync(Installed, CancellationToken.None));
    }

    [Fact]
    public async Task APreviewCanUpdateToItsStableVersion()
    {
        using var client = new HttpClient(new Transport(_ => Metadata()));
        var stable = new Version(2, 0, 1);
        Assert.Equal(stable, (await new ReleaseUpdates(client).CheckAsync(stable, CancellationToken.None, allowSameVersion: true))?.Version);
    }

    [Theory]
    [InlineData("Other-2.0.1-x64.msi", true)]
    [InlineData(AssetName, false)]
    public async Task RejectsMissingOrUnverifiableInstaller(string name, bool hasDigest)
    {
        using var client = new HttpClient(new Transport(_ => Metadata(name: name, hasDigest: hasDigest)));
        await Assert.ThrowsAsync<InvalidDataException>(() => new ReleaseUpdates(client).CheckAsync(Installed, CancellationToken.None));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task PublishesOnlyAnIntactInstallerFromGitHub(bool altered, bool foreignRedirect)
    {
        var asset = new Uri(foreignRedirect ? "https://example.invalid/asset" : "https://release-assets.githubusercontent.com/asset");
        using var client = new HttpClient(new Transport(uri =>
        {
            if (uri == ReleaseUpdates.Feed)
            {
                Assert.Equal("https://api.github.com/repos/rleonard55/SnapStep/releases/latest", uri.AbsoluteUri);
                return Metadata();
            }
            if (uri.AbsoluteUri == Download)
                return new(HttpStatusCode.Found) { Headers = { Location = asset } };
            Assert.False(foreignRedirect);
            Assert.Equal(asset, uri);
            return new(HttpStatusCode.OK) { Content = new ByteArrayContent(altered ? [4, 3, 2, 1] : Installer) };
        }));
        var updates = new ReleaseUpdates(client);
        var update = Assert.IsType<ReleaseUpdate>(await updates.CheckAsync(Installed, CancellationToken.None));
        Assert.Equal(Download, update.Download.AbsoluteUri);
        Assert.Equal(AssetName, update.FileName);
        var folder = Directory.CreateTempSubdirectory("SnapStep_updates_");
        try
        {
            if (altered || foreignRedirect)
            {
                await Assert.ThrowsAsync<InvalidDataException>(() => updates.DownloadAsync(update, folder.FullName, CancellationToken.None));
                Assert.Empty(folder.GetFileSystemInfos());
            }
            else
            {
                string path = await updates.DownloadAsync(update, folder.FullName, CancellationToken.None);
                Assert.Equal(Path.Combine(folder.FullName, AssetName), path);
                Assert.Equal(Installer, await File.ReadAllBytesAsync(path));
                Assert.Single(folder.GetFileSystemInfos());
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    private static HttpResponseMessage Metadata(string tag = "v2.0.1", bool draft = false, bool prerelease = false,
        string name = AssetName, bool hasDigest = true) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            tag_name = tag, draft, prerelease,
            assets = new[] { new { name, state = "uploaded", size = Installer.Length, digest = hasDigest ? Digest : null,
                browser_download_url = "https://example.invalid/installer.msi" } }
        }))
    };

    private sealed class Transport(Func<Uri, HttpResponseMessage> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handle(request.RequestUri!));
    }
}
