using GameInventoryApi.Models;
using GameInventoryApi.Services;
using MongoDB.Driver;

namespace GameInventoryApi.Data;

public static class SeedData
{
    public static async Task InitializeAsync(IMongoDatabase database)
    {
        await SeedLibraryAsync(database);
        await SeedAdminRolesAsync(database);
        await SeedUsersAsync(database);
        await SeedTopUpPacksAsync(database);
        await SeedGachaBannersAsync(database);
        await SeedChapterConfigsAsync(database);
        await SeedRewardRulesAsync(database);
        await SeedRepeatingQuestsAsync(database);
        await EnsureMailExpiryAsync(database);
        await SeedGameVersionConfigAsync(database);
    }

    private static async Task SeedGameVersionConfigAsync(IMongoDatabase database)
    {
        var col = database.GetCollection<GameVersionConfig>("GameVersionConfigs");
        var existing = await col.Find(_ => true).FirstOrDefaultAsync();

        // DB-first (Seed-once):
        // 1) Fresh database -> seed initial GameVersionConfig + official release history.
        // 2) Existing database without ReleaseHistory -> migrate once and sync stale pre-0.912 config.
        // 3) Existing database with ReleaseHistory already populated -> MongoDB is the Single Source of Truth;
        //    never overwrite admin-managed LatestVersion, DownloadUrl, PatchNotes, or ReleaseHistory on restart.
        if (existing == null)
        {
            var officialHistory = OfficialGameVersions.CreateDefaultHistory();
            var latestOfficial = officialHistory.Last();

            await col.InsertOneAsync(new GameVersionConfig
            {
                LatestVersion = latestOfficial.Version,
                MinSupportedVersion = OfficialGameVersions.DefaultMinSupportedVersion,
                DownloadUrl = latestOfficial.DownloadUrl,
                PatchNotes = latestOfficial.PatchNotes,
                UpdatedAt = latestOfficial.ReleasedAtUtc,
                BalanceWindowStartUtc = latestOfficial.ReleasedAtUtc,
                BalanceBaselineNote = $"Version {latestOfficial.Version} released (17/12/2026)",
                UpdatedBy = "Seed",
                ReleaseHistory = officialHistory
            });
            Console.WriteLine($"[Seed] GameVersionConfig initialized to v{latestOfficial.Version} with {officialHistory.Count} official releases.");
            return;
        }

        if (existing.ReleaseHistory != null && existing.ReleaseHistory.Count > 0)
        {
            // Already seeded: preserve MongoDB as Single Source of Truth (only ensure BalanceWindowStartUtc is non-null).
            if (!existing.BalanceWindowStartUtc.HasValue)
            {
                existing.BalanceWindowStartUtc = existing.UpdatedAt;
                await col.ReplaceOneAsync(c => c.Id == existing.Id, existing);
            }
            return;
        }

        // One-time migration for legacy GameVersionConfig documents with empty ReleaseHistory
        var seededHistory = OfficialGameVersions.CreateDefaultHistory();
        var latestSeeded = seededHistory.Last();
        existing.ReleaseHistory = seededHistory;

        bool isStaleDefaultSeed = string.Equals(existing.LatestVersion?.Trim(), "1.0.0", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(existing.UpdatedBy, "Seed", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(existing.UpdatedBy, "System", StringComparison.OrdinalIgnoreCase));

        if (isStaleDefaultSeed || OfficialGameVersions.IsKnownPreLatestVersion(existing.LatestVersion))
        {
            existing.LatestVersion = latestSeeded.Version;
            existing.DownloadUrl = latestSeeded.DownloadUrl;
            if (string.IsNullOrWhiteSpace(existing.PatchNotes) || existing.PatchNotes == "Initial release.")
            {
                existing.PatchNotes = latestSeeded.PatchNotes;
            }
            existing.UpdatedAt = latestSeeded.ReleasedAtUtc;
            existing.BalanceWindowStartUtc = latestSeeded.ReleasedAtUtc;
            existing.BalanceBaselineNote = $"Version {latestSeeded.Version} released (17/12/2026)";
        }
        else if (!existing.BalanceWindowStartUtc.HasValue)
        {
            existing.BalanceWindowStartUtc = existing.UpdatedAt;
        }

        await col.ReplaceOneAsync(c => c.Id == existing.Id, existing);
        Console.WriteLine($"[Seed] GameVersionConfig migrated once (Latest: v{existing.LatestVersion}, Releases: {existing.ReleaseHistory.Count}).");
    }

    private static async Task SeedChapterConfigsAsync(IMongoDatabase database)
    {
        var chapters = database.GetCollection<ChapterConfig>("ChapterConfigs");
        // Seed once: after that MongoDB is the source of truth, a restart must never overwrite story config.
        if (await chapters.CountDocumentsAsync(_ => true) > 0)
        {
            Console.WriteLine("[Seed] ChapterConfigs already seeded, skipping.");
            return;
        }

        var configs = new[]
        {
            new ChapterConfig
            {
                ChapterId = 0,
                Title = "Chapter 0 - The Covenant of Time",
                MapId = "MD_PVE_C0S1",
                Scenes = new List<SceneConfig>
                {
                    new SceneConfig
                    {
                        SceneId = 0,
                        Type = SceneType.Cutscene,
                        Description = "0.0 - Signing the First Pact",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 1,
                        Type = SceneType.Battle,
                        Description = "0.1 - One Jump",
                        MapId = "MD_PVE_C0S1",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 2,
                        Type = SceneType.Battle,
                        Description = "0.2 - Once per Instant",
                        MapId = "MD_PVE_C0S2",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 3,
                        Type = SceneType.Battle,
                        Description = "0.3 - The Price of Acting",
                        MapId = "MD_PVE_C0S3",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 4,
                        Type = SceneType.Battle,
                        Description = "0.4 - Find the Way",
                        MapId = "MD_PVE_C0S4",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 5,
                        Type = SceneType.Battle,
                        Description = "0.5 - First Strike",
                        MapId = "MD_PVE_C0S5",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 6,
                        Type = SceneType.Battle,
                        Description = "0.6 - From Above",
                        MapId = "MD_PVE_C0S6",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 7,
                        Type = SceneType.Battle,
                        Description = "0.7 - Break the Limit",
                        MapId = "MD_PVE_C0S7",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 8,
                        Type = SceneType.Battle,
                        Description = "0.8 - Exam: The Dummy",
                        MapId = "MD_PVE_C0S8",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 9,
                        Type = SceneType.Battle,
                        Description = "0.9 - Together",
                        MapId = "MD_PVE_C0S9",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 10,
                        Type = SceneType.Battle,
                        Description = "0.10 - Push",
                        MapId = "MD_PVE_C0S10",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 11,
                        Type = SceneType.Battle,
                        Description = "0.11 - The Art of Resting",
                        MapId = "MD_PVE_C0S11",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 12,
                        Type = SceneType.Battle,
                        Description = "0.12 - Final Exam: One Moment",
                        MapId = "MD_PVE_C0S12",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 13,
                        Type = SceneType.Dialogue,
                        Description = "0.13 - Sanctum Command Overview",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 14,
                        Type = SceneType.Dialogue,
                        Description = "0.14 - Roster of the Bound",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 15,
                        Type = SceneType.Dialogue,
                        Description = "0.15 - Arming the Vanguard",
                        AutoResume = true,
                        AutoAdvance = true
                    },
                }
            },
            new ChapterConfig
            {
                ChapterId = 1,
                Title = "Chapter 1 - The Iron Wall",
                MapId = "MD_PVE_C1S1",
                Scenes = new List<SceneConfig>
                {
                    new SceneConfig
                    {
                        SceneId = 1,
                        Type = SceneType.Battle,
                        Description = "1.1 - The Red Eye",
                        MapId = "MD_PVE_C1S1",
                        AutoResume = false,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 2,
                        Type = SceneType.Battle,
                        Description = "1.2 - Out of Reach",
                        MapId = "MD_PVE_C1S2",
                        AutoResume = false,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 3,
                        Type = SceneType.Battle,
                        Description = "1.3 - Hold the Line",
                        MapId = "MD_PVE_C1S3",
                        AutoResume = false,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 4,
                        Type = SceneType.Battle,
                        Description = "1.4 - Pick Your Team",
                        MapId = "MD_PVE_C1S4",
                        AutoResume = false,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 5,
                        Type = SceneType.Battle,
                        Description = "1.5 - Exam: The Iron Wall",
                        MapId = "MD_PVE_C1S5",
                        AutoResume = false,
                        AutoAdvance = true
                    },
                }
            },
            new ChapterConfig
            {
                ChapterId = 2,
                Title = "Chapter 2 - Long Reach in the Mire",
                MapId = "MD_PVE_C2S1",
                Scenes = new List<SceneConfig>
                {
                    new SceneConfig
                    {
                        SceneId = 1,
                        Type = SceneType.Battle,
                        Description = "2.1 - The Half-Instant Remedy",
                        MapId = "MD_PVE_C2S1",
                        AutoResume = false,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 2,
                        Type = SceneType.Battle,
                        Description = "2.2 - Lenses of Far Sight",
                        MapId = "MD_PVE_C2S2",
                        AutoResume = false,
                        AutoAdvance = true
                    },
                }
            },
            new ChapterConfig
            {
                ChapterId = 3,
                Title = "Chapter 3 - The Forest Pact",
                MapId = "MD_PVE_C3S1",
                Scenes = new List<SceneConfig>
                {
                    new SceneConfig
                    {
                        SceneId = 1,
                        Type = SceneType.Battle,
                        Description = "3.1 - Roots of Nature's Force",
                        MapId = "MD_PVE_C3S1",
                        AutoResume = false,
                        AutoAdvance = true
                    },
                    new SceneConfig
                    {
                        SceneId = 2,
                        Type = SceneType.Battle,
                        Description = "3.2 - The Unifier's Trial",
                        MapId = "MD_PVE_C3S2",
                        AutoResume = false,
                        AutoAdvance = true
                    },
                }
            },
            new ChapterConfig
            {
                ChapterId = 4,
                Title = "Chapter 4 - Throne of the Eclipse",
                MapId = "MD_PVE_C4S1",
                Scenes = new List<SceneConfig>
                {
                    new SceneConfig
                    {
                        SceneId = 1,
                        Type = SceneType.Battle,
                        Description = "4.1 - Sovereign of the Broken Pact",
                        MapId = "MD_PVE_C4S1",
                        AutoResume = false,
                        AutoAdvance = false
                    },
                }
            }
        };

        await chapters.InsertManyAsync(configs);

        Console.WriteLine("[Seed] ChapterConfigs (Chapters 0..4) seeded with AutoResume=false for Ch1..4.");
    }

    private static async Task SeedLibraryAsync(IMongoDatabase database)
    {
        var skills = database.GetCollection<SkillDefinition>("SkillDefinitions");
        if (await skills.CountDocumentsAsync(_ => true) > 0)
        {
            await BackfillSkillNamesAsync(skills);
            Console.WriteLine("[Seed] Library already seeded, skipping.");
            return;
        }

        await SeedSkillsAsync(skills);
        await SeedClassesAsync(database);
        await SeedUnitsAsync(database);
        await SeedWeaponsAsync(database);
        await SeedTrinketsAsync(database);

        Console.WriteLine("[Seed] Library seeded.");
    }

    private static async Task SeedAdminRolesAsync(IMongoDatabase database)
    {
        var col = database.GetCollection<AdminRoleDefinition>("AdminRoles");
        var existing = await col.Find(_ => true).ToListAsync();
        var existingNames = existing.Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var def in AdminSecurityHelper.GetDefaultRoleDefinitions())
        {
            if (!existingNames.Contains(def.Name))
            {
                await col.InsertOneAsync(def);
                Console.WriteLine($"[Seed] Ensured AdminRole '{def.Name}'.");
            }
        }

        // Backfill new events.* permissions onto legacy 22-permission Admin role documents
        var adminRole = existing.FirstOrDefault(r =>
            string.Equals(r.Name, "Admin", StringComparison.OrdinalIgnoreCase));
        if (adminRole != null)
        {
            var hasEventsPerms = adminRole.Permissions.Any(p =>
                string.Equals(p, "events.view", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p, "events.manage", StringComparison.OrdinalIgnoreCase));
            var hasRewardsManage = adminRole.Permissions.Any(p =>
                string.Equals(p, "rewards.manage", StringComparison.OrdinalIgnoreCase));

            if (!hasEventsPerms && hasRewardsManage)
            {
                var updatedPerms = AdminSecurityHelper.EnforceRolePermissionBoundaries(
                    "Admin",
                    [.. adminRole.Permissions, "events.view", "events.manage"]);
                var update = Builders<AdminRoleDefinition>.Update
                    .Set(r => r.Permissions, updatedPerms)
                    .Set(r => r.UpdatedAt, DateTime.UtcNow);
                await col.UpdateOneAsync(r => r.Id == adminRole.Id, update);
                Console.WriteLine("[Seed] Backfilled events.view and events.manage on Admin role.");
            }
        }

        // Strip deprecated/unknown permission keys (e.g. removed payments.troubleshoot) from existing roles
        foreach (var role in existing)
        {
            var cleaned = AdminSecurityHelper.EnforceRolePermissionBoundaries(role.Name, role.Permissions);
            var hasDeprecated = role.Permissions.Any(p =>
                !AdminSecurityHelper.AllPermissions.Contains(p, StringComparer.OrdinalIgnoreCase));
            if (hasDeprecated)
            {
                var update = Builders<AdminRoleDefinition>.Update
                    .Set(r => r.Permissions, cleaned)
                    .Set(r => r.UpdatedAt, DateTime.UtcNow);
                await col.UpdateOneAsync(r => r.Id == role.Id, update);
                Console.WriteLine($"[Seed] Removed deprecated permissions from AdminRole '{role.Name}'.");
            }
        }
    }

