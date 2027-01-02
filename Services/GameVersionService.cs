using GameInventoryApi.Data;
using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using GameInventoryApi.Utils;

namespace GameInventoryApi.Services;

public class GameVersionService : IGameVersionService
{
    private readonly IMongoRepository<GameVersionConfig> _versionRepo;
    private readonly IMongoRepository<AdminAuditLog> _auditRepo;

    public GameVersionService(
        IMongoRepository<GameVersionConfig> versionRepo,
        IMongoRepository<AdminAuditLog> auditRepo)
    {
        _versionRepo = versionRepo;
        _auditRepo = auditRepo;
    }

    public async Task<GameVersionDto> GetVersionConfigAsync()
    {
        var all = await _versionRepo.GetAllAsync();
        var config = all.FirstOrDefault();

        if (config == null)
        {
            var officialHistory = OfficialGameVersions.CreateDefaultHistory();
            var latestOfficial = officialHistory.Last();
            config = new GameVersionConfig
            {
                LatestVersion = latestOfficial.Version,
                MinSupportedVersion = OfficialGameVersions.DefaultMinSupportedVersion,
                DownloadUrl = OfficialGameVersions.CanonicalDownloadUrl,
                PatchNotes = latestOfficial.PatchNotes,
                UpdatedAt = latestOfficial.ReleasedAtUtc,
                BalanceWindowStartUtc = latestOfficial.ReleasedAtUtc,
                BalanceBaselineNote = $"Version {latestOfficial.Version} released (17/12/2026)",
                UpdatedBy = "System",
                ReleaseHistory = officialHistory
            };
            await _versionRepo.CreateAsync(config);
        }

        return ToDto(config);
    }

    public async Task<VersionCheckResultDto> CheckClientVersionAsync(string? clientVersion)
    {
        var config = await GetVersionConfigAsync();
        var checkedAtUtc = DateTime.UtcNow;

        if (!VersionComparer.TryNormalize(clientVersion, out string normalizedClient, out int[] clientParts))
        {
            return new VersionCheckResultDto
            {
                Allowed = false,
                ForceUpdate = true,
                UpdateAvailable = true,
                Status = VersionConstants.Statuses.InvalidClientVersion,
                ClientVersion = clientVersion?.Trim() ?? string.Empty,
                LatestVersion = config.LatestVersion,
                MinSupportedVersion = config.MinSupportedVersion,
                DownloadUrl = config.DownloadUrl,
                PatchNotes = config.PatchNotes,
                CheckedAtUtc = checkedAtUtc
            };
        }

        bool belowMin = VersionComparer.TryNormalize(config.MinSupportedVersion, out _, out int[] minParts)
            && VersionComparer.Compare(clientParts, minParts) < 0;

        bool belowLatest = VersionComparer.TryNormalize(config.LatestVersion, out _, out int[] latestParts)
            && VersionComparer.Compare(clientParts, latestParts) < 0;

        string status;
        bool allowed;
        bool forceUpdate;
        bool updateAvailable;

        if (belowMin)
        {
            status = VersionConstants.Statuses.UpdateRequired;
            allowed = false;
            forceUpdate = true;
            updateAvailable = true;
        }
        else if (belowLatest)
        {
            status = VersionConstants.Statuses.UpdateAvailable;
            allowed = true;
            forceUpdate = false;
            updateAvailable = true;
        }
        else
        {
            status = VersionConstants.Statuses.UpToDate;
            allowed = true;
            forceUpdate = false;
            updateAvailable = false;
        }

        return new VersionCheckResultDto
        {
            Allowed = allowed,
            ForceUpdate = forceUpdate,
            UpdateAvailable = updateAvailable,
            Status = status,
            ClientVersion = normalizedClient,
            LatestVersion = config.LatestVersion,
            MinSupportedVersion = config.MinSupportedVersion,
            DownloadUrl = config.DownloadUrl,
            PatchNotes = config.PatchNotes,
            CheckedAtUtc = checkedAtUtc
        };
    }

