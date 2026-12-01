namespace GameInventoryApi.Models;

public static class PlayerLevelProgression
{
    public const int MinLevel = 1;
    public const int MaxLevel = 50;
    public const int BaseExpPerLevel = 100;
    public const int ExpGrowthPerLevel = 25;

    /// <summary>
    /// Returns the EXP needed to advance from <paramref name="level"/> to <c>level + 1</c>,
    /// or 0 when already at <see cref="MaxLevel"/>.
    /// Formula: 100 + (level - 1) * 25 (Lv1->2: 100, Lv2->3: 125, ..., Lv49->50: 1300).
    /// </summary>
    public static int GetRequiredExpForNextLevel(int level)
    {
        if (level >= MaxLevel)
            return 0;

        int clampedLevel = Math.Clamp(level, MinLevel, MaxLevel - 1);
        return BaseExpPerLevel + (clampedLevel - 1) * ExpGrowthPerLevel;
    }

    /// <summary>
    /// Calculates EXP earned from completing a Random ("pvp") match based on outcome and combat performance.
    /// </summary>
    public static int CalculateRandomMatchExp(
        bool isWinner,
        bool isDraw,
        bool playerForfeited,
        bool isForfeitMatch,
        int unitsDefeated,
        int unitsAlive,
        int totalInstants)
    {
        unitsDefeated = Math.Max(0, unitsDefeated);
        unitsAlive = Math.Max(0, unitsAlive);
        totalInstants = Math.Max(0, totalInstants);

        // Prevent instant-surrender EXP farming
        if (playerForfeited)
        {
            if (totalInstants < 3 && unitsDefeated == 0)
                return 0;

            return Math.Clamp(5 + (unitsDefeated * 2), 5, 15);
        }

        if (isDraw)
        {
            return Math.Clamp(25 + (unitsDefeated * 2) + unitsAlive, 25, 45);
        }

        if (isWinner)
        {
            int killBonus = unitsDefeated * 3;
            int survivalBonus = (!isForfeitMatch || unitsDefeated > 0 || totalInstants >= 3)
                ? unitsAlive * 2
                : 0;
            return Math.Clamp(40 + killBonus + survivalBonus, 40, 70);
        }

        // Standard loss (fought until defeated without self-forfeiting)
        return Math.Clamp(15 + (unitsDefeated * 3), 15, 35);
    }

    /// <summary>
    /// Adds EXP to <paramref name="profile"/>, rolling over levels up to <see cref="MaxLevel"/>.
    /// </summary>
    public static (int ExpAdded, int OldLevel, int NewLevel, int CurrentExp) ApplyExperience(
        PlayerProfile profile,
        int expAmount)
    {
        profile.Level = Math.Clamp(profile.Level, MinLevel, MaxLevel);
        profile.Experience = Math.Max(0, profile.Experience);
        int oldLevel = profile.Level;

        if (profile.Level >= MaxLevel)
        {
            profile.Level = MaxLevel;
            profile.Experience = 0;
            return (0, oldLevel, MaxLevel, 0);
        }

        int added = Math.Max(0, expAmount);
        profile.Experience += added;

        while (profile.Level < MaxLevel)
        {
            int required = GetRequiredExpForNextLevel(profile.Level);
            if (required <= 0 || profile.Experience < required)
                break;

            profile.Experience -= required;
            profile.Level++;
        }

        if (profile.Level >= MaxLevel)
        {
            profile.Level = MaxLevel;
            profile.Experience = 0;
        }

        return (added, oldLevel, profile.Level, profile.Experience);
    }
}