    private static async Task SeedUsersAsync(IMongoDatabase database)
    {
        var users = database.GetCollection<User>("Users");
        if (await users.CountDocumentsAsync(_ => true) > 0)
        {
            if (!await users.Find(u => u.Username == "moderator").AnyAsync())
            {
                await users.InsertOneAsync(new User { Username = "moderator", PasswordHash = AdminSecurityHelper.HashPassword("admin123"), Role = "Moderator", HasPassword = true });
            }
            if (!await users.Find(u => u.Username == "techsupport").AnyAsync())
            {
                await users.InsertOneAsync(new User { Username = "techsupport", PasswordHash = AdminSecurityHelper.HashPassword("admin123"), Role = "Technical Support", HasPassword = true });
            }
            var removedLegacyServers = await users.DeleteManyAsync(
                u => u.Username == "gameserver" || u.Role == "Server");
            if (removedLegacyServers.DeletedCount > 0)
            {
                Console.WriteLine($"[Seed] Removed {removedLegacyServers.DeletedCount} legacy headless server account(s).");
            }
            Console.WriteLine("[Seed] Users already seeded, ensured moderator and techsupport accounts.");
            await MigratePlaintextPasswordsAsync(users);
            return;
        }

        var profiles = database.GetCollection<PlayerProfile>("PlayerProfiles");
        await users.DeleteManyAsync(_ => true);
        await profiles.DeleteManyAsync(_ => true);

        var admin = new User { Username = "admin", PasswordHash = AdminSecurityHelper.HashPassword("admin123"), Role = "Admin", HasPassword = true };
        await users.InsertOneAsync(admin);

        var player1 = new User { Username = "player1", PasswordHash = AdminSecurityHelper.HashPassword("player123"), Role = "Player", HasPassword = true };
        await users.InsertOneAsync(player1);
        await SeedPlayerProfileAsync(database, player1.Id, player1.Username);

        var player2 = new User { Username = "player2", PasswordHash = AdminSecurityHelper.HashPassword("player123"), Role = "Player", HasPassword = true };
        await users.InsertOneAsync(player2);
        await SeedPlayerProfileAsync(database, player2.Id, player2.Username);

        Console.WriteLine("[Seed] Users seeded.");
        await MigratePlaintextPasswordsAsync(users);
    }