    public async Task<GameVersionDto> UpdateVersionConfigAsync(UpdateGameVersionDto dto, string? adminUsername)
    {
        var all = await _versionRepo.GetAllAsync();
        var config = all.FirstOrDefault();

        var now = DateTime.UtcNow;
        string actor = string.IsNullOrWhiteSpace(adminUsername) ? "Admin" : adminUsername;
        string nextVersion = dto.LatestVersion.Trim();
        // Mandatory update policy (Flow 5 Stage 6): players must always play the latest published build.
        string minSupported = nextVersion;
        string downloadUrl = string.IsNullOrWhiteSpace(dto.DownloadUrl)
            ? OfficialGameVersions.CanonicalDownloadUrl
            : dto.DownloadUrl.Trim();
        string patchNotes = dto.PatchNotes ?? string.Empty;

        if (config == null)
        {
            var history = OfficialGameVersions.CreateDefaultHistory();
            UpsertReleaseEntry(history, nextVersion, downloadUrl, patchNotes, now);
            config = new GameVersionConfig
            {
                LatestVersion = nextVersion,
                MinSupportedVersion = minSupported,
                DownloadUrl = downloadUrl,
                PatchNotes = patchNotes,
                UpdatedAt = now,
                BalanceWindowStartUtc = now,
                BalanceBaselineNote = $"Version {nextVersion} published",
                UpdatedBy = actor,
                ReleaseHistory = OfficialGameVersions.NormalizeHistoryWindows(history)
            };
            await _versionRepo.CreateAsync(config);
        }
        else
        {
            bool isSameVersion = string.Equals(
                config.LatestVersion?.Trim(),
                nextVersion,
                StringComparison.OrdinalIgnoreCase);

            var history = config.ReleaseHistory != null && config.ReleaseHistory.Count > 0
                ? new List<GameVersionReleaseEntry>(config.ReleaseHistory)
                : OfficialGameVersions.CreateDefaultHistory();

            UpsertReleaseEntry(history, nextVersion, downloadUrl, patchNotes, now, preserveReleaseTime: isSameVersion);

            config.LatestVersion = nextVersion;
            config.MinSupportedVersion = minSupported;
            config.DownloadUrl = downloadUrl;
            config.PatchNotes = patchNotes;
            if (!isSameVersion)
            {
                config.UpdatedAt = now;
                config.BalanceWindowStartUtc = now;
                config.BalanceBaselineNote = $"Version {nextVersion} published";
            }
            config.UpdatedBy = actor;
            config.ReleaseHistory = OfficialGameVersions.NormalizeHistoryWindows(history);
            await _versionRepo.UpdateAsync(config.Id, config);
        }

        await AdminSecurityHelper.TryRecordAuditAsync(_auditRepo, new AdminAuditLog
        {
            Category = "Deployment",
            Action = "UpdateGameVersion",
            TargetId = config.Id,
            TargetType = "GameVersionConfig",
            TargetLabel = $"v{config.LatestVersion}",
            ActorUsername = actor,
            ActorRole = "Admin",
            Rationale = $"Updated GameVersion to {config.LatestVersion} (Min: {config.MinSupportedVersion}, New Flow 5 Baseline: {now:O})",
            Timestamp = now
        });

        return ToDto(config);
    }

    public async Task<GameVersionDto> ResetBalanceWindowBaselineAsync(string? note, string? adminUsername)
    {
        var all = await _versionRepo.GetAllAsync();
        var config = all.FirstOrDefault();

        var now = DateTime.UtcNow;
        string actor = string.IsNullOrWhiteSpace(adminUsername) ? "Admin" : adminUsername;
        string cleanNote = string.IsNullOrWhiteSpace(note)
            ? "Manual DB hotfix balance baseline reset"
            : note.Trim();

        if (config == null)
        {
            var officialHistory = OfficialGameVersions.CreateDefaultHistory();
            var latestOfficial = officialHistory.Last();
            config = new GameVersionConfig
            {
                LatestVersion = latestOfficial.Version,
                MinSupportedVersion = OfficialGameVersions.DefaultMinSupportedVersion,
                DownloadUrl = OfficialGameVersions.CanonicalDownloadUrl,
                PatchNotes = latestOfficial.PatchNotes,
                UpdatedAt = latestOfficial.ReleasedAtUtc,
                BalanceWindowStartUtc = now,
                BalanceBaselineNote = cleanNote,
                UpdatedBy = actor,
                ReleaseHistory = officialHistory
            };
            await _versionRepo.CreateAsync(config);
        }
        else
        {
            config.BalanceWindowStartUtc = now;
            config.BalanceBaselineNote = cleanNote;
            config.UpdatedBy = actor;
            await _versionRepo.UpdateAsync(config.Id, config);
        }

        await AdminSecurityHelper.TryRecordAuditAsync(_auditRepo, new AdminAuditLog
        {
            Category = "Balance",
            Action = "ResetBalanceBaseline",
            TargetId = config.Id,
            TargetType = "GameVersionConfig",
            TargetLabel = $"v{config.LatestVersion} Baseline",
            ActorUsername = actor,
            ActorRole = "Admin",
            Rationale = cleanNote,
            Timestamp = now
        });

        return ToDto(config);
    }

    private static void UpsertReleaseEntry(
        List<GameVersionReleaseEntry> history,
        string version,
        string downloadUrl,
        string patchNotes,
        DateTime now,
        bool preserveReleaseTime = false)
    {
        var existing = history.FirstOrDefault(e =>
            string.Equals(e.Version?.Trim(), version, StringComparison.OrdinalIgnoreCase));

        if (existing != null)
        {
            existing.DownloadUrl = downloadUrl;
            if (!string.IsNullOrWhiteSpace(patchNotes))
            {
                existing.PatchNotes = patchNotes;
            }
            if (!preserveReleaseTime || existing.ReleasedAtUtc == default)
            {
                existing.ReleasedAtUtc = now;
            }
            existing.EndedAtUtc = null;
        }
        else
        {
            history.Add(new GameVersionReleaseEntry
            {
                Version = version,
                FileName = $"Demo {version}.zip",
                FileSizeLabel = string.Empty,
                DownloadUrl = downloadUrl,
                ReleasedAtUtc = now,
                EndedAtUtc = null,
                PatchNotes = patchNotes
            });
        }
    }

    private static GameVersionDto ToDto(GameVersionConfig config)
    {
        var orderedHistory = (config.ReleaseHistory ?? [])
            .OrderByDescending(e => e.ReleasedAtUtc)
            .ToList();

        return new GameVersionDto
        {
            LatestVersion = config.LatestVersion,
            MinSupportedVersion = config.MinSupportedVersion,
            DownloadUrl = config.DownloadUrl,
            PatchNotes = config.PatchNotes,
            UpdatedAt = config.UpdatedAt,
            BalanceWindowStartUtc = config.BalanceWindowStartUtc ?? config.UpdatedAt,
            BalanceBaselineNote = config.BalanceBaselineNote,
            ReleaseHistory = orderedHistory
        };
    }
}
