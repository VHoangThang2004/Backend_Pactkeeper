using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using System.Text;

namespace GameInventoryApi.Controllers;

[ApiController]
[Route("api/[controller]")]
public class MatchController : ControllerBase
{
    private readonly IMatchSessionService _matchService;
    private readonly ITeamLoadoutService _loadoutService;
    private readonly IPlayerProfileService _profileService;
    private readonly IMatchHistoryService _historyService;
    private readonly IMatchQueueService _queueService;
    private readonly MatchmakingService _matchmakingService;
    private readonly IActionService _actionService;
    private readonly IUserPresenceTracker _presenceTracker;
    private readonly IRankingService _rankingService;
    private readonly ServerConfig _serverConfig;

    public MatchController(
        IMatchSessionService matchService,
        ITeamLoadoutService loadoutService,
        IPlayerProfileService profileService,
        IMatchHistoryService historyService,
        IMatchQueueService queueService,
        MatchmakingService matchmakingService,
        IActionService actionService,
        IUserPresenceTracker presenceTracker,
        IRankingService rankingService,
        IOptions<ServerConfig> serverConfig)
    {
        _matchService = matchService;
        _loadoutService = loadoutService;
        _profileService = profileService;
        _historyService = historyService;
        _queueService = queueService;
        _matchmakingService = matchmakingService;
        _actionService = actionService;
        _presenceTracker = presenceTracker;
        _rankingService = rankingService;
        _serverConfig = serverConfig.Value;
    }

    [HttpGet("current")]
    [Authorize(Roles = "Player")]
    public async Task<ActionResult<MatchSessionJoinInfoDto>> GetCurrentMatch()
    {
        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var match = await _matchService.GetActiveMatchByPlayerIdAsync(playerId);
        if (match == null) return NotFound(new { message = "no_ongoing_match" });

        var p1 = await _profileService.GetByFilterAsync(p => p.PlayerId == match.Player1Id);
        var p2 = await _profileService.GetByFilterAsync(p => p.PlayerId == match.Player2Id);

        return Ok(new MatchSessionJoinInfoDto(
            match.MatchId,
            match.ServerIp,
            match.ServerPort,
            match.Mode,
            p1?.Username ?? match.Player1Id,
            p2?.Username ?? match.Player2Id
        ));
    }

    [HttpGet("{matchId}/loadouts")]
    [Authorize(Roles = "Server")]
    public async Task<ActionResult<MatchLoadoutDataDto>> GetMatchLoadouts(string matchId)
    {
        var match = await _matchService.GetByMatchIdAsync(matchId);
        if (match == null) return await MatchMissing("loadouts", matchId);

        var loadout1 = await _loadoutService.GetByPlayerIdAsync(match.Player1Id);
        var loadout2 = await _loadoutService.GetByPlayerIdAsync(match.Player2Id);

        var data1 = await _profileService.GetLoadoutDataAsync(match.Player1Id, loadout1?.UIds ?? []);
        var data2 = await _profileService.GetLoadoutDataAsync(match.Player2Id, loadout2?.UIds ?? []);

        return Ok(new MatchLoadoutDataDto(
            data1 ?? new PlayerLoadoutDataDto(match.Player1Id, []),
            data2 ?? new PlayerLoadoutDataDto(match.Player2Id, [])
        ));
    }

    // Game server asks: is this connection token a real, unexpired login of a player in this match?
    // Validated with the exact parameters the API's own JWT auth uses.
    // Game server says "alive" about once a minute; the reaper ends matches whose heartbeat stopped.
    // 404 = no record (already ended) — the server just keeps waiting for the backend to stop it.
    [HttpPost("{matchId}/heartbeat")]
    [Authorize(Roles = "Server")]
    public async Task<ActionResult> Heartbeat(string matchId, [FromBody] HeartbeatDto dto)
        => await _matchService.RecordHeartbeatAsync(matchId, dto.Phase ?? string.Empty) ? Ok() : NotFound();