    private static async Task MigratePlaintextPasswordsAsync(IMongoCollection<User> users)
    {
        var allUsersWithPassword = await users
            .Find(u => u.PasswordHash != null && u.PasswordHash != "")
            .ToListAsync();

        var migratedCount = 0;
        foreach (var user in allUsersWithPassword)
        {
            if (AdminSecurityHelper.IsHashedPassword(user.PasswordHash))
            {
                continue;
            }

            var hashedPassword = AdminSecurityHelper.HashPassword(user.PasswordHash);
            var update = Builders<User>.Update.Set(u => u.PasswordHash, hashedPassword);
            await users.UpdateOneAsync(u => u.Id == user.Id, update);
            migratedCount++;
        }

        if (migratedCount > 0)
        {
            Console.WriteLine($"[Seed] Migrated {migratedCount} plaintext user password(s) across all roles to PBKDF2-SHA256.");
        }
    }

    private static async Task SeedPlayerProfileAsync(IMongoDatabase database, string playerId, string username)
    {
        var unitDefs = await database.GetCollection<UnitDefinition>("UnitDefinitions")
            .Find(u => u.GivenAtRegister).ToListAsync();

        var weaponDefs = await database.GetCollection<WeaponDefinition>("WeaponDefinitions")
            .Find(w => w.GivenAtRegister).ToListAsync();

        var trinketDefs = await database.GetCollection<TrinketDefinition>("TrinketDefinitions")
            .Find(t => t.GivenAtRegister).ToListAsync();

        var profile = new PlayerProfile
        {
            PlayerId = playerId,
            Username = username,
            OwnedUnits = unitDefs.Select(u => new OwnedUnit
            {
                OwnedUnitId = Guid.NewGuid().ToString(),
                UnitDefinitionUId = u.UId,
                Grade = 2,
                UnlockedClassIds = [.. u.ClassIds],
                EquippedMovementSkillId = -1,
                EquippedOwnedWeaponId = string.Empty,
                EquippedOwnedTrinketId = string.Empty,
                EquippedClassSkillId = -1,
            }).ToList(),
            OwnedWeapons = weaponDefs.Select(w => new OwnedWeapon
            {
                OwnedWeaponId = Guid.NewGuid().ToString(),
                WeaponDefinitionId = w.WeaponId,
            }).ToList(),
            OwnedTrinkets = trinketDefs.Select(t => new OwnedTrinket
            {
                OwnedTrinketId = Guid.NewGuid().ToString(),
                TrinketDefinitionId = t.TrinketId,
            }).ToList(),
        };

        await database.GetCollection<PlayerProfile>("PlayerProfiles").InsertOneAsync(profile);
    }

