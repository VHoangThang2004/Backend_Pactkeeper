using GameInventoryApi.DTOs;
using GameInventoryApi.Models;
using GameInventoryApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GameInventoryApi.Controllers;

[ApiController]
[Route("api/rewardrule")]
[Authorize]
public class RewardRuleController : ControllerBase
{
    private readonly IRewardRuleService _service;
    private readonly IRewardProgressService _progressService;

    public RewardRuleController(IRewardRuleService service, IRewardProgressService progressService)
    {
        _service = service;
        _progressService = progressService;
    }

    // GET /api/rewardrule/stats — per-rule progress/claim funnel stats for operations dashboard
    [HttpGet("stats")]
    [RequirePermission("rewards.view", "rewards.manage")]
    public async Task<ActionResult<List<RewardRuleStatsDto>>> GetStats()
    {
        var rules = await _service.GetAllAsync();
        var allProgress = await _progressService.GetAllAsync();

        var grouped = allProgress
            .GroupBy(p => p.RuleId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var stats = rules.Select(rule =>
        {
            grouped.TryGetValue(rule.Id, out var list);
            list ??= [];
            int total = list.Count;
            int inProgress = list.Count(p => !p.IsCompleted);
            int completed = list.Count(p => p.IsCompleted);
            int claimed = list.Count(p => p.IsReceived);
            int readyToClaim = list.Count(p => p.IsCompleted && !p.IsReceived);

            return new RewardRuleStatsDto(
                rule.Id,
                total,
                inProgress,
                completed,
                readyToClaim,
                claimed
            );
        }).ToList();

        return Ok(stats);
    }

    // GET /api/rewardrule/active — any authenticated user; the player-facing mission list
    [HttpGet("active")]
    public async Task<ActionResult<List<RewardRuleDto>>> GetActive()
    {
        var rules = await _service.GetActiveAsync();
        return Ok(rules.Select(ToDto).ToList());
    }

    // GET /api/rewardrule — all rules including inactive, admin only
    [HttpGet]
    [RequirePermission("rewards.view", "rewards.manage")]
    public async Task<ActionResult<List<RewardRuleDto>>> GetAll()
    {
        var rules = await _service.GetAllAsync();
        return Ok(rules.Select(ToDto).ToList());
    }

    // GET /api/rewardrule/{id} — admin only
    [HttpGet("{id}")]
    [RequirePermission("rewards.view", "rewards.manage")]
    public async Task<ActionResult<RewardRuleDto>> GetById(string id)
    {
        var rule = await _service.GetByIdAsync(id);
        if (rule == null) return NotFound();
        return Ok(ToDto(rule));
    }

    // POST /api/rewardrule — admin only; rules start active
    [HttpPost]
    [RequirePermission("rewards.manage")]
    public async Task<ActionResult<RewardRuleDto>> Create([FromBody] CreateRewardRuleDto dto)
    {
        var period = dto.ResetPeriod ?? PurchaseLimitReset.Lifetime;
        if (PeriodError(period, dto.ActionType, dto.Reward) is { } error) return BadRequest(new { message = error });

        var rule = new RewardRule
        {
            Title = dto.Title ?? string.Empty,
            Description = dto.Description ?? string.Empty,
            ActionType = dto.ActionType,
            Conditions = dto.Conditions.Select(MapCondition).ToList(),
            AccumulateField = dto.AccumulateField,
            TargetCount = dto.TargetCount,
            Reward = MapReward(dto.Reward),
            IsActive = true,
            ResetPeriod = period,
        };
        var created = await _service.CreateAsync(rule);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, ToDto(created));
    }

    // PUT /api/rewardrule/{id} — admin only; does not change IsActive
    [HttpPut("{id}")]
    [RequirePermission("rewards.manage")]
    public async Task<IActionResult> Update(string id, [FromBody] UpdateRewardRuleDto dto)
    {
        var existing = await _service.GetByIdAsync(id);
        if (existing == null) return NotFound();

        var period = dto.ResetPeriod ?? existing.ResetPeriod; // older admin panels do not send it
        if (PeriodError(period, dto.ActionType, dto.Reward) is { } error) return BadRequest(new { message = error });
        existing.ResetPeriod = period;

        if (!string.IsNullOrWhiteSpace(dto.Title))
            existing.Title = dto.Title.Trim();
        if (dto.Description != null)
            existing.Description = dto.Description.Trim();
        existing.ActionType = dto.ActionType;
        existing.Conditions = dto.Conditions.Select(MapCondition).ToList();
        existing.AccumulateField = dto.AccumulateField;
        existing.TargetCount = dto.TargetCount;
        existing.Reward = MapReward(dto.Reward);

        await _service.UpdateAsync(id, existing);
        return NoContent();
    }

