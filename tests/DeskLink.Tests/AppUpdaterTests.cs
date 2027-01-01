using DeskLink.Network;
using Xunit;

namespace DeskLink.Tests;

public sealed class AppUpdaterTests
{
    [Theory]
    [InlineData("v1.4.0", "1.3.0", true)]
    [InlineData("v1.10.0", "1.9.0", true)]
    [InlineData("2.0", "1.9.9", true)]
    [InlineData("v1.4.0", "1.4.0", false)]
    [InlineData("v1.3.0", "1.4.0", false)]
    [InlineData("v1.4.0-beta.1", "1.4.0", false)]
    [InlineData("invalid", "1.4.0", false)]
    [InlineData("", "1.4.0", false)]
    public void IsNewerVersion_ComparesSemanticVersions(string latestTag, string currentVersion, bool expected)
    {
        Assert.Equal(expected, AppUpdater.IsNewerVersion(latestTag, currentVersion));
    }

    [Fact]
    public void ParseReleaseJson_ExtractsAssetsAndNewerFlag()
    {
        const string sample = """
            {
              "tag_name": "v1.5.0",
              "html_url": "https://github.com/Deks61/desklink/releases/tag/v1.5.0",
              "body": "Bug fixes and speed improvements",
              "assets": [
                {
                  "name": "DeskLink.exe",
                  "size": 83000000,
                  "browser_download_url": "https://github.com/Deks61/desklink/releases/download/v1.5.0/DeskLink.exe"
                },
                {
                  "name": "DeskLink.apk",
                  "size": 60000,
                  "browser_download_url": "https://github.com/Deks61/desklink/releases/download/v1.5.0/DeskLink.apk"
                },
                {
                  "name": "SHA256SUMS.txt",
                  "size": 160,
                  "browser_download_url": "https://github.com/Deks61/desklink/releases/download/v1.5.0/SHA256SUMS.txt"
                }
              ]
            }
            """;

        var info = AppUpdater.ParseReleaseJson(sample, "1.4.0");
        Assert.NotNull(info);
        Assert.True(info!.IsNewer);
        Assert.Equal("v1.5.0", info.TagName);
        Assert.Equal("1.5.0", info.Version);
        Assert.Equal(83000000, info.ExeSize);
        Assert.EndsWith("/DeskLink.exe", info.ExeUrl);
        Assert.EndsWith("/DeskLink.apk", info.ApkUrl);
        Assert.EndsWith("/SHA256SUMS.txt", info.Sha256SumsUrl);
    }

    [Fact]
    public void ParseSha256ForFile_MatchesCaseInsensitively_AndReturnsNullWhenMissing()
    {
        string exeHash = new('a', 64);
        string apkHash = new('B', 64);
        string sums = $"{exeHash}  DeskLink.exe\n{apkHash}  *dist/DeskLink.apk\n";

        Assert.Equal(exeHash, AppUpdater.ParseSha256ForFile(sums, "desklink.exe"));
        Assert.Equal(apkHash.ToLowerInvariant(), AppUpdater.ParseSha256ForFile(sums, "DeskLink.apk"));
        Assert.Null(AppUpdater.ParseSha256ForFile(sums, "other.zip"));
        Assert.Null(AppUpdater.ParseSha256ForFile("not-a-hash  DeskLink.exe", "DeskLink.exe"));
    }
}