    private static async Task SeedTopUpPacksAsync(IMongoDatabase database)
    {
        var col = database.GetCollection<TopUpPack>("TopUpPacks");
        if (await col.CountDocumentsAsync(_ => true) > 0)
        {
            Console.WriteLine("[Seed] TopUpPacks already seeded, skipping.");
            return;
        }

        await col.InsertManyAsync(new[]
        {
            new TopUpPack
            {
                Name = "Gem Starter",
                PriceVnd = 20_000,
                GemsAmount = 200,
                WeaponDefinitionIds = [],
                TrinketDefinitionIds = [],
                UnitDefinitionIds = [],
                IsAvailable = true,
            },
            new TopUpPack
            {
                Name = "Gem Pouch",
                PriceVnd = 50_000,
                GemsAmount = 550,
                WeaponDefinitionIds = [],
                TrinketDefinitionIds = [],
                UnitDefinitionIds = [],
                IsAvailable = true,
            },
            new TopUpPack
            {
                Name = "Gem Chest",
                PriceVnd = 100_000,
                GemsAmount = 1_200,
                WeaponDefinitionIds = [],
                TrinketDefinitionIds = [],
                UnitDefinitionIds = [],
                IsAvailable = true,
            },
            new TopUpPack
            {
                Name = "Assassin Bundle",
                PriceVnd = 25_000,
                GemsAmount = 50,
                WeaponDefinitionIds = [1],
                TrinketDefinitionIds = [1],
                UnitDefinitionIds = [],
                IsAvailable = true,
            },
            new TopUpPack
            {
                Name = "Full Arsenal",
                PriceVnd = 200_000,
                GemsAmount = 1_000,
                WeaponDefinitionIds = [1, 2, 3, 4, 5, 6],
                TrinketDefinitionIds = [1],
                UnitDefinitionIds = [],
                IsAvailable = true,
            },
        });

        Console.WriteLine("[Seed] TopUpPacks seeded.");
    }

    private static readonly Dictionary<int, string> DefaultSkillNames = new()
    {
        [1001] = "Sneaky Steps",
        [1002] = "Tanky Movement",
        [1003] = "Warrior's Movement",
        [1004] = "Archer's Movement",
        [1005] = "Physician's Movement",
        [1006] = "Druid's Movement",
        [2001] = "Dagger Thrust",
        [2002] = "Defensive Slash",
        [2003] = "Axe Swing",
        [2004] = "Accurate Shot",
        [2005] = "Heal!",
        [2006] = "Thorns Attack!",
        [3001] = "Limit Break!",
        [3002] = "Guard!",
        [3003] = "Push!",
        [3004] = "Focused Aim",
        [3005] = "Triage!",
        [3006] = "Pull!",
        [4002] = "Far Sight!",
        [4003] = "Turbo!",
        [4004] = "Sharp Sight!",
        [5001] = "Ambush",
        [5002] = "The Guardian",
        [5003] = "Assault",
        [5004] = "Steady Aim",
        [5005] = "The Physician",
        [5006] = "Nature's Force",
        [5007] = "The Berserker",
    };

    private static async Task SeedSkillsAsync(IMongoCollection<SkillDefinition> skills)
    {
        var entries = new List<SkillDefinition>();
        for (int i = 1001; i <= 1006; i++) entries.Add(new SkillDefinition { SkillId = i, Name = DefaultSkillNames.GetValueOrDefault(i, string.Empty) });
        for (int i = 2001; i <= 2006; i++) entries.Add(new SkillDefinition { SkillId = i, Name = DefaultSkillNames.GetValueOrDefault(i, string.Empty) });
        for (int i = 3001; i <= 3006; i++) entries.Add(new SkillDefinition { SkillId = i, Name = DefaultSkillNames.GetValueOrDefault(i, string.Empty) });
        for (int i = 4001; i <= 4006; i++) entries.Add(new SkillDefinition { SkillId = i, Name = DefaultSkillNames.GetValueOrDefault(i, string.Empty) });
        for (int i = 5001; i <= 5006; i++) entries.Add(new SkillDefinition { SkillId = i, Name = DefaultSkillNames.GetValueOrDefault(i, string.Empty) });
        await skills.InsertManyAsync(entries);
    }

    private static async Task BackfillSkillNamesAsync(IMongoCollection<SkillDefinition> skills)
    {
        var existing = await skills.Find(_ => true).ToListAsync();
        int updatedCount = 0;

        foreach (var skill in existing)
        {
            if (!string.IsNullOrWhiteSpace(skill.Name)) continue;
            if (!DefaultSkillNames.TryGetValue(skill.SkillId, out var defaultName) || string.IsNullOrWhiteSpace(defaultName)) continue;

            var update = Builders<SkillDefinition>.Update.Set(s => s.Name, defaultName);
            await skills.UpdateOneAsync(s => s.Id == skill.Id, update);
            updatedCount++;
        }

        if (updatedCount > 0)
        {
            Console.WriteLine($"[Seed] Backfilled display names for {updatedCount} SkillDefinitions.");
        }
    }

    private static async Task SeedClassesAsync(IMongoDatabase database)
    {
        var classes = database.GetCollection<ClassDefinition>("ClassDefinitions");
        await classes.InsertManyAsync(new[]
        {
            new ClassDefinition { ClassId = 1, Name = "Assassin",  MovementSkillId = 1001, ClassSkillId = 3001 },
            new ClassDefinition { ClassId = 2, Name = "Tank",      MovementSkillId = 1002, ClassSkillId = 3002 },
            new ClassDefinition { ClassId = 3, Name = "Warrior",   MovementSkillId = 1003, ClassSkillId = 3003 },
            new ClassDefinition { ClassId = 4, Name = "Archer",    MovementSkillId = 1004, ClassSkillId = 3004 },
            new ClassDefinition { ClassId = 5, Name = "Physician", MovementSkillId = 1005, ClassSkillId = 3005 },
            new ClassDefinition { ClassId = 6, Name = "Druid",     MovementSkillId = 1006, ClassSkillId = 3006 },
        });
    }

