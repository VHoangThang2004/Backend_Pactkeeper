using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;

namespace GameInventoryApi.Services;

public class GachaService(
    IGachaBannerService bannerService,
    IPlayerProfileService profileService,
    IMongoRepository<GachaResult> gachaResultRepository,
    IActionService actionService) : IGachaService
{
    private static int PullCount(PullType pullType) => pullType switch
    {
        PullType.Single => 1,
        PullType.Five   => 5,
        PullType.Ten    => 10,
        _ => 1
    };

    /// <summary>
    /// Executes a gacha pull (Single, Five, or Ten) for a player on a banner:
    /// validates banner window/pull option/gems, runs either the deterministic onboarding pull
    /// or weighted RNG with hard pity + "missed the featured unit, get it next", applies rewards/duplicates,
    /// and persists the updated profile, GachaResult history, and action telemetry.
    /// </summary>
    public async Task<(GachaPullResponseDto? Response, string? Error)> PullAsync(
        string playerId, string bannerId, PullType pullType)
    {
        // Step 1: Validate banner availability, active date window, and configured reward pool
        var banner = await bannerService.GetByIdAsync(bannerId);
        if (banner == null || !banner.IsActive)
            return (null, "Banner not found or inactive.");

        var now = DateTime.UtcNow;
        if (banner.StartDate.HasValue && banner.StartDate > now)
            return (null, "Banner has not started yet.");
        if (banner.ExpiryDate.HasValue && banner.ExpiryDate <= now)
            return (null, "Banner has expired.");
        if (banner.Items.Count == 0)
            return (null, "Banner has no items configured.");

        // Step 2: Validate requested pull option (Single / Five / Ten) and load player profile
        var option = banner.PullOptions.FirstOrDefault(o => o.PullType == pullType);
        if (option == null)
            return (null, $"Pull type '{pullType}' is not available on this banner.");

        var profile = await profileService.GetByFilterAsync(p => p.PlayerId == playerId);
        if (profile == null)
            return (null, "Player profile not found.");

        // Tutorial onboarding gate: players in "NeedGacha" must perform a 10x summon
        bool isTutorialFixedPull = profile.OnboardingStage == "NeedGacha";
        if (isTutorialFixedPull && pullType != PullType.Ten)
            return (null, "Please perform a 10x Summon to complete the tutorial.");

        // Step 3: Verify gem balance and deduct pull cost upfront before rolling
        if (profile.Gems < option.Price)
            return (null, $"Not enough gems. Required: {option.Price}, have: {profile.Gems}.");

        profile.Gems -= option.Price;

        // Initialize per-banner pity tracking if this is the player's first pull on the banner
        profile.GachaPityByBanner ??= new Dictionary<string, GachaPityState>();
        if (!profile.GachaPityByBanner.TryGetValue(bannerId, out var pityState))
        {
            pityState = new GachaPityState();
            profile.GachaPityByBanner[bannerId] = pityState;
        }

        var results = new List<GachaPullResultItemDto>();
        var itemsWon = new List<GachaResultItem>();
        int rarestTier = 0;

        if (isTutorialFixedPull)
        {
            // Branch A — Tutorial Fixed Pull:
            // Deterministic 10-item onboarding pull using valid SeedData IDs:
            // 1 new Tier-3 Unit (Druid), 6 Tier-2 class Weapons (+stats for all 6 classes including Druid),
            // and 3 Tier-2 Trinkets (+stats).
            var fixedTutorialRewards = new (Reward Reward, int Tier)[]
            {
                (new Reward { Type = RewardType.Unit,    DefinitionId = 6,  ClassId = 6, Amount = 1 }, 3), // Druid
                (new Reward { Type = RewardType.Weapon,  DefinitionId = 7,  Amount = 1 }, 2), // Sharp Dagger (Assassin +5 Spd)
                (new Reward { Type = RewardType.Weapon,  DefinitionId = 8,  Amount = 1 }, 2), // Kite Shield (Tank +1 HP)
                (new Reward { Type = RewardType.Weapon,  DefinitionId = 9,  Amount = 1 }, 2), // War Axe (Warrior +1 HP)
                (new Reward { Type = RewardType.Weapon,  DefinitionId = 10, Amount = 1 }, 2), // Compound Bow (Archer +5 Spd)
                (new Reward { Type = RewardType.Weapon,  DefinitionId = 11, Amount = 1 }, 2), // Sacred Tome (Physician +1 SP)
                (new Reward { Type = RewardType.Weapon,  DefinitionId = 12, Amount = 1 }, 2), // Ancient Staff (Druid +1 HP)
                (new Reward { Type = RewardType.Trinket, DefinitionId = 5,  Amount = 1 }, 2), // Steel Heels (+5 Spd)
                (new Reward { Type = RewardType.Trinket, DefinitionId = 6,  Amount = 1 }, 2), // Jeweled Monocle (+1 SP)
                (new Reward { Type = RewardType.Trinket, DefinitionId = 7,  Amount = 1 }, 2), // Iron Boots (+1 HP)
            };

            foreach (var (reward, tier) in fixedTutorialRewards)
            {
                var (isDuplicate, compensationGems) = PlayerProfileService.ApplyReward(profile, reward, tier);
                results.Add(new GachaPullResultItemDto(
                    new RewardDto(reward.Type, reward.DefinitionId, reward.ClassId, reward.Amount),
                    isDuplicate,
                    compensationGems));
                itemsWon.Add(new GachaResultItem
                {
                    Reward = reward,
                    RewardTier = tier,
                    IsDuplicate = isDuplicate,
                    CompensationGems = compensationGems
                });
                if (tier > rarestTier) rarestTier = tier;
            }

            pityState.PullsSinceRare = 0;
            profile.OnboardingStage = "NeedUnitConfig";
            profile.TutorialGachaGemsGranted = true;
        }
        else
        {
            // Branch B — Standard Weighted Draw with hard pity; after an off-banner unit the next unit is a featured one
            int totalWeight = banner.Items.Sum(i => Math.Max(0, i.Weight));
            if (totalWeight <= 0)
            {
                return (null, "Banner reward pool weights must total more than 0.");
            }

            // High-tier items (featured or Tier >= 3) reset the pity counter
            var highTierItems = banner.Items.Where(i => i.IsFeatured || i.RewardTier >= 3).ToList();
            if (highTierItems.Count == 0)
            {
                int maxTier = banner.Items.Max(i => i.RewardTier);
                highTierItems = banner.Items.Where(i => i.RewardTier == maxTier).ToList();
            }
            var featuredItems = banner.Items.Where(i => i.IsFeatured).ToList();

            for (int i = 0; i < PullCount(pullType); i++)
            {
                pityState.PullsSinceRare++;

                bool pityTriggered = banner.PityThreshold is int threshold
                    && threshold > 0
                    && pityState.PullsSinceRare >= threshold;

                // Pity only forces a unit; which one follows the banner's own odds, so it is never worse than a lucky pull
                var item = DrawWeightedItem(pityTriggered ? highTierItems : banner.Items);
                if (highTierItems.Contains(item))
                {
                    // The last unit was not the featured one: this one is, however it was pulled
                    if (pityState.GuaranteedFeatured && featuredItems.Count > 0)
                        item = DrawWeightedItem(featuredItems);
                    pityState.GuaranteedFeatured = featuredItems.Count > 0 && !item.IsFeatured;
                    pityState.PullsSinceRare = 0;
                }

                // Mutate profile in place (grants item/unit or awards duplicate compensation gems)
                var (isDuplicate, compensationGems) = PlayerProfileService.ApplyReward(profile, item.Reward, item.RewardTier);
                results.Add(new GachaPullResultItemDto(
                    new RewardDto(item.Reward.Type, item.Reward.DefinitionId, item.Reward.ClassId, item.Reward.Amount),
                    isDuplicate,
                    compensationGems));
                itemsWon.Add(new GachaResultItem
                {
                    Reward = item.Reward,
                    RewardTier = item.RewardTier,
                    IsDuplicate = isDuplicate,
                    CompensationGems = compensationGems
                });
                if (item.RewardTier > rarestTier) rarestTier = item.RewardTier;
            }
        }

        // Step 4: Persist updated profile (gems, inventory, pity state), pull history, and telemetry
        await profileService.UpdateAsync(profile.Id, profile);

        var gachaResult = new GachaResult
        {
            PlayerId = playerId,
            BannerId = bannerId,
            BannerName = banner.Name,
            PullType = pullType,
            GemsSpent = option.Price,
            ItemsWon = itemsWon,
            Timestamp = DateTime.UtcNow,
        };
        await gachaResultRepository.CreateAsync(gachaResult);

        await actionService.LogActionAsync(playerId, "GachaPull", gachaResult.Id, new Dictionary<string, object>
        {
            ["bannerId"] = bannerId,
            ["pullCount"] = PullCount(pullType),
            ["rarestTier"] = rarestTier.ToString(),
        });

        Console.WriteLine($"[Gacha] {playerId} pulled {PullCount(pullType)}x on '{banner.Name}', spent {option.Price} gems, remaining {profile.Gems}");

        return (new GachaPullResponseDto(results, option.Price, profile.Gems, pityState.PullsSinceRare, pityState.GuaranteedFeatured), null);
    }

    public async Task<GachaHistoryResponseDto> GetHistoryAsync(
        string playerId, string? bannerId = null, int page = 1, int pageSize = 20)
    {
        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = 20;
        if (pageSize > 100) pageSize = 100;

        var allResults = string.IsNullOrEmpty(bannerId)
            ? await gachaResultRepository.GetAllByFilterAsync(r => r.PlayerId == playerId)
            : await gachaResultRepository.GetAllByFilterAsync(r => r.PlayerId == playerId && r.BannerId == bannerId);

        var sorted = allResults.OrderByDescending(r => r.Timestamp).ToList();
        int totalCount = sorted.Count;
        int totalPages = totalCount == 0 ? 0 : (int)Math.Ceiling((double)totalCount / pageSize);

        var rawPage = sorted
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        var bannerNameCache = new Dictionary<string, string>(StringComparer.Ordinal);
        var paged = new List<GachaHistoryEntryDto>(rawPage.Count);

        foreach (var r in rawPage)
        {
            string resolvedBannerName = r.BannerName;
            if (string.IsNullOrWhiteSpace(resolvedBannerName) && !string.IsNullOrWhiteSpace(r.BannerId))
            {
                if (!bannerNameCache.TryGetValue(r.BannerId, out resolvedBannerName!))
                {
                    var b = await bannerService.GetByIdAsync(r.BannerId);
                    resolvedBannerName = b?.Name ?? string.Empty;
                    bannerNameCache[r.BannerId] = resolvedBannerName;
                }
            }

            var mappedItems = (r.ItemsWon ?? [])
                .Where(i => i?.Reward != null)
                .Select(i => new GachaPullResultItemDto(
                    new RewardDto(i.Reward.Type, i.Reward.DefinitionId, i.Reward.ClassId, i.Reward.Amount),
                    i.IsDuplicate,
                    i.CompensationGems))
                .ToList();

            paged.Add(new GachaHistoryEntryDto(
                r.Id,
                r.BannerId,
                resolvedBannerName ?? string.Empty,
                r.PullType,
                r.GemsSpent,
                mappedItems,
                r.Timestamp
            ));
        }

        return new GachaHistoryResponseDto(paged, totalCount, page, pageSize, totalPages);
    }

    private static BannerItem DrawWeightedItem(IReadOnlyList<BannerItem> items)
    {
        int totalWeight = items.Sum(i => Math.Max(0, i.Weight));
        if (totalWeight <= 0)
        {
            return items[Random.Shared.Next(0, items.Count)];
        }

        int roll = Random.Shared.Next(0, totalWeight);
        int cumulative = 0;
        foreach (var item in items)
        {
            cumulative += Math.Max(0, item.Weight);
            if (roll < cumulative) return item;
        }
        return items[^1];
    }
}

