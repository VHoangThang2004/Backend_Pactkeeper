using GameInventoryApi.Models;

namespace GameInventoryApi.Data;

/// <summary>
/// Canonical release timeline for PactKeeper builds (0.901 -> 0.912) synchronized with Google Drive Demo releases.
/// Release dates are Vietnam local dates (UTC+7 00:00:00 -> previous day 17:00:00 UTC) so local calendar days align cleanly.
/// </summary>
public static class OfficialGameVersions
{
    public const string LatestOfficialVersion = "0.912";
    public const string DefaultMinSupportedVersion = LatestOfficialVersion;
    public const string CanonicalDownloadUrl =
        "https://github.com/VHoangThang2004/Unity_Pactkeeper/releases/latest/download/Pactkeeper-windows.zip";

    private static DateTime VnDateToUtc(int year, int month, int day)
        => new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Utc).AddHours(-7);

    public static List<GameVersionReleaseEntry> CreateDefaultHistory()
    {
        var entries = new List<GameVersionReleaseEntry>
        {
            new()
            {
                Version = "0.901",
                FileName = "Demo 0.901.zip",
                FileSizeLabel = "127.7 MB",
                DownloadUrl = "https://drive.google.com/file/d/1BRUGuJX_P7rLxRGUPPOc8ChTNzCvWXM3/view?usp=drive_link",
                ReleasedAtUtc = VnDateToUtc(2026, 11, 18),
                PatchNotes = "Demo build v0.901."
            },
            new()
            {
                Version = "0.906",
                FileName = "Demo 0.906.zip",
                FileSizeLabel = "159.0 MB",
                DownloadUrl = "https://drive.google.com/file/d/1DvuCgvhlyvrOfQKEcV1hxMmHdVzkrbTb/view?usp=drive_link",
                ReleasedAtUtc = VnDateToUtc(2026, 11, 29),
                PatchNotes = "Demo build v0.906."
            },
            new()
            {
                Version = "0.907",
                FileName = "Demo 0.907.zip",
                FileSizeLabel = "166.1 MB",
                DownloadUrl = "https://drive.google.com/file/d/1tiDEaZalGET_JZ5yqcLSD1KZjBUdHw4a/view?usp=drive_link",
                ReleasedAtUtc = VnDateToUtc(2026, 11, 30),
                PatchNotes = "Demo build v0.907."
            },
            new()
            {
                Version = "0.908",
                FileName = "Demo 0.908.zip",
                FileSizeLabel = "195.4 MB",
                DownloadUrl = "https://drive.google.com/file/d/1s0qer609RFuqpVU7Ia93OVj4sKcGdDVp/view?usp=drive_link",
                ReleasedAtUtc = VnDateToUtc(2026, 12, 3),
                PatchNotes = "Demo build v0.908."
            },
            new()
            {
                Version = "0.909",
                FileName = "Demo 0.909.zip",
                FileSizeLabel = "190.7 MB",
                DownloadUrl = "https://drive.google.com/file/d/14f8FAKbqGwQlqR6OUfQKvxwPeknqy9u8/view?usp=drive_link",
                ReleasedAtUtc = VnDateToUtc(2026, 12, 4),
                PatchNotes = "Demo build v0.909."
            },
            new()
            {
                Version = "0.910",
                FileName = "Demo 0.910.zip",
                FileSizeLabel = "190.7 MB",
                DownloadUrl = "https://drive.google.com/file/d/17F52VjXx4AW0QGtK9tUXn9O3pi3UK4p6/view?usp=drive_link",
                ReleasedAtUtc = VnDateToUtc(2026, 12, 6),
                PatchNotes = "Demo build v0.910."
            },
            new()
            {
                Version = "0.911",
                FileName = "Demo 0.911.zip",
                FileSizeLabel = "208.3 MB",
                DownloadUrl = "https://drive.google.com/file/d/1AUemnn6jY7-5QBBZO-591T8Bdu-TgagY/view?usp=drive_link",
                ReleasedAtUtc = VnDateToUtc(2026, 12, 11),
                PatchNotes = "Demo build v0.911."
            },
            new()
            {
                Version = "0.912",
                FileName = "Demo 0.912.zip",
                FileSizeLabel = "210.7 MB",
                DownloadUrl = "https://drive.google.com/file/d/1NEXE7hWCJ2mXvddI3T7lm1oWr0BUVlDZ/view?usp=drive_link",
                ReleasedAtUtc = VnDateToUtc(2026, 12, 17),
                PatchNotes = "Latest Demo build v0.912."
            }
        };

        return NormalizeHistoryWindows(entries);
    }

    public static List<GameVersionReleaseEntry> NormalizeHistoryWindows(IEnumerable<GameVersionReleaseEntry> entries)
    {
        var ordered = entries
            .Where(e => e != null && !string.IsNullOrWhiteSpace(e.Version))
            .GroupBy(e => e.Version.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(e => e.ReleasedAtUtc)
            .ToList();

        for (int i = 0; i < ordered.Count; i++)
        {
            ordered[i].EndedAtUtc = i + 1 < ordered.Count
                ? ordered[i + 1].ReleasedAtUtc
                : null;
        }

        return ordered;
    }

    public static bool IsKnownPreLatestVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return true;
        string v = version.Trim();
        return v is "0.901" or "0.906" or "0.907" or "0.908" or "0.909" or "0.910" or "0.911";
    }
}