    private static async Task SeedUnitsAsync(IMongoDatabase database)
    {
        var units = database.GetCollection<UnitDefinition>("UnitDefinitions");
        await units.InsertManyAsync(new[]
        {
            new UnitDefinition
            {
                UId = 1, UnitName = "Assassin", PassiveSkillId = -1, ClassIds = [1], GivenAtRegister = true,
                StatsByGrade =
                [
                    new() { Grade = 1, MaxHP = 1, MaxSkillPoint = 3, Speed = 135, DamageMultiplier = 100, DamageReduction = 0 },
                    new() { Grade = 2, MaxHP = 3, MaxSkillPoint = 4, Speed = 140, DamageMultiplier = 100, DamageReduction = 0 },
                ]
            },
            new UnitDefinition
            {
                UId = 2, UnitName = "Tank", PassiveSkillId = -1, ClassIds = [2], GivenAtRegister = true,
                StatsByGrade =
                [
                    new() { Grade = 1, MaxHP = 3, MaxSkillPoint = 2, Speed = 100, DamageMultiplier = 100, DamageReduction = 0 },
                    new() { Grade = 2, MaxHP = 5, MaxSkillPoint = 3, Speed = 110, DamageMultiplier = 100, DamageReduction = 0 },
                ]
            },
            new UnitDefinition
            {
                UId = 3, UnitName = "Warrior", PassiveSkillId = -1, ClassIds = [3], GivenAtRegister = true,
                StatsByGrade =
                [
                    new() { Grade = 1, MaxHP = 2, MaxSkillPoint = 2, Speed = 110, DamageMultiplier = 100, DamageReduction = 0 },
                    new() { Grade = 2, MaxHP = 4, MaxSkillPoint = 3, Speed = 120, DamageMultiplier = 100, DamageReduction = 0 },
                ]
            },
            new UnitDefinition
            {
                UId = 4, UnitName = "Archer", PassiveSkillId = -1, ClassIds = [4], GivenAtRegister = true,
                StatsByGrade =
                [
                    new() { Grade = 1, MaxHP = 1, MaxSkillPoint = 2, Speed = 120, DamageMultiplier = 100, DamageReduction = 0 },
                    new() { Grade = 2, MaxHP = 3, MaxSkillPoint = 3, Speed = 130, DamageMultiplier = 100, DamageReduction = 0 },
                ]
            },
            new UnitDefinition
            {
                UId = 5, UnitName = "Physician", PassiveSkillId = -1, ClassIds = [5], GivenAtRegister = true,
                StatsByGrade =
                [
                    new() { Grade = 1, MaxHP = 1, MaxSkillPoint = 3, Speed = 110, DamageMultiplier = 100, DamageReduction = 0 },
                    new() { Grade = 2, MaxHP = 3, MaxSkillPoint = 5, Speed = 120, DamageMultiplier = 100, DamageReduction = 0 },
                ]
            },
            new UnitDefinition
            {
                UId = 6, UnitName = "Druid", PassiveSkillId = -1, ClassIds = [6], GivenAtRegister = false,
                StatsByGrade =
                [
                    new() { Grade = 1, MaxHP = 3, MaxSkillPoint = 2, Speed = 120, DamageMultiplier = 100, DamageReduction = 0 },
                    new() { Grade = 2, MaxHP = 4, MaxSkillPoint = 3, Speed = 130, DamageMultiplier = 100, DamageReduction = 0 },
                ]
            },
        });
    }

    private static async Task SeedWeaponsAsync(IMongoDatabase database)
    {
        var weapons = database.GetCollection<WeaponDefinition>("WeaponDefinitions");
        await weapons.InsertManyAsync(new[]
        {
            // Tier 1 - no stat modifiers, given at register
            new WeaponDefinition { WeaponId = 1, Name = "Dagger",          ClassId = 1, SkillId = 2001, StatModifiers = new(), GivenAtRegister = true  },
            new WeaponDefinition { WeaponId = 2, Name = "Sword & Shield",  ClassId = 2, SkillId = 2002, StatModifiers = new(), GivenAtRegister = true  },
            new WeaponDefinition { WeaponId = 3, Name = "Axe",             ClassId = 3, SkillId = 2003, StatModifiers = new(), GivenAtRegister = true  },
            new WeaponDefinition { WeaponId = 4, Name = "CrossBow",        ClassId = 4, SkillId = 2004, StatModifiers = new(), GivenAtRegister = true  },
            new WeaponDefinition { WeaponId = 5, Name = "Holy Book",       ClassId = 5, SkillId = 2005, StatModifiers = new(), GivenAtRegister = true  },
            new WeaponDefinition { WeaponId = 6, Name = "Staff of the Druid", ClassId = 6, SkillId = 2006, StatModifiers = new(), GivenAtRegister = true  },
            // Tier 2 - with stat modifiers, gacha only
            new WeaponDefinition { WeaponId = 7,  Name = "Sharp Dagger",   ClassId = 1, SkillId = 2001, StatModifiers = new() { Speed = 5 },           GivenAtRegister = false },
            new WeaponDefinition { WeaponId = 8,  Name = "Kite Shield",    ClassId = 2, SkillId = 2002, StatModifiers = new() { MaxHP = 1 },            GivenAtRegister = false },
            new WeaponDefinition { WeaponId = 9,  Name = "War Axe",        ClassId = 3, SkillId = 2003, StatModifiers = new() { MaxHP = 1 },            GivenAtRegister = false },
            new WeaponDefinition { WeaponId = 10, Name = "Compound Bow",   ClassId = 4, SkillId = 2004, StatModifiers = new() { Speed = 5 },           GivenAtRegister = false },
            new WeaponDefinition { WeaponId = 11, Name = "Sacred Tome",    ClassId = 5, SkillId = 2005, StatModifiers = new() { MaxSkillPoint = 1 },   GivenAtRegister = false },
            new WeaponDefinition { WeaponId = 12, Name = "Ancient Staff",  ClassId = 6, SkillId = 2006, StatModifiers = new() { MaxHP = 1 },            GivenAtRegister = false },
        });
    }

