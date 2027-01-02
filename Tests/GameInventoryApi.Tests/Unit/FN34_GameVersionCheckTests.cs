using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;
using GameInventoryApi.Utils;
using Xunit;

namespace GameInventoryApi.Tests.Unit;

public class FN34_GameVersionCheckTests
{
    private static (GameVersionService Service, InMemoryMongoRepository<GameVersionConfig> Repo) CreateService(
        string latestVersion = "0.917",
        string minSupportedVersion = "0.915",
        string downloadUrl = "https://example.test/pactkeeper.zip",
        string patchNotes = "Patch notes")
    {
        var versionRepo = new InMemoryMongoRepository<GameVersionConfig>();
        var auditRepo = new InMemoryMongoRepository<AdminAuditLog>();

        versionRepo.CreateAsync(new GameVersionConfig
        {
            LatestVersion = latestVersion,
            MinSupportedVersion = minSupportedVersion,
            DownloadUrl = downloadUrl,
            PatchNotes = patchNotes,
            UpdatedAt = DateTime.UtcNow
        }).GetAwaiter().GetResult();

        return (new GameVersionService(versionRepo, auditRepo), versionRepo);
    }

    [Theory]
    [InlineData("0.917", "0.917", 0)]
    [InlineData("v0.917", "0.917", 0)]
    [InlineData(" V0.917.0 ", "0.917", 0)]
    [InlineData("0.911", "0.917", -1)]
    [InlineData("0.918", "0.917", 1)]
    [InlineData("1.0", "0.999", 1)]
    public void VersionComparer_ComparesNormalizedVersionsAccurately(string left, string right, int expectedSign)
    {
        int cmp = Math.Sign(VersionComparer.Compare(left, right));
        Assert.Equal(expectedSign, cmp);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("v")]
    [InlineData("abc")]
    [InlineData("0..917")]
    [InlineData("0.-1")]
    public void VersionComparer_RejectsInvalidFormats(string? invalid)
    {
        Assert.False(VersionComparer.TryNormalize(invalid, out _, out _));
    }

    [Fact]
    public async Task CheckClientVersion_WhenEqualOrNewerThanLatest_ReturnsUpToDateAndAllowed()
    {
        var (svc, _) = CreateService(latestVersion: "0.917", minSupportedVersion: "0.917");

        var exact = await svc.CheckClientVersionAsync("v0.917");
        Assert.True(exact.Allowed);
        Assert.False(exact.ForceUpdate);
        Assert.False(exact.UpdateAvailable);
        Assert.Equal(VersionConstants.Statuses.UpToDate, exact.Status);
        Assert.Equal("0.917", exact.ClientVersion);
        Assert.Equal("0.917", exact.LatestVersion);

        var newer = await svc.CheckClientVersionAsync("0.918");
        Assert.True(newer.Allowed);
        Assert.False(newer.ForceUpdate);
        Assert.False(newer.UpdateAvailable);
        Assert.Equal(VersionConstants.Statuses.UpToDate, newer.Status);
    }

    [Fact]
    public async Task CheckClientVersion_WhenBetweenMinAndLatest_ReturnsUpdateAvailableAndAllowed()
    {
        var (svc, _) = CreateService(latestVersion: "0.917", minSupportedVersion: "0.915");

        var result = await svc.CheckClientVersionAsync("0.916");
        Assert.True(result.Allowed);
        Assert.False(result.ForceUpdate);
        Assert.True(result.UpdateAvailable);
        Assert.Equal(VersionConstants.Statuses.UpdateAvailable, result.Status);
    }

    [Fact]
    public async Task CheckClientVersion_WhenBelowMinSupported_ReturnsUpdateRequiredAndBlocked()
    {
        var (svc, _) = CreateService(latestVersion: "0.917", minSupportedVersion: "0.917", downloadUrl: "https://example.test/v0917.zip");

        var result = await svc.CheckClientVersionAsync("0.912");
        Assert.False(result.Allowed);
        Assert.True(result.ForceUpdate);
        Assert.True(result.UpdateAvailable);
        Assert.Equal(VersionConstants.Statuses.UpdateRequired, result.Status);
        Assert.Equal("https://example.test/v0917.zip", result.DownloadUrl);
    }

    [Fact]
    public async Task CheckClientVersion_WhenInvalidOrEmpty_ReturnsInvalidClientVersionAndBlocked()
    {
        var (svc, _) = CreateService();

        var emptyResult = await svc.CheckClientVersionAsync("   ");
        Assert.False(emptyResult.Allowed);
        Assert.True(emptyResult.ForceUpdate);
        Assert.Equal(VersionConstants.Statuses.InvalidClientVersion, emptyResult.Status);

        var junkResult = await svc.CheckClientVersionAsync("not-a-version");
        Assert.False(junkResult.Allowed);
        Assert.True(junkResult.ForceUpdate);
        Assert.Equal(VersionConstants.Statuses.InvalidClientVersion, junkResult.Status);
    }

    [Fact]
    public async Task CheckClientVersion_ReflectsDynamicAdminVersionUpdateImmediately()
    {
        var (svc, _) = CreateService(latestVersion: "0.917", minSupportedVersion: "0.917");

        var before = await svc.CheckClientVersionAsync("0.917");
        Assert.True(before.Allowed);

        await svc.UpdateVersionConfigAsync(new UpdateGameVersionDto
        {
            LatestVersion = "0.918",
            MinSupportedVersion = "0.918",
            DownloadUrl = "https://example.test/v0918.zip",
            PatchNotes = "Release 0.918"
        }, "admin");

        var after = await svc.CheckClientVersionAsync("0.917");
        Assert.False(after.Allowed);
        Assert.True(after.ForceUpdate);
        Assert.Equal(VersionConstants.Statuses.UpdateRequired, after.Status);
        Assert.Equal("0.918", after.LatestVersion);
        Assert.Equal("https://example.test/v0918.zip", after.DownloadUrl);
    }
}