    [HttpPost("{matchId}/verify-player")]
    [Authorize(Roles = "Server")]
    public async Task<ActionResult<VerifyPlayerResponseDto>> VerifyPlayer(
        string matchId,
        [FromBody] VerifyPlayerRequestDto dto,
        [FromServices] IOptionsMonitor<JwtBearerOptions> jwtOptions)
    {
        var match = await _matchService.GetByMatchIdAsync(matchId);
        if (match == null) return await MatchMissing("verify-player", matchId);

        var parameters = jwtOptions.Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(dto.Token, parameters);
        if (!result.IsValid) return Unauthorized(new { message = "invalid_token" });

        var playerId = result.ClaimsIdentity.FindFirst("PlayerId")?.Value;
        if (playerId == null || (playerId != match.Player1Id && playerId != match.Player2Id))
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "not_in_match" });

        return Ok(new VerifyPlayerResponseDto(playerId));
    }

    [HttpGet("{matchId}/info")]
    public async Task<ActionResult<MatchInfoDto>> GetMatchInfo(string matchId)
    {
        var match = await _matchService.GetByMatchIdAsync(matchId);
        if (match == null) return await MatchMissing("info", matchId);

        return Ok(new MatchInfoDto(match.MatchId, match.Mode, match.MapId));
    }

    [HttpGet("history/{matchId}")]
    [Authorize(Roles = "Player")]
    public async Task<ActionResult<MatchHistoryDto>> GetMatchHistoryById(string matchId)
    {
        var history = await _historyService.GetByMatchIdAsync(matchId);
        if (history == null) return NotFound();

        return Ok(new MatchHistoryDto(
            history.MatchId,
            history.Player1Id,
            history.Player2Id,
            history.Status,
            history.Result != null
                ? new MatchResultDataDto(
                    history.Result.WinnerId,
                    history.Result.DurationSeconds,
                    history.Result.TotalInstants,
                    [..history.Result.AfterMatchTeamData
                        .Select(p => new AfterMatchPlayerDataDto(p.PlayerId, p.UnitsAlive, p.TotalUnits, p.UnitsDefeated, p.Loadout,
                            p.DamageDealt, p.DamageTaken, p.HealingDone, p.Timeouts, p.Units))],
                    history.Result.IsForfeit,
                    history.Result.ForfeitPlayerId,
                    history.Result.Player1RatingDelta,
                    history.Result.Player2RatingDelta,
                    history.Result.HasRatingDelta)
                : null,
            history.CompletedAt,
            history.Mode
        ));
    }

    [HttpGet("history")]
    [Authorize(Roles = "Player,Admin,Moderator,Technical Support,Support")]
    public async Task<ActionResult<List<MatchSessionDto>>> GetMatchHistory()
    {
        if (User.IsInRole("Admin") || User.IsInRole("Moderator") || User.IsInRole("Technical Support") || User.IsInRole("Support"))
        {
            var activeMatches = await _matchService.GetAllAsync();
            var historyMatches = await _historyService.GetAllAsync();

            var list = new List<MatchSessionDto>();
            if (activeMatches != null)
            {
                list.AddRange(activeMatches
                    .Where(m => !string.Equals(m.Mode, "story", StringComparison.OrdinalIgnoreCase))
                    .Select(m => new MatchSessionDto(
                        m.MatchId, m.Player1Id, m.Player2Id, m.ServerIp, m.ServerPort, m.Status, m.Mode
                    )));
            }
            if (historyMatches != null)
            {
                list.AddRange(historyMatches
                    .Where(m => !string.Equals(m.Mode, "story", StringComparison.OrdinalIgnoreCase))
                    .Select(m => new MatchSessionDto(
                        m.MatchId, m.Player1Id, m.Player2Id, m.ServerIp, m.ServerPort, m.Status, m.Mode
                    )));
            }
            return Ok(list);
        }

        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var matches = await _historyService.GetByPlayerIdAsync(playerId);
        return Ok(matches
            .Where(m => !string.Equals(m.Mode, "story", StringComparison.OrdinalIgnoreCase))
            .Select(m => new MatchSessionDto(
                m.MatchId, m.Player1Id, m.Player2Id, m.ServerIp, m.ServerPort, m.Status, m.Mode
            )).ToList());
    }

    [HttpGet("history/player/{playerId}")]
    [Authorize(Roles = "Player,Admin,Moderator,Technical Support,Support")]
    public async Task<ActionResult<List<PlayerMatchHistoryItemDto>>> GetPlayerMatchHistory(
        string playerId,
        [FromQuery] int limit = 50)
    {
        if (string.IsNullOrWhiteSpace(playerId))
            return BadRequest(new { message = "playerId is required." });

        int clampLimit = Math.Clamp(limit, 1, 200);
        var matches = await _historyService.GetByPlayerIdAsync(playerId);
        var completed = (matches ?? [])
            .Where(m => m.Status == "completed"
                        && m.Result != null
                        && string.Equals(m.Mode, "ranked", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.CompletedAt)
            .Take(clampLimit)
            .ToList();

        var opponentNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var oppId in completed.Select(m => m.Player1Id == playerId ? m.Player2Id : m.Player1Id).Distinct())
        {
            if (string.IsNullOrEmpty(oppId))
                continue;
            var profile = await _profileService.GetByFilterAsync(p => p.PlayerId == oppId);
            opponentNames[oppId] = !string.IsNullOrWhiteSpace(profile?.Username) ? profile.Username : oppId;
        }

        var items = new List<PlayerMatchHistoryItemDto>(completed.Count);
        foreach (var m in completed)
        {
            bool isP1 = m.Player1Id == playerId;
            string oppId = isP1 ? m.Player2Id : m.Player1Id;
            string oppName = opponentNames.TryGetValue(oppId, out var name) ? name : oppId;

            string winnerId = m.Result!.WinnerId ?? string.Empty;
            bool isDraw = string.IsNullOrEmpty(winnerId);
            bool isForfeit = m.Result.IsForfeit;
            string forfeitId = m.Result.ForfeitPlayerId ?? string.Empty;
            bool playerForfeited = isForfeit && !string.IsNullOrEmpty(forfeitId) && forfeitId == playerId;
            bool isWinner = !isDraw && (isForfeit && !string.IsNullOrEmpty(forfeitId)
                ? !playerForfeited
                : winnerId == playerId);

            int scoreDelta = 0;
            bool hasScoreDelta = false;
            if (m.Result.HasRatingDelta)
            {
                scoreDelta = isP1 ? m.Result.Player1RatingDelta : m.Result.Player2RatingDelta;
                hasScoreDelta = true;
            }
            else if (string.Equals(m.Mode, "ranked", StringComparison.OrdinalIgnoreCase))
            {
                scoreDelta = isDraw ? 0 : (isWinner ? 16 : -13);
                hasScoreDelta = true;
            }

            items.Add(new PlayerMatchHistoryItemDto(
                MatchId: m.MatchId,
                Mode: m.Mode,
                OpponentId: oppId,
                OpponentName: oppName,
                IsWinner: isWinner,
                IsDraw: isDraw,
                IsForfeit: isForfeit,
                ScoreDelta: scoreDelta,
                HasScoreDelta: hasScoreDelta,
                CompletedAt: m.CompletedAt
            ));
        }

        return Ok(items);
    }

    [HttpGet("log-files")]
    [Authorize(Roles = "Admin,Server,Technical Support,Support,Moderator")]
    public async Task<ActionResult<List<MatchLogFileInfo>>> GetAvailableLogFiles([FromQuery] int? limit = null)
    {
        var localPath = _serverConfig.LocalPath;
        if (string.IsNullOrWhiteSpace(localPath) || !Directory.Exists(localPath))
        {
            return Ok(new List<MatchLogFileInfo>());
        }

        try
        {
            var dir = new DirectoryInfo(localPath);
            var query = dir.GetFiles("*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc);

            // Default to unlimited when limit is omitted or <= 0; otherwise take the requested count.
            var rawFiles = (limit.HasValue && limit.Value > 0 ? query.Take(limit.Value) : query).ToList();

            var activeTask = _matchService.GetAllAsync();
            var historyTask = _historyService.GetAllAsync();
            await Task.WhenAll(activeTask, historyTask);

            var matchMeta = new Dictionary<string, (string Mode, string Status, string Player1Id, string Player2Id, string ServerIp, int ServerPort)>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in historyTask.Result ?? [])
            {
                if (!string.IsNullOrWhiteSpace(h.MatchId))
                {
                    matchMeta[h.MatchId.Trim()] = (h.Mode, h.Status, h.Player1Id, h.Player2Id, h.ServerIp, h.ServerPort);
                }
            }
            foreach (var s in activeTask.Result ?? [])
            {
                if (!string.IsNullOrWhiteSpace(s.MatchId))
                {
                    matchMeta[s.MatchId.Trim()] = (s.Mode, s.Status, s.Player1Id, s.Player2Id, s.ServerIp, s.ServerPort);
                }
            }

            static bool IsVirtualPlayerId(string? id)
            {
                if (string.IsNullOrWhiteSpace(id)) return true;
                var lower = id.Trim().ToLowerInvariant();
                return lower == "ai" || lower == "bot" || lower.StartsWith("ai_") || lower.StartsWith("bot_") || lower.StartsWith("story_");
            }

            var neededPlayerIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in rawFiles)
            {
                var mid = Path.GetFileNameWithoutExtension(f.Name);
                if (matchMeta.TryGetValue(mid, out var meta))
                {
                    if (!IsVirtualPlayerId(meta.Player1Id)) neededPlayerIds.Add(meta.Player1Id);
                    if (!IsVirtualPlayerId(meta.Player2Id)) neededPlayerIds.Add(meta.Player2Id);
                }
            }

            var playerNames = new Dictionary<string, string>(StringComparer.Ordinal);
            if (neededPlayerIds.Count > 0)
            {
                var profileLookups = neededPlayerIds.Select(async pid =>
                {
                    var profile = await _profileService.GetByFilterAsync(p => p.PlayerId == pid);
                    return (pid, username: profile?.Username);
                });
                var resolved = await Task.WhenAll(profileLookups);
                foreach (var (pid, username) in resolved)
                {
                    if (!string.IsNullOrWhiteSpace(username))
                    {
                        playerNames[pid] = username.Trim();
                    }
                }
            }

            string? ResolveName(string? pid)
            {
                if (string.IsNullOrWhiteSpace(pid)) return null;
                if (IsVirtualPlayerId(pid)) return "AI Opponent";
                return playerNames.TryGetValue(pid, out var name) ? name : null;
            }

            var files = rawFiles.Select(f =>
            {
                var mid = Path.GetFileNameWithoutExtension(f.Name);
                if (matchMeta.TryGetValue(mid, out var meta))
                {
                    return new MatchLogFileInfo(
                        MatchId: mid,
                        FileName: f.Name,
                        FileSizeBytes: f.Length,
                        LastModifiedUtc: f.LastWriteTimeUtc,
                        CreatedAtUtc: f.CreationTimeUtc,
                        Mode: meta.Mode,
                        Status: meta.Status,
                        Player1Id: meta.Player1Id,
                        Player2Id: meta.Player2Id,
                        Player1Name: ResolveName(meta.Player1Id),
                        Player2Name: ResolveName(meta.Player2Id),
                        ServerIp: meta.ServerIp,
                        ServerPort: meta.ServerPort
                    );
                }

                return new MatchLogFileInfo(
                    MatchId: mid,
                    FileName: f.Name,
                    FileSizeBytes: f.Length,
                    LastModifiedUtc: f.LastWriteTimeUtc,
                    CreatedAtUtc: f.CreationTimeUtc
                );
            }).ToList();

            return Ok(files);
        }
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = $"Error listing log files: {ex.Message}" });
        }
    }

    [HttpGet("{matchId}/logs")]
    [Authorize(Roles = "Admin,Server,Technical Support,Support,Moderator")]
    public async Task<ActionResult<MatchLogResponseDto>> GetMatchLogs(string matchId)
    {
        if (string.IsNullOrWhiteSpace(matchId))
        {
            return BadRequest(new { message = "matchId is required." });
        }

        var cleanMatchId = matchId.Trim();
        // Prevent Path Traversal
        if (cleanMatchId.Contains("..") || cleanMatchId.Contains('/') || cleanMatchId.Contains('\\') ||
            cleanMatchId.Any(c => Path.GetInvalidFileNameChars().Contains(c)))
        {
            return BadRequest(new { message = "Invalid matchId character format." });
        }

        var localPath = _serverConfig.LocalPath;
        if (string.IsNullOrWhiteSpace(localPath))
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "ServerConfig.LocalPath is not configured on server." });
        }

        var fileName = $"{cleanMatchId}.log";
        var fullPath = Path.GetFullPath(Path.Combine(localPath, fileName));
        var canonicalBasePath = Path.GetFullPath(localPath);

        if (!fullPath.StartsWith(canonicalBasePath, StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest(new { message = "Path traversal detected." });
        }

        if (!System.IO.File.Exists(fullPath))
        {
            var session = await _matchService.GetByMatchIdAsync(cleanMatchId);
            var history = session == null ? await _historyService.GetByMatchIdAsync(cleanMatchId) : null;
            var currentStatus = session?.Status ?? history?.Status ?? "not_found";

            return NotFound(new {
                message = $"No server log file found for match '{cleanMatchId}'.",
                matchId = cleanMatchId,
                status = currentStatus,
                logPath = fileName
            });
        }

        try
        {
            string content;
            using (var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sr = new StreamReader(fs, Encoding.UTF8))
            {
                content = await sr.ReadToEndAsync();
            }

            var totalLines = content.Split('\n').Length;
            var session = await _matchService.GetByMatchIdAsync(cleanMatchId);
            var history = session == null ? await _historyService.GetByMatchIdAsync(cleanMatchId) : null;
            var status = session?.Status ?? history?.Status ?? "active";

            return Ok(new MatchLogResponseDto(
                MatchId: cleanMatchId,
                Logs: content,
                LogPath: fileName,
                TotalLines: totalLines,
                Status: status,
                RetrievedAt: DateTime.UtcNow
            ));
        }
        catch (Exception ex)
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = $"Error reading log file: {ex.Message}" });
        }
    }

    [HttpPatch("{matchId}/status")]
    [Authorize(Roles = "Server")]
    public async Task<ActionResult> UpdateMatchStatus(string matchId, [FromBody] MatchStatusUpdateDto dto)
    {
        Console.WriteLine($"[Match] Report received: match={matchId} status={dto.Status} " +
                          $"winner={dto.Result?.WinnerId ?? "-"} forfeit={dto.Result?.IsForfeit ?? false}");

        var match = await _matchService.GetByMatchIdAsync(matchId);
        if (match == null) return await MatchMissing($"report '{dto.Status}'", matchId);

        if (dto.Status != "cancelled" && dto.Status != "completed")
        {
            await _matchService.UpdateStatusAsync(matchId, dto.Status, dto.Result);
            return Ok();
        }

        // The game server retries this report when the backend was slow/unreachable, so the same result can
        // arrive more than once — only the request that claims the match applies gems, rating and quests.
        if (await _matchService.TryClaimForFinishAsync(matchId) == null)
        {
            Console.WriteLine($"[Match] Report for {matchId} ignored — already being finished (status={match.Status}).");
            return Ok(new { message = "already_reported" });
        }

        try
        {
            match.Status = dto.Status;
            match.Result = dto.Result;

            string? player1Id = null, player2Id = null;
            Dictionary<string, object>? facts1 = null, facts2 = null;

            if (dto.Status == "completed" && dto.Result?.AfterMatchTeamData.Count == 2)
            {
                var p1Data = dto.Result.AfterMatchTeamData.FirstOrDefault(p => p.PlayerId == match.Player1Id);
                var p2Data = dto.Result.AfterMatchTeamData.FirstOrDefault(p => p.PlayerId == match.Player2Id);

                if (p1Data != null && p2Data != null)
                {
                    int p1UnitsDefeated = p2Data.TotalUnits - p2Data.UnitsAlive;
                    int p2UnitsDefeated = p1Data.TotalUnits - p1Data.UnitsAlive;

                    // Award gems in pvp and ranked modes
                    if (match.Mode == "pvp" || match.Mode == "ranked")
                    {
                        int p1Gems = (p1UnitsDefeated + p1Data.UnitsAlive) * 10;
                        int p2Gems = (p2UnitsDefeated + p2Data.UnitsAlive) * 10;
                        await _profileService.AddGemsAsync(match.Player1Id, p1Gems);
                        await _profileService.AddGemsAsync(match.Player2Id, p2Gems);
                    }

                    // Update ratings and rank tiers for ranked matches
                    if (match.Mode == "ranked" && !string.IsNullOrEmpty(dto.Result?.WinnerId))
                    {
                        var p1Profile = await _profileService.GetByFilterAsync(p => p.PlayerId == match.Player1Id);
                        var p2Profile = await _profileService.GetByFilterAsync(p => p.PlayerId == match.Player2Id);

                        if (p1Profile != null && p2Profile != null)
                        {
                            bool p1Won = dto.Result.WinnerId == match.Player1Id;
                            var winnerProfile = p1Won ? p1Profile : p2Profile;
                            var loserProfile = p1Won ? p2Profile : p1Profile;

                            int oldWinnerRating = winnerProfile.Rating;
                            int oldLoserRating = loserProfile.Rating;
                            var (winnerGain, loserLoss) = _rankingService.CalculateRatingDelta(oldWinnerRating, oldLoserRating);

                            winnerProfile.Rating += winnerGain;
                            winnerProfile.RankTier = _rankingService.CalculateRankTier(winnerProfile.Rating);
                            winnerProfile.RankWins++;
                            await _profileService.UpdateAsync(winnerProfile.Id, winnerProfile);

                            loserProfile.Rating = Math.Max(0, loserProfile.Rating - loserLoss);
                            loserProfile.RankTier = _rankingService.CalculateRankTier(loserProfile.Rating);
                            loserProfile.RankLosses++;
                            await _profileService.UpdateAsync(loserProfile.Id, loserProfile);

                            int actualWinnerDelta = winnerProfile.Rating - oldWinnerRating;
                            int actualLoserDelta = loserProfile.Rating - oldLoserRating;
                            if (dto.Result != null)
                            {
                                dto.Result.Player1RatingDelta = p1Won ? actualWinnerDelta : actualLoserDelta;
                                dto.Result.Player2RatingDelta = p1Won ? actualLoserDelta : actualWinnerDelta;
                                dto.Result.HasRatingDelta = true;
                            }

                            Console.WriteLine($"[Match] Ranked match {matchId} rating update: {winnerProfile.PlayerId} (+{winnerGain} -> {winnerProfile.Rating}), {loserProfile.PlayerId} (-{loserLoss} -> {loserProfile.Rating})");
                        }
                    }

                    player1Id = match.Player1Id;
                    player2Id = match.Player2Id;
                    facts1 = new Dictionary<string, object>
                    {
                        ["won"] = dto.Result?.WinnerId == match.Player1Id,
                        ["unitsAlive"] = p1Data.UnitsAlive,
                        ["totalUnits"] = p1Data.TotalUnits,
                        ["unitsDefeated"] = p1UnitsDefeated,
                        ["durationSeconds"] = dto.Result?.DurationSeconds ?? 0,
                        ["instants"] = dto.Result?.TotalInstants ?? 0,
                    };
                    facts2 = new Dictionary<string, object>
                    {
                        ["won"] = dto.Result?.WinnerId == match.Player2Id,
                        ["unitsAlive"] = p2Data.UnitsAlive,
                        ["totalUnits"] = p2Data.TotalUnits,
                        ["unitsDefeated"] = p2UnitsDefeated,
                        ["durationSeconds"] = dto.Result?.DurationSeconds ?? 0,
                        ["instants"] = dto.Result?.TotalInstants ?? 0,
                    };
                }
            }

            if (!string.Equals(match.Mode, "story", StringComparison.OrdinalIgnoreCase))
            {
                var history = await _historyService.ArchiveAsync(match);

                // Log quest/reward actions in pvp and ranked modes
                if ((match.Mode == "pvp" || match.Mode == "ranked") && player1Id != null && facts1 != null && facts2 != null)
                {
                    await _actionService.LogActionAsync(player1Id, "MatchResult", history.Id, facts1);
                    await _actionService.LogActionAsync(player2Id!, "MatchResult", history.Id, facts2);
                }
                Console.WriteLine($"[Match] Result recorded: match={matchId} mode={match.Mode} status={dto.Status} " +
                                  $"winner={dto.Result?.WinnerId ?? "-"} history={history.Id}");
            }
            else
            {
                Console.WriteLine($"[Match] Story match finished (skipped MatchHistory archive): match={matchId} status={dto.Status} " +
                                  $"winner={dto.Result?.WinnerId ?? "-"}");
            }
            await _matchService.TerminateMatchAsync(match, $"server reported {dto.Status}");
        }
        catch (Exception ex)
        {
            // The claim is taken, so a retry from the server will get "already_reported" — log everything needed
            // to recover this result by hand. Record stays "finishing" until the age limit ends it.
            Console.WriteLine($"[Match] ERROR finishing match {matchId} (status={dto.Status}) — result may be " +
                              $"partially applied. Payload: {System.Text.Json.JsonSerializer.Serialize(dto)}\n{ex}");
            throw;
        }

        return Ok();
    }

    // Logs why a game server's request hit a missing record — that is how a lost result first shows up
    private async Task<ActionResult> MatchMissing(string endpoint, string matchId)
    {
        var history = await _historyService.GetByMatchIdAsync(matchId);
        Console.WriteLine($"[Match] WARNING {endpoint}: no live record for match {matchId} — " +
                          (history != null
                              ? $"already archived (status={history.Status})."
                              : "not in history either: the record was deleted without archiving " +
                                "(admin end-all, age limit, or ANOTHER backend sharing the database)."));
        return NotFound();
    }
}