    private static async Task SeedTrinketsAsync(IMongoDatabase database)
    {
        var trinkets = database.GetCollection<TrinketDefinition>("TrinketDefinitions");
        await trinkets.InsertManyAsync(new[]
        {
            // Tier 1 - no stat modifiers
            new TrinketDefinition { TrinketId = 1, Name = "High Heels",    SkillId = 4001, StatModifiers = new(), GivenAtRegister = false },
            new TrinketDefinition { TrinketId = 2, Name = "Monocle",       SkillId = 4002, StatModifiers = new(), GivenAtRegister = true  },
            new TrinketDefinition { TrinketId = 3, Name = "Strong Boots",  SkillId = 4003, StatModifiers = new(), GivenAtRegister = true  },
            new TrinketDefinition { TrinketId = 4, Name = "Spyglass",      SkillId = 4004, StatModifiers = new(), GivenAtRegister = true  },
            // Tier 2 - with stat modifiers, gacha only
            new TrinketDefinition { TrinketId = 5, Name = "Steel Heels",      SkillId = 4001, StatModifiers = new() { Speed = 5 },         GivenAtRegister = false },
            new TrinketDefinition { TrinketId = 6, Name = "Jeweled Monocle",  SkillId = 4002, StatModifiers = new() { MaxSkillPoint = 1 }, GivenAtRegister = false },
            new TrinketDefinition { TrinketId = 7, Name = "Iron Boots",       SkillId = 4003, StatModifiers = new() { MaxHP = 1 },         GivenAtRegister = false },
            new TrinketDefinition { TrinketId = 8, Name = "Brass Spyglass",   SkillId = 4004, StatModifiers = new() { Speed = 5 },         GivenAtRegister = false },
        });
    }

    private static async Task SeedGachaBannersAsync(IMongoDatabase database)
    {
        var col = database.GetCollection<GachaBanner>("GachaBanners");
        if (await col.CountDocumentsAsync(_ => true) > 0)
        {
            Console.WriteLine("[Seed] GachaBanners already seeded, skipping.");
            return;
        }

        // RewardTier: 1=weapons/trinkets no stat  2=weapons/trinkets with stat  3=units
        // Weight is relative - higher = more common

        var standardBanner = new GachaBanner
        {
            Name = "Standard Summon",
            Description = "A permanent banner with all available units and equipment.",
            IsActive = true,
            StartDate = null,
            ExpiryDate = null,
            PityThreshold = 30,
            Items =
            [
                // Tier 3 - units (rarest); ClassId must be in UnitDefinition.ClassIds
                new() { Reward = new() { Type = RewardType.Unit, DefinitionId = 1, ClassId = 1, Amount = 1 }, Weight = 5,  IsFeatured = false, RewardTier = 3 }, // Assassin  → class Assassin(1)
                new() { Reward = new() { Type = RewardType.Unit, DefinitionId = 2, ClassId = 2, Amount = 1 }, Weight = 5,  IsFeatured = false, RewardTier = 3 }, // Tank      → class Tank(2)
                new() { Reward = new() { Type = RewardType.Unit, DefinitionId = 3, ClassId = 3, Amount = 1 }, Weight = 5,  IsFeatured = false, RewardTier = 3 }, // Warrior   → class Warrior(3)
                new() { Reward = new() { Type = RewardType.Unit, DefinitionId = 4, ClassId = 4, Amount = 1 }, Weight = 5,  IsFeatured = false, RewardTier = 3 }, // Archer    → class Archer(4)
                new() { Reward = new() { Type = RewardType.Unit, DefinitionId = 5, ClassId = 5, Amount = 1 }, Weight = 5,  IsFeatured = false, RewardTier = 3 }, // Physician → class Physician(5)
                new() { Reward = new() { Type = RewardType.Unit, DefinitionId = 6, ClassId = 6, Amount = 1 }, Weight = 5,  IsFeatured = false, RewardTier = 3 }, // Druid     → class Druid(6)

                // Tier 2 - weapons with stats (uncommon)
                new() { Reward = new() { Type = RewardType.Weapon, DefinitionId = 7,  Amount = 1 }, Weight = 15, IsFeatured = false, RewardTier = 2 }, // Sharp Dagger   (+5 Spd)
                new() { Reward = new() { Type = RewardType.Weapon, DefinitionId = 8,  Amount = 1 }, Weight = 15, IsFeatured = false, RewardTier = 2 }, // Kite Shield    (+1 HP)
                new() { Reward = new() { Type = RewardType.Weapon, DefinitionId = 9,  Amount = 1 }, Weight = 15, IsFeatured = false, RewardTier = 2 }, // War Axe        (+1 HP)
                new() { Reward = new() { Type = RewardType.Weapon, DefinitionId = 10, Amount = 1 }, Weight = 15, IsFeatured = false, RewardTier = 2 }, // Compound Bow   (+5 Spd)
                new() { Reward = new() { Type = RewardType.Weapon, DefinitionId = 11, Amount = 1 }, Weight = 15, IsFeatured = false, RewardTier = 2 }, // Sacred Tome    (+1 SP)
                new() { Reward = new() { Type = RewardType.Weapon, DefinitionId = 12, Amount = 1 }, Weight = 15, IsFeatured = false, RewardTier = 2 }, // Ancient Staff  (+1 HP)

                // Tier 2 - trinkets with stats (uncommon)
                new() { Reward = new() { Type = RewardType.Trinket, DefinitionId = 5, Amount = 1 }, Weight = 20, IsFeatured = false, RewardTier = 2 }, // Steel Heels     (+5 Spd)
                new() { Reward = new() { Type = RewardType.Trinket, DefinitionId = 6, Amount = 1 }, Weight = 20, IsFeatured = false, RewardTier = 2 }, // Jeweled Monocle (+1 SP)
                new() { Reward = new() { Type = RewardType.Trinket, DefinitionId = 7, Amount = 1 }, Weight = 20, IsFeatured = false, RewardTier = 2 }, // Iron Boots      (+1 HP)
                new() { Reward = new() { Type = RewardType.Trinket, DefinitionId = 8, Amount = 1 }, Weight = 20, IsFeatured = false, RewardTier = 2 }, // Brass Spyglass  (+5 Spd)

                // Tier 1 - weapons no stats (common)
                new() { Reward = new() { Type = RewardType.Weapon, DefinitionId = 1, Amount = 1 }, Weight = 25, IsFeatured = false, RewardTier = 1 }, // Dagger
                new() { Reward = new() { Type = RewardType.Weapon, DefinitionId = 2, Amount = 1 }, Weight = 25, IsFeatured = false, RewardTier = 1 }, // Sword & Shield
                new() { Reward = new() { Type = RewardType.Weapon, DefinitionId = 3, Amount = 1 }, Weight = 25, IsFeatured = false, RewardTier = 1 }, // Axe
                new() { Reward = new() { Type = RewardType.Weapon, DefinitionId = 4, Amount = 1 }, Weight = 25, IsFeatured = false, RewardTier = 1 }, // CrossBow
                new() { Reward = new() { Type = RewardType.Weapon, DefinitionId = 5, Amount = 1 }, Weight = 25, IsFeatured = false, RewardTier = 1 }, // Holy Book
                new() { Reward = new() { Type = RewardType.Weapon, DefinitionId = 6, Amount = 1 }, Weight = 25, IsFeatured = false, RewardTier = 1 }, // Staff of the Druid

                // Tier 1 - trinkets no stats (common)
                new() { Reward = new() { Type = RewardType.Trinket, DefinitionId = 1, Amount = 1 }, Weight = 40, IsFeatured = false, RewardTier = 1 }, // High Heels
                new() { Reward = new() { Type = RewardType.Trinket, DefinitionId = 2, Amount = 1 }, Weight = 40, IsFeatured = false, RewardTier = 1 }, // Monocle
                new() { Reward = new() { Type = RewardType.Trinket, DefinitionId = 3, Amount = 1 }, Weight = 40, IsFeatured = false, RewardTier = 1 }, // Strong Boots
                new() { Reward = new() { Type = RewardType.Trinket, DefinitionId = 4, Amount = 1 }, Weight = 40, IsFeatured = false, RewardTier = 1 }, // Spyglass

                // Tier 1 - gem fillers (most common)
                new() { Reward = new() { Type = RewardType.Gems, DefinitionId = 0, Amount = 50  }, Weight = 200, IsFeatured = false, RewardTier = 1 },
                new() { Reward = new() { Type = RewardType.Gems, DefinitionId = 0, Amount = 100 }, Weight = 80,  IsFeatured = false, RewardTier = 1 },
            ],
            PullOptions =
            [
                new() { PullType = PullType.Single, Price = 160  },
                new() { PullType = PullType.Ten,    Price = 1500 },
            ],
        };

        await col.InsertOneAsync(standardBanner);
        Console.WriteLine("[Seed] GachaBanners seeded.");
    }

