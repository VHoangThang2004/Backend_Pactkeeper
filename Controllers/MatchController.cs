using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using System.Text;
using System.Text.RegularExpressions;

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
    private readonly ITechnicalDiagnosticsService _diagnosticsService;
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
        ITechnicalDiagnosticsService diagnosticsService,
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
        _diagnosticsService = diagnosticsService;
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
        [FromServices] IOptionsMonitor<JwtBearerOptions> jwtOptions,
        [FromServices] IUserSessionService userSessions)
    {
        var match = await _matchService.GetByMatchIdAsync(matchId);
        if (match == null) return await MatchMissing("verify-player", matchId);

        var parameters = jwtOptions.Get(JwtBearerDefaults.AuthenticationScheme).TokenValidationParameters;
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(dto.Token, parameters);
        if (!result.IsValid) return Unauthorized(new { message = "invalid_token" });

        var playerId = result.ClaimsIdentity.FindFirst("PlayerId")?.Value;
        var tokenVersionClaim = result.ClaimsIdentity.FindFirst("tv")?.Value;
        if (playerId == null || !int.TryParse(tokenVersionClaim, out var tokenVersion)
            || !await userSessions.IsCurrentSessionAsync(playerId, tokenVersion))
            return Unauthorized(new { message = "session_replaced" });

        if (playerId != match.Player1Id && playerId != match.Player2Id)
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
                    history.Result.HasRatingDelta,
                    history.Result.Player1ExpGained,
                    history.Result.Player2ExpGained,
                    history.Result.HasExpReward,
                    history.Result.Player1GemsGained,
                    history.Result.Player2GemsGained)
                : null,
            history.CompletedAt,
            history.Mode,
            await NameOf(history.Player1Id),
            await NameOf(history.Player2Id)
        ));
    }

    /// <summary>Empty when there is no such player (story enemies, deleted accounts).</summary>
    private async Task<string> NameOf(string playerId) =>
        string.IsNullOrEmpty(playerId) ? string.Empty
            : (await _profileService.GetByFilterAsync(p => p.PlayerId == playerId))?.Username ?? string.Empty;

    [HttpGet("history")]
    [Authorize(Roles = "Player,Admin,Moderator,Technical Support,Support")]
    public async Task<ActionResult<List<MatchSessionDto>>> GetMatchHistory([FromQuery] bool includeStory = false)
    {
        if (User.IsInRole("Admin") || User.IsInRole("Moderator") || User.IsInRole("Technical Support") || User.IsInRole("Support"))
        {
            var activeMatches = await _matchService.GetAllAsync();
            var historyMatches = await _historyService.GetAllAsync();

            var availableLogIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var localPath = _serverConfig.LocalPath;
            if (!string.IsNullOrWhiteSpace(localPath) && Directory.Exists(localPath))
            {
                try
                {
                    foreach (var filePath in Directory.EnumerateFiles(localPath, "*.log"))
                    {
                        var mid = Path.GetFileNameWithoutExtension(filePath);
                        if (!string.IsNullOrWhiteSpace(mid))
                            availableLogIds.Add(mid.Trim());
                    }
                }
                catch
                {
                    // Non-fatal: fall back to empty log file set if directory cannot be enumerated
                }
            }

            var list = new List<MatchSessionDto>();
            if (activeMatches != null)
            {
                list.AddRange(activeMatches
                    .Where(m => includeStory || !string.Equals(m.Mode, "story", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(m => m.CreatedAt)
                    .Select(m => new MatchSessionDto(
                        m.MatchId,
                        m.Player1Id,
                        m.Player2Id,
                        m.ServerIp,
                        m.ServerPort,
                        m.Status,
                        m.Mode,
                        CreatedAt: m.CreatedAt,
                        CompletedAt: null,
                        WinnerPlayerId: null,
                        HasLogFile: !string.IsNullOrWhiteSpace(m.MatchId) && availableLogIds.Contains(m.MatchId.Trim())
                    )));
            }
            if (historyMatches != null)
            {
                list.AddRange(historyMatches
                    .Where(m => includeStory || !string.Equals(m.Mode, "story", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(m => m.CompletedAt != default ? m.CompletedAt : m.CreatedAt)
                    .Select(m => new MatchSessionDto(
                        m.MatchId,
                        m.Player1Id,
                        m.Player2Id,
                        m.ServerIp,
                        m.ServerPort,
                        m.Status,
                        m.Mode,
                        CreatedAt: m.CreatedAt != default ? m.CreatedAt : m.CompletedAt,
                        CompletedAt: m.CompletedAt != default ? m.CompletedAt : m.CreatedAt,
                        WinnerPlayerId: m.Result?.WinnerId,
                        HasLogFile: !string.IsNullOrWhiteSpace(m.MatchId) && availableLogIds.Contains(m.MatchId.Trim())
                    )));
            }
            return Ok(list);
        }

        var playerId = User.FindFirst("PlayerId")?.Value;
        if (playerId == null) return Unauthorized();

        var matches = await _historyService.GetByPlayerIdAsync(playerId);
        return Ok(matches
            .Where(m => !string.Equals(m.Mode, "story", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(m => m.CompletedAt != default ? m.CompletedAt : m.CreatedAt)
            .Select(m => new MatchSessionDto(
                m.MatchId,
                m.Player1Id,
                m.Player2Id,
                m.ServerIp,
                m.ServerPort,
                m.Status,
                m.Mode,
                CreatedAt: m.CreatedAt != default ? m.CreatedAt : m.CompletedAt,
                CompletedAt: m.CompletedAt != default ? m.CompletedAt : m.CreatedAt,
                WinnerPlayerId: m.Result?.WinnerId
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
    [RequirePermission(true, "matches.logs")]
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

            var inferredByFile = new Dictionary<string, (string? Mode, int? Port, string? Player1Id, string? Player2Id, string? SceneLabel)>(StringComparer.OrdinalIgnoreCase);

            var neededPlayerIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in rawFiles)
            {
                var mid = Path.GetFileNameWithoutExtension(f.Name);
                if (matchMeta.TryGetValue(mid, out var meta))
                {
                    if (!IsVirtualPlayerId(meta.Player1Id)) neededPlayerIds.Add(meta.Player1Id);
                    if (!IsVirtualPlayerId(meta.Player2Id)) neededPlayerIds.Add(meta.Player2Id);
                }
                else
                {
                    var inferred = TryInferMetadataFromLogFile(f.FullName);
                    if (inferred.Mode != null || inferred.Port != null || inferred.Player1Id != null)
                    {
                        inferredByFile[mid] = inferred;
                        if (!IsVirtualPlayerId(inferred.Player1Id)) neededPlayerIds.Add(inferred.Player1Id!);
                        if (!IsVirtualPlayerId(inferred.Player2Id)) neededPlayerIds.Add(inferred.Player2Id!);
                    }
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

                if (inferredByFile.TryGetValue(mid, out var inferred))
                {
                    var isStory = string.Equals(inferred.Mode, "story", StringComparison.OrdinalIgnoreCase);
                    var p1Name = ResolveName(inferred.Player1Id) ?? (isStory ? "Story Player (Legacy Log)" : null);
                    var p2Name = ResolveName(inferred.Player2Id)
                        ?? (isStory
                            ? (string.IsNullOrEmpty(inferred.SceneLabel) ? "AI Opponent" : $"AI Opponent ({inferred.SceneLabel})")
                            : null);

                    return new MatchLogFileInfo(
                        MatchId: mid,
                        FileName: f.Name,
                        FileSizeBytes: f.Length,
                        LastModifiedUtc: f.LastWriteTimeUtc,
                        CreatedAtUtc: f.CreationTimeUtc,
                        Mode: inferred.Mode,
                        Status: "archived",
                        Player1Id: inferred.Player1Id,
                        Player2Id: inferred.Player2Id,
                        Player1Name: p1Name,
                        Player2Name: p2Name,
                        ServerIp: null,
                        ServerPort: inferred.Port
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

    private static readonly Regex LogModeRegex = new(
        @"(?:-mode\s+|mode\s*[=:]\s*)(story|ranked|friendly|pvp)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LogPortRegex = new(
        @"(?:-port\s+|port\s*[=:]\s*)(\d{4,5})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LogChapterSceneArgsRegex = new(
        @"-chapterId\s+(\d+)\s+-sceneId\s+(\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LogChapterSceneNameRegex = new(
        @"\bC(\d+)_?S(\d+)(?:_Server|\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LogPlayerIdRegex = new(
        @"player(?:Id|_id)\s*[=:]\s*([a-fA-F0-9]{24})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static (string? Mode, int? Port, string? Player1Id, string? Player2Id, string? SceneLabel) TryInferMetadataFromLogFile(string fullPath)
    {
        try
        {
            const int maxBytes = 65536;
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var len = (int)Math.Min(fs.Length, maxBytes);
            if (len <= 0) return (null, null, null, null, null);

            var buffer = new byte[len];
            int totalRead = 0;
            while (totalRead < len)
            {
                int read = fs.Read(buffer, totalRead, len - totalRead);
                if (read == 0) break;
                totalRead += read;
            }

            var snippet = Encoding.UTF8.GetString(buffer, 0, totalRead);

            string? mode = null;
            var modeMatch = LogModeRegex.Match(snippet);
            if (modeMatch.Success)
            {
                mode = modeMatch.Groups[1].Value.ToLowerInvariant();
            }
            else if (snippet.Contains("StoryEncounterRegistry", StringComparison.OrdinalIgnoreCase)
                     || snippet.Contains("MD_PVE_", StringComparison.OrdinalIgnoreCase)
                     || snippet.Contains("PlotSequencer", StringComparison.OrdinalIgnoreCase))
            {
                mode = "story";
            }

            int? port = null;
            var portMatch = LogPortRegex.Match(snippet);
            if (portMatch.Success && int.TryParse(portMatch.Groups[1].Value, out int parsedPort))
            {
                port = parsedPort;
            }

            string? sceneLabel = null;
            var csArgs = LogChapterSceneArgsRegex.Match(snippet);
            if (csArgs.Success && int.TryParse(csArgs.Groups[1].Value, out int ch) && int.TryParse(csArgs.Groups[2].Value, out int sc) && ch >= 0 && sc >= 0)
            {
                sceneLabel = $"C{ch}·S{sc}";
            }
            else
            {
                var csName = LogChapterSceneNameRegex.Match(snippet);
                if (csName.Success)
                {
                    sceneLabel = $"C{csName.Groups[1].Value}·S{csName.Groups[2].Value}";
                }
            }

            var playerIds = LogPlayerIdRegex.Matches(snippet)
                .Select(m => m.Groups[1].Value)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(2)
                .ToList();

            string? p1 = playerIds.Count > 0 ? playerIds[0] : null;
            string? p2 = playerIds.Count > 1 ? playerIds[1] : null;

            return (mode, port, p1, p2, sceneLabel);
        }
        catch
        {
            return (null, null, null, null, null);
        }
    }

    [HttpGet("{matchId}/logs")]
    [RequirePermission(true, "matches.logs")]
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
            var matchExists = session != null || history != null;
            var currentStatus = session?.Status ?? history?.Status ?? "not_found";
            var serverIp = session?.ServerIp ?? history?.ServerIp;
            var serverPort = session?.ServerPort ?? history?.ServerPort;
            var mode = session?.Mode ?? history?.Mode;
            DateTime? completedAt = history != null
                ? (history.CompletedAt != default ? history.CompletedAt : history.CreatedAt)
                : null;

            return NotFound(new {
                message = matchExists
                    ? $"Match '{cleanMatchId}' exists in match history, but its server log file '{fileName}' is no longer available on this server."
                    : $"No match or server log file found for Match ID '{cleanMatchId}'.",
                reason = matchExists ? "log_file_unavailable" : "match_not_found",
                matchExists,
                matchId = cleanMatchId,
                mode,
                status = currentStatus,
                serverIp,
                serverPort,
                completedAt,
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

    [HttpPost("{matchId}/force-stop")]
    [RequirePermission(true, "server.killswitch")]
    public async Task<IActionResult> ForceStopMatch(string matchId, [FromBody] ForceStopMatchRequestDto? dto = null)
    {
        if (string.IsNullOrWhiteSpace(matchId))
            return BadRequest(new { message = "matchId is required." });

        var cleanMatchId = matchId.Trim();
        var match = await _matchService.GetByMatchIdAsync(cleanMatchId);
        if (match == null)
        {
            return NotFound(new { message = $"Active match '{cleanMatchId}' was not found or has already ended." });
        }

        var actor = User.FindFirst(JwtRegisteredClaimNames.UniqueName)?.Value
            ?? User.Identity?.Name
            ?? "Admin";
        var reason = string.IsNullOrWhiteSpace(dto?.Reason)
            ? $"force-stopped by {actor}"
            : $"force-stopped by {actor}: {dto.Reason.Trim()}";

        match.Status = "cancelled";
        await _historyService.ArchiveAsync(match);
        await _matchService.TerminateMatchAsync(match, reason);

        await _diagnosticsService.LogAsync(
            category: "MATCHMAKING_ERROR",
            severity: "WARN",
            source: "MatchController.ForceStop",
            message: $"Match {cleanMatchId} ({match.Mode}) force-stopped by {actor}.",
            playerId: match.Player1Id,
            matchId: cleanMatchId,
            requestPath: HttpContext.Request.Path,
            statusCode: 200,
            details: $"Port {match.ServerPort}, PID {match.ProcessId}. Reason: {reason}");

        return Ok(new
        {
            matchId = cleanMatchId,
            status = "cancelled",
            serverPort = match.ServerPort,
            message = $"Match {cleanMatchId} force-stopped and archived."
        });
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
                        dto.Result.Player1GemsGained = p1Gems;
                        dto.Result.Player2GemsGained = p2Gems;
                    }

                    // Award EXP and process level-ups for random matches (mode == "pvp")
                    if (string.Equals(match.Mode, "pvp", StringComparison.OrdinalIgnoreCase) && dto.Result != null)
                    {
                        string winnerId = dto.Result.WinnerId ?? string.Empty;
                        bool isDraw = string.IsNullOrEmpty(winnerId);
                        bool isForfeit = dto.Result.IsForfeit;
                        string forfeitId = dto.Result.ForfeitPlayerId ?? string.Empty;
                        int totalInstants = dto.Result.TotalInstants;

                        bool p1Forfeited = isForfeit && !string.IsNullOrEmpty(forfeitId) && forfeitId == match.Player1Id;
                        bool p2Forfeited = isForfeit && !string.IsNullOrEmpty(forfeitId) && forfeitId == match.Player2Id;

                        bool p1Won = !isDraw && (isForfeit && !string.IsNullOrEmpty(forfeitId)
                            ? !p1Forfeited
                            : winnerId == match.Player1Id);
                        bool p2Won = !isDraw && (isForfeit && !string.IsNullOrEmpty(forfeitId)
                            ? !p2Forfeited
                            : winnerId == match.Player2Id);

                        int p1ExpGain = PlayerLevelProgression.CalculateRandomMatchExp(
                            p1Won, isDraw, p1Forfeited, isForfeit, p1UnitsDefeated, p1Data.UnitsAlive, totalInstants);
                        int p2ExpGain = PlayerLevelProgression.CalculateRandomMatchExp(
                            p2Won, isDraw, p2Forfeited, isForfeit, p2UnitsDefeated, p2Data.UnitsAlive, totalInstants);

                        var p1ExpResult = await _profileService.AddExperienceAsync(match.Player1Id, p1ExpGain);
                        var p2ExpResult = await _profileService.AddExperienceAsync(match.Player2Id, p2ExpGain);

                        dto.Result.Player1ExpGained = p1ExpResult.ExpAdded;
                        dto.Result.Player2ExpGained = p2ExpResult.ExpAdded;
                        dto.Result.HasExpReward = true;

                        Console.WriteLine($"[Match] Random match {matchId} EXP update: " +
                                          $"{match.Player1Id} (+{p1ExpResult.ExpAdded} EXP, Lv.{p1ExpResult.OldLevel}->{p1ExpResult.NewLevel}, exp={p1ExpResult.CurrentExp}), " +
                                          $"{match.Player2Id} (+{p2ExpResult.ExpAdded} EXP, Lv.{p2ExpResult.OldLevel}->{p2ExpResult.NewLevel}, exp={p2ExpResult.CurrentExp})");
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

            // Archive all finished matches (including story) so Admin Server Diagnostics can always resolve combatants & mode.
            // Player-facing /Match/history, ranked history, and BalanceAnalyticsService explicitly filter out story matches.
            var history = await _historyService.ArchiveAsync(match);

            // Log quest/reward actions in pvp and ranked modes
            if ((match.Mode == "pvp" || match.Mode == "ranked") && player1Id != null && facts1 != null && facts2 != null)
            {
                await _actionService.LogActionAsync(player1Id, "MatchResult", history.Id, facts1);
                await _actionService.LogActionAsync(player2Id!, "MatchResult", history.Id, facts2);
            }
            Console.WriteLine($"[Match] Result recorded: match={matchId} mode={match.Mode} status={dto.Status} " +
                              $"winner={dto.Result?.WinnerId ?? "-"} history={history.Id}");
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