    // PATCH /api/rewardrule/{id}/activate — admin only
    [HttpPatch("{id}/activate")]
    [RequirePermission("rewards.manage")]
    public async Task<IActionResult> Activate(string id)
    {
        var rule = await _service.GetByIdAsync(id);
        if (rule == null) return NotFound();
        await _service.SetActiveAsync(id, true);
        return NoContent();
    }

    // PATCH /api/rewardrule/{id}/deactivate — admin only
    [HttpPatch("{id}/deactivate")]
    [RequirePermission("rewards.manage")]
    public async Task<IActionResult> Deactivate(string id)
    {
        var rule = await _service.GetByIdAsync(id);
        if (rule == null) return NotFound();
        await _service.SetActiveAsync(id, false);
        return NoContent();
    }

    private static RewardCondition MapCondition(RewardConditionDto c) => new()
    {
        Field = c.Field,
        Op = c.Op,
        Value = c.Value,
    };

    private static Reward MapReward(RewardDto r) => new()
    {
        Type = r.Type,
        DefinitionId = r.DefinitionId,
        ClassId = r.ClassId,
        Amount = r.Amount,
    };

    private static RewardRuleDto ToDto(RewardRule r) => new(
        r.Id,
        r.ActionType,
        r.Conditions.Select(c => new RewardConditionDto(c.Field, c.Op, c.Value)).ToList(),
        r.AccumulateField,
        r.TargetCount,
        new RewardDto(r.Reward.Type, r.Reward.DefinitionId, r.Reward.ClassId, r.Reward.Amount),
        r.IsActive,
        !string.IsNullOrWhiteSpace(r.Title) ? r.Title : BuildFallbackTitle(r),
        r.Description ?? string.Empty,
        r.ResetPeriod,
        QuestCycle.SecondsUntilReset(r.ResetPeriod, DateTime.UtcNow)
    );

    // Unclaimed rewards of an old day go out by mail, and mails only carry gems. Finished chapters stay
    // finished, so a repeating story quest would pay every day for nothing.
    private static string? PeriodError(PurchaseLimitReset period, string actionType, RewardDto reward) =>
        period == PurchaseLimitReset.Lifetime ? null
        : reward.Type != RewardType.Gems ? "Daily and weekly quests can only give gems."
        : actionType == "StoryProgress" ? "Story quests cannot be daily or weekly."
        : null;

    private static string BuildFallbackTitle(RewardRule r)
    {
        string? CondVal(string field) =>
            r.Conditions?.FirstOrDefault(c => string.Equals(c.Field, field, StringComparison.OrdinalIgnoreCase))?.Value;

        return r.ActionType switch
        {
            "StoryProgress" => CondVal("chapterId") switch
            {
                "0" => "Chapter 0 Clear: First Steps",
                "1" => "Chapter 1 Clear: The Iron Wall",
                "2" => "Chapter 2 Clear: Long Reach in the Mire",
                "3" => "Chapter 3 Clear: The Forest Pact",
                "4" => "Chapter 4 Clear: Throne of the Eclipse",
                var ch when !string.IsNullOrEmpty(ch) => $"Chapter {ch} Clear",
                _ => "Story Milestone"
            },
            "MatchResult" when CondVal("unitsAlive") != null => "Flawless Vanguard",
            "MatchResult" when r.TargetCount >= 10 => "Grand Tactician",
            "MatchResult" => "Tactical Victor",
            "GachaPull" when CondVal("rarestTier") == "3" => "Chosen by Fate",
            "GachaPull" => "Pact Summoner",
            "Purchase" => "Royal Patron",
            _ => r.ActionType
        };
    }
}