    // Once: afterwards daily / weekly quests are managed in the admin panel (switch off, do not turn into Lifetime)
    private static async Task SeedRepeatingQuestsAsync(IMongoDatabase database)
    {
        var col = database.GetCollection<RewardRule>("RewardRules");
        if (await col.CountDocumentsAsync(r => r.ResetPeriod == PurchaseLimitReset.Daily || r.ResetPeriod == PurchaseLimitReset.Weekly) > 0)
            return;

        await col.InsertManyAsync(RepeatingQuests());
        Console.WriteLine("[Seed] Daily and weekly quests added.");
    }

    public static List<RewardRule> RepeatingQuests()
    {
        static RewardRule Quest(PurchaseLimitReset period, string title, string text, string action, int count, int gems,
            RewardCondition? condition = null, string? accumulate = null) => new()
        {
            Title = title,
            Description = text,
            ActionType = action,
            Conditions = condition == null ? [] : [condition],
            AccumulateField = accumulate,
            TargetCount = count,
            Reward = new() { Type = RewardType.Gems, Amount = gems },
            ResetPeriod = period,
        };
        static RewardCondition Won() => new() { Field = "won", Op = "==", Value = "true" };

        return
        [
            Quest(PurchaseLimitReset.Daily, "Report for Duty", "Finish 1 match against another player.", "MatchResult", 1, 50),
            Quest(PurchaseLimitReset.Daily, "Victory of the Day", "Win 1 match.", "MatchResult", 1, 50, Won()),
            Quest(PurchaseLimitReset.Weekly, "Weekly Campaign", "Win 5 matches.", "MatchResult", 5, 300, Won()),
            Quest(PurchaseLimitReset.Weekly, "Weekly Pacts", "Do 5 gacha pulls.", "GachaPull", 5, 200, accumulate: "pullCount"),
        ];
    }

