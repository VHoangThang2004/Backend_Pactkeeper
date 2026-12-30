using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using GameInventoryApi.Models;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace GameInventoryApi.Services;

/// <summary>
/// The login of one game server process: made when the backend starts it, valid only for its own match.
/// Belongs to no account, so matches running at the same time can't replace each other's session.
/// </summary>
public static class MatchServerToken
{
    // Passed as an environment variable: launch arguments are written to the match log and visible in `ps`
    public const string EnvironmentVariable = "SRPG_SERVER_TOKEN";

    private const string MatchIdClaim = "matchId";
    private const string StoryPlayerClaim = "storyPlayer";
    private const string ChapterClaim = "chapterId";
    private const string SceneClaim = "sceneId";

    // Longer than the 60-min match limit, so it can't run out while the last report is still being retried
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(2);

    public static string Create(MatchSession match, JwtSettings settings)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.Role, "Server"),
            new(MatchIdClaim, match.MatchId)
        };
        if (match.Mode == "story")
        {
            claims.Add(new(StoryPlayerClaim, match.Player1Id));
            claims.Add(new(ChapterClaim, (match.ChapterId ?? 0).ToString()));
            claims.Add(new(SceneClaim, (match.SceneId ?? 0).ToString()));
        }

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(settings.SecretKey));
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            issuer: settings.Issuer,
            audience: settings.Audience,
            claims: claims,
            expires: DateTime.UtcNow.Add(Lifetime),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
    }

    /// <summary>JwtBearer OnTokenValidated: match tokens only reach their own match, accounts need their latest login.</summary>
    public static async Task ValidateAsync(TokenValidatedContext context)
    {
        var principal = context.Principal;
        var matchId = principal?.FindFirst(MatchIdClaim)?.Value;
        if (matchId != null)
        {
            var path = context.HttpContext.Request.Path;
            if (!path.StartsWithSegments($"/api/match/{matchId}") &&
                !path.StartsWithSegments("/api/story/progress/battle-complete"))
                context.Fail("wrong_match");
            return;
        }

        var playerId = principal?.FindFirst("PlayerId")?.Value
            ?? principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (string.IsNullOrEmpty(playerId) || !int.TryParse(principal?.FindFirst("tv")?.Value, out var tokenVersion))
        {
            context.Fail("session_invalid");
            return;
        }

        var sessions = context.HttpContext.RequestServices.GetRequiredService<IUserSessionService>();
        if (!await sessions.IsCurrentSessionAsync(playerId, tokenVersion))
            context.Fail("session_replaced");
    }

    public static bool IsMatchToken(ClaimsPrincipal user) => user.HasClaim(c => c.Type == MatchIdClaim);

    /// <summary>May this match token complete this story battle for this player?</summary>
    public static bool AllowsStoryBattle(ClaimsPrincipal user, string playerId, int? chapterId, int? sceneId) =>
        user.HasClaim(StoryPlayerClaim, playerId) &&
        user.HasClaim(ChapterClaim, (chapterId ?? 0).ToString()) &&
        user.HasClaim(SceneClaim, (sceneId ?? 0).ToString());
}
