using System.Security.Claims;
using GameInventoryApi.Services;

namespace GameInventoryApi.Utils;

public static class ClientVersionGateMiddlewareExtensions
{
    /// <summary>
    /// Enforces HTTP 426 Upgrade Required when a non-staff client explicitly sends X-Client-Version
    /// to an endpoint that is not marked with [SkipClientVersionGate] and fails version validation.
    /// </summary>
    public static IApplicationBuilder UseClientVersionGate(this IApplicationBuilder app)
    {
        return app.Use(async (context, next) =>
        {
            var clientVersionRaw = context.Request.Headers[VersionConstants.HeaderName].FirstOrDefault()?.Trim();
            if (!string.IsNullOrEmpty(clientVersionRaw))
            {
                var endpoint = context.GetEndpoint();
                bool isSkippedEndpoint = endpoint == null
                    || endpoint.Metadata.GetMetadata<SkipClientVersionGateAttribute>() != null;

                bool isStaffOrNonPlayer = context.User?.Identity?.IsAuthenticated == true
                    && !string.Equals(
                        AdminSecurityHelper.NormalizeRoleName(context.User.FindFirst(ClaimTypes.Role)?.Value ?? "Player"),
                        "Player",
                        StringComparison.OrdinalIgnoreCase);

                if (!isSkippedEndpoint && !isStaffOrNonPlayer)
                {
                    var versionSvc = context.RequestServices.GetRequiredService<IGameVersionService>();
                    var checkResult = await versionSvc.CheckClientVersionAsync(clientVersionRaw);

                    if (!checkResult.Allowed)
                    {
                        context.Response.StatusCode = StatusCodes.Status426UpgradeRequired;
                        context.Response.ContentType = "application/json";
                        await context.Response.WriteAsJsonAsync(new
                        {
                            code = VersionConstants.ErrorCodeUpdateRequired,
                            status = checkResult.Status,
                            clientVersion = checkResult.ClientVersion,
                            minSupportedVersion = checkResult.MinSupportedVersion,
                            latestVersion = checkResult.LatestVersion,
                            downloadUrl = checkResult.DownloadUrl,
                            checkedAtUtc = checkResult.CheckedAtUtc
                        });
                        return;
                    }
                }
            }

            await next();
        });
    }
}
