using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using GameInventoryApi.DTOs;
using GameInventoryApi.Tests.Infrastructure;
using GameInventoryApi.Utils;
using Xunit;

namespace GameInventoryApi.Tests.Integration;

public class ClientVersionCheckApiTests
{
    [Fact]
    public async Task AnonymousBootstrapVersionCheck_EvaluatesQueryAndHeaderWithoutAuth()
    {
        using var host = new BackendTestServerFactory();
        // Seeded in BackendTestServerFactory: LatestVersion = "0.911", MinSupportedVersion = "0.900"

        // 1. Up-to-date via query parameter (no JWT)
        var upToDateRes = await host.Client.GetAsync("/api/system/version/check?clientVersion=0.911");
        Assert.Equal(HttpStatusCode.OK, upToDateRes.StatusCode);
        var upToDate = await upToDateRes.Content.ReadFromJsonAsync<VersionCheckResultDto>(BackendTestServerFactory.JsonOptions);
        Assert.NotNull(upToDate);
        Assert.True(upToDate!.Allowed);
        Assert.False(upToDate.ForceUpdate);
        Assert.Equal(VersionConstants.Statuses.UpToDate, upToDate.Status);

        // 2. Optional update available (between min 0.900 and latest 0.911)
        var availableRes = await host.Client.GetAsync("/api/system/version/check?clientVersion=0.905");
        Assert.Equal(HttpStatusCode.OK, availableRes.StatusCode);
        var available = await availableRes.Content.ReadFromJsonAsync<VersionCheckResultDto>(BackendTestServerFactory.JsonOptions);
        Assert.NotNull(available);
        Assert.True(available!.Allowed);
        Assert.False(available.ForceUpdate);
        Assert.True(available.UpdateAvailable);
        Assert.Equal(VersionConstants.Statuses.UpdateAvailable, available.Status);

        // 3. Outdated via X-Client-Version header fallback (no query param, no JWT)
        using var headerReq = new HttpRequestMessage(HttpMethod.Get, "/api/system/version/check");
        headerReq.Headers.Add(VersionConstants.HeaderName, "0.850");
        var outdatedRes = await host.Client.SendAsync(headerReq);
        Assert.Equal(HttpStatusCode.OK, outdatedRes.StatusCode);
        var outdated = await outdatedRes.Content.ReadFromJsonAsync<VersionCheckResultDto>(BackendTestServerFactory.JsonOptions);
        Assert.NotNull(outdated);
        Assert.False(outdated!.Allowed);
        Assert.True(outdated.ForceUpdate);
        Assert.Equal(VersionConstants.Statuses.UpdateRequired, outdated.Status);
        Assert.Equal("0.911", outdated.LatestVersion);
        Assert.Equal("0.900", outdated.MinSupportedVersion);

        // 4. Invalid / missing version returns 200 with Allowed = false
        var invalidRes = await host.Client.GetAsync("/api/system/version/check?clientVersion=bad_ver");
        Assert.Equal(HttpStatusCode.OK, invalidRes.StatusCode);
        var invalid = await invalidRes.Content.ReadFromJsonAsync<VersionCheckResultDto>(BackendTestServerFactory.JsonOptions);
        Assert.NotNull(invalid);
        Assert.False(invalid!.Allowed);
        Assert.Equal(VersionConstants.Statuses.InvalidClientVersion, invalid.Status);
    }

    [Fact]
    public async Task ClientVersionGate_BlocksOutdatedPlayerLoginWith426WhileAllowingWebLoginAndLogout()
    {
        using var host = new BackendTestServerFactory();

        // 1. Outdated game client attempting Google login with X-Client-Version -> blocked with 426
        using var outdatedLoginReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/google")
        {
            Content = JsonContent.Create(new GoogleLoginDto("mock_outdated_login"))
        };
        outdatedLoginReq.Headers.Add(VersionConstants.HeaderName, "0.850");
        var blockedRes = await host.Client.SendAsync(outdatedLoginReq);
        Assert.Equal(HttpStatusCode.UpgradeRequired, blockedRes.StatusCode);
        Assert.Contains(VersionConstants.ErrorCodeUpdateRequired, await blockedRes.Content.ReadAsStringAsync());

        // 2. Compatible game client attempting Google login with valid X-Client-Version -> 200 OK
        using var validLoginReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/google")
        {
            Content = JsonContent.Create(new GoogleLoginDto("mock_valid_login"))
        };
        validLoginReq.Headers.Add(VersionConstants.HeaderName, "0.911");
        var okRes = await host.Client.SendAsync(validLoginReq);
        Assert.Equal(HttpStatusCode.OK, okRes.StatusCode);
        var auth = await okRes.Content.ReadFromJsonAsync<AuthResponseDto>(BackendTestServerFactory.JsonOptions);
        Assert.NotNull(auth);

        // 3. Logout is annotated with [SkipClientVersionGate], so even outdated X-Client-Version can log out cleanly
        using var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        logoutReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", auth!.Token);
        logoutReq.Headers.Add(VersionConstants.HeaderName, "0.850");
        var logoutRes = await host.Client.SendAsync(logoutReq);
        Assert.Equal(HttpStatusCode.OK, logoutRes.StatusCode);
    }
}