    // MongoDB deletes quest mails by itself once they expire. Other mails are not touched.
    private static async Task EnsureMailExpiryAsync(IMongoDatabase database)
    {
        try
        {
            await database.GetCollection<GameNotification>("GameNotifications").Indexes.CreateOneAsync(
                new CreateIndexModel<GameNotification>(
                    Builders<GameNotification>.IndexKeys.Ascending(n => n.ExpiresAt),
                    new CreateIndexOptions<GameNotification>
                    {
                        Name = "quest_mail_expiry",
                        ExpireAfter = TimeSpan.Zero,
                        PartialFilterExpression = Builders<GameNotification>.Filter.Eq(n => n.Type, QuestCycle.MailType),
                    }));
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Seed] Quest mail expiry index failed: {ex.Message}");
        }
    }

    private static async Task SeedRewardRulesAsync(IMongoDatabase database)
    {
        var col = database.GetCollection<RewardRule>("RewardRules");

        var storyChapterRewards = new (string ChapterId, int Gems, string Title, string Description)[]
        {
            ("0", 200,  "Chapter 0 Clear: First Steps",            "Complete Chapter 0 of the story mode."),
            ("1", 300,  "Chapter 1 Clear: The Iron Wall",          "Complete Chapter 1 of the story mode."),
            ("2", 400,  "Chapter 2 Clear: Long Reach in the Mire", "Complete Chapter 2 of the story mode."),
            ("3", 500,  "Chapter 3 Clear: The Forest Pact",        "Complete Chapter 3 of the story mode."),
            ("4", 1500, "Chapter 4 Clear: Throne of the Eclipse",  "Complete Chapter 4 of the story mode."),
        };

        if (await col.CountDocumentsAsync(_ => true) > 0)
        {
            // Ensure First-Clear StoryProgress reward rules for all Chapters (0..4) exist even on already-seeded DBs
            var existingRules = await col.Find(_ => true).ToListAsync();
            var existingStoryRules = existingRules.Where(r => r.ActionType == "StoryProgress").ToList();

            var missingRules = new List<RewardRule>();
            foreach (var (chId, gems, title, desc) in storyChapterRewards)
            {
                bool exists = existingStoryRules.Any(r =>
                    r.Conditions != null &&
                    r.Conditions.Any(c => c.Field == "chapterId" && c.Op == "==" && c.Value == chId));

                if (!exists)
                {
                    missingRules.Add(new RewardRule
                    {
                        Title = title,
                        Description = desc,
                        ActionType = "StoryProgress",
                        Conditions = [ new() { Field = "chapterId", Op = "==", Value = chId } ],
                        AccumulateField = null,
                        TargetCount = 1,
                        Reward = new() { Type = RewardType.Gems, DefinitionId = 0, Amount = gems },
                        IsActive = true,
                    });
                }
            }

            if (missingRules.Count > 0)
            {
                await col.InsertManyAsync(missingRules);
                Console.WriteLine($"[Seed] Added {missingRules.Count} missing StoryProgress First-Clear RewardRule(s).");
            }

            // Backfill Title & Description on existing rules if empty
            foreach (var r in existingRules.Where(r => string.IsNullOrWhiteSpace(r.Title)))
            {
                string? CondVal(string field) =>
                    r.Conditions?.FirstOrDefault(c => string.Equals(c.Field, field, StringComparison.OrdinalIgnoreCase))?.Value;

                (r.Title, r.Description) = r.ActionType switch
                {
                    "StoryProgress" => CondVal("chapterId") switch
                    {
                        "0" => ("Chapter 0 Clear: First Steps", "Complete Chapter 0 of the story mode."),
                        "1" => ("Chapter 1 Clear: The Iron Wall", "Complete Chapter 1 of the story mode."),
                        "2" => ("Chapter 2 Clear: Long Reach in the Mire", "Complete Chapter 2 of the story mode."),
                        "3" => ("Chapter 3 Clear: The Forest Pact", "Complete Chapter 3 of the story mode."),
                        "4" => ("Chapter 4 Clear: Throne of the Eclipse", "Complete Chapter 4 of the story mode."),
                        var ch => ($"Chapter {ch} Clear", $"Complete Chapter {ch} of the story mode.")
                    },
                    "MatchResult" when CondVal("unitsAlive") != null =>
                        ("Flawless Vanguard", $"Win {r.TargetCount} match with at least {CondVal("unitsAlive")} units surviving."),
                    "MatchResult" when r.TargetCount >= 10 =>
                        ("Grand Tactician", $"Win {r.TargetCount} matches."),
                    "MatchResult" =>
                        ("Tactical Victor", $"Win {r.TargetCount} matches."),
                    "GachaPull" when CondVal("rarestTier") == "3" =>
                        ("Chosen by Fate", "Pull a unit (Tier 3) from the gacha banner."),
                    "GachaPull" =>
                        ("Pact Summoner", $"Perform a total of {r.TargetCount} gacha pulls."),
                    "Purchase" =>
                        ("Royal Patron", $"Spend a total of {r.TargetCount} gems on top-up purchases."),
                    _ => (r.ActionType, string.Empty)
                };

                await col.ReplaceOneAsync(x => x.Id == r.Id, r);
            }
            return;
        }

        var initialRules = new List<RewardRule>
        {
            // MatchResult - simple bool condition, +1 per qualifying action
            new RewardRule
            {
                Title = "Tactical Victor",
                Description = "Win 3 matches.",
                ActionType = "MatchResult",
                Conditions = [ new() { Field = "won", Op = "==", Value = "true" } ],
                AccumulateField = null,
                TargetCount = 3,
                Reward = new() { Type = RewardType.Gems, DefinitionId = 0, Amount = 500 },
                IsActive = true,
            },

            // MatchResult - multi-condition (bool + numeric >=), grants a tier-2 weapon (exercises the
            // dedupe/compensation path in PlayerProfileService.ApplyReward if already owned)
            new RewardRule
            {
                Title = "Flawless Vanguard",
                Description = "Win 1 match with at least 3 units surviving.",
                ActionType = "MatchResult",
                Conditions =
                [
                    new() { Field = "won", Op = "==", Value = "true" },
                    new() { Field = "unitsAlive", Op = ">=", Value = "3" },
                ],
                AccumulateField = null,
                TargetCount = 1,
                Reward = new() { Type = RewardType.Weapon, DefinitionId = 7, Amount = 1 }, // Sharp Dagger
                IsActive = true,
            },

            // MatchResult - long-run counter that grants a Unit (exercises RewardType.Unit + ClassId)
            new RewardRule
            {
                Title = "Grand Tactician",
                Description = "Win 10 matches.",
                ActionType = "MatchResult",
                Conditions = [ new() { Field = "won", Op = "==", Value = "true" } ],
                AccumulateField = null,
                TargetCount = 10,
                Reward = new() { Type = RewardType.Unit, DefinitionId = 6, ClassId = 6, Amount = 1 }, // Druid
                IsActive = true,
            },

            // GachaPull - accumulates the actual pull count per action instead of counting actions
            new RewardRule
            {
                Title = "Pact Summoner",
                Description = "Perform a total of 5 gacha pulls.",
                ActionType = "GachaPull",
                Conditions = [],
                AccumulateField = "pullCount",
                TargetCount = 5,
                Reward = new() { Type = RewardType.Gems, DefinitionId = 0, Amount = 300 },
                IsActive = true,
            },

            // GachaPull - string condition on rarestTier
            new RewardRule
            {
                Title = "Chosen by Fate",
                Description = "Pull a unit (Tier 3) from the gacha banner.",
                ActionType = "GachaPull",
                Conditions = [ new() { Field = "rarestTier", Op = "==", Value = "3" } ],
                AccumulateField = null,
                TargetCount = 1,
                Reward = new() { Type = RewardType.Gems, DefinitionId = 0, Amount = 1000 },
                IsActive = true,
            },

            // Purchase - accumulates gems spent across purchases
            new RewardRule
            {
                Title = "Royal Patron",
                Description = "Spend a total of 1000 gems on top-up purchases.",
                ActionType = "Purchase",
                Conditions = [],
                AccumulateField = "gemsAmount",
                TargetCount = 1000,
                Reward = new() { Type = RewardType.Trinket, DefinitionId = 5, Amount = 1 }, // Steel Heels
                IsActive = true,
            },
        };

        foreach (var (chId, gems, title, desc) in storyChapterRewards)
        {
            initialRules.Add(new RewardRule
            {
                Title = title,
                Description = desc,
                ActionType = "StoryProgress",
                Conditions = [ new() { Field = "chapterId", Op = "==", Value = chId } ],
                AccumulateField = null,
                TargetCount = 1,
                Reward = new() { Type = RewardType.Gems, DefinitionId = 0, Amount = gems },
                IsActive = true,
            });
        }

        await col.InsertManyAsync(initialRules);
        Console.WriteLine("[Seed] RewardRules seeded.");
    }
}
