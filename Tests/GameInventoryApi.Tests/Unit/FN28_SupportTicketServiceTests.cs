using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;

namespace GameInventoryApi.Tests.Unit;

/// <summary>
/// FN-28: SupportTicketService (F-17; UC-08)
/// Tests ticket code creation, category fallback, admin status transitions, and CSAT 1..5 rating rules.
/// </summary>
public class FN28_SupportTicketServiceTests
{
    private static (SupportTicketService Service, InMemoryMongoRepository<SupportTicket> Repo) CreateSut()
    {
        var repo = new InMemoryMongoRepository<SupportTicket>();
        return (new SupportTicketService(repo), repo);
    }

    [Fact] // UTCID01 [N] -> TC-192
    public async Task UTCID01_CreateTicket_ValidBugCategory_CreatesOpenTicketWithPKTCode()
    {
        var (svc, _) = CreateSut();

        var ticket = await svc.CreateTicketAsync(new CreateSupportTicketInput(
            "p1", "HeroOne", "bug", "Combat", "Skill freeze", "Freeze on turn 5", "match-1", "0.911", ""));

        Assert.Equal(SupportTicketStatus.Open, ticket.Status);
        Assert.Equal(SupportTicketCategory.Bug, ticket.Category);
        Assert.StartsWith("PKT-", ticket.TicketCode);
    }

    [Fact] // UTCID02 [A]
    public async Task UTCID02_CreateTicket_UnknownCategoryAndBlankName_DefaultsToFeedbackAndWanderer()
    {
        var (svc, _) = CreateSut();

        var ticket = await svc.CreateTicketAsync(new CreateSupportTicketInput(
            "p1", "   ", "UNKNOWN_CAT", "", "Question", "Need help", "", "0.911", ""));

        Assert.Equal(SupportTicketCategory.Feedback, ticket.Category);
        Assert.Equal("Wanderer", ticket.PlayerName);
    }

    [Fact] // UTCID03 [N]
    public async Task UTCID03_UpdateTicketByAdmin_OpenToWaitingRating_SetsResolvedAtAndResponse()
    {
        var (svc, _) = CreateSut();
        var created = await svc.CreateTicketAsync(new CreateSupportTicketInput("p1", "Hero", "PAYMENT", "", "TopUp", "Delayed", "", "", ""));

        var (updated, err) = await svc.UpdateTicketByAdminAsync(created.Id, SupportTicketStatus.WaitingRating, "Synced gems.", "tech_support");

        Assert.Null(err);
        Assert.Equal(SupportTicketStatus.WaitingRating, updated!.Status);
        Assert.Equal("Synced gems.", updated.AdminResponse);
        Assert.NotNull(updated.ResolvedAt);
    }

    [Fact] // UTCID04 [A]
    public async Task UTCID04_UpdateTicketByAdmin_InvalidStatus_ReturnsError()
    {
        var (svc, _) = CreateSut();
        var created = await svc.CreateTicketAsync(new CreateSupportTicketInput("p1", "Hero", "BUG", "", "Crash", "Desc", "", "", ""));

        var (updated, err) = await svc.UpdateTicketByAdminAsync(created.Id, "DELETED_FOREVER", null, "admin");

        Assert.Null(updated);
        Assert.Equal("Invalid ticket status.", err);
    }

    [Fact] // UTCID05 [B] -> TC-193
    public async Task UTCID05_RateTicket_BoundaryRatings1And5WhenWaitingRating_SucceedsAndMarksResolved()
    {
        var (svc, _) = CreateSut();
        var t1 = await svc.CreateTicketAsync(new CreateSupportTicketInput("p1", "Hero", "BUG", "", "Bug1", "Desc", "", "", ""));
        var t2 = await svc.CreateTicketAsync(new CreateSupportTicketInput("p1", "Hero", "BUG", "", "Bug2", "Desc", "", "", ""));
        await svc.UpdateTicketByAdminAsync(t1.Id, SupportTicketStatus.WaitingRating, "Fixed", "staff");
        await svc.UpdateTicketByAdminAsync(t2.Id, SupportTicketStatus.WaitingRating, "Fixed", "staff");

        var (r1, e1) = await svc.RateTicketAsync(t1.Id, "p1", 1, "Slow");
        var (r5, e5) = await svc.RateTicketAsync(t2.Id, "p1", 5, "Fast!");

        Assert.Null(e1);
        Assert.Null(e5);
        Assert.Equal(1, r1!.Rating);
        Assert.Equal(5, r5!.Rating);
        Assert.Equal(SupportTicketStatus.Resolved, r5.Status);
    }

    [Fact] // UTCID06 [A] -> TC-194
    public async Task UTCID06_RateTicket_OutOfRangeRating0Or6_Rejected()
    {
        var (svc, _) = CreateSut();

        var (r0, e0) = await svc.RateTicketAsync("any-id", "p1", 0, "");
        var (r6, e6) = await svc.RateTicketAsync("any-id", "p1", 6, "");

        Assert.Null(r0);
        Assert.Null(r6);
        Assert.Equal("Rating must be between 1 and 5.", e0);
        Assert.Equal("Rating must be between 1 and 5.", e6);
    }

    [Fact] // UTCID07 [A]
    public async Task UTCID07_RateTicket_WhileStillOpen_RejectedUntilProcessed()
    {
        var (svc, _) = CreateSut();
        var created = await svc.CreateTicketAsync(new CreateSupportTicketInput("p1", "Hero", "BUG", "", "Bug", "Desc", "", "", ""));

        var (rated, err) = await svc.RateTicketAsync(created.Id, "p1", 5, "Premature");

        Assert.Null(rated);
        Assert.Contains("completed processing", err!);
    }

    [Fact] // UTCID08 [A]
    public async Task UTCID08_RateTicket_ByDifferentPlayerId_Rejected()
    {
        var (svc, _) = CreateSut();
        var created = await svc.CreateTicketAsync(new CreateSupportTicketInput("p1", "Hero", "BUG", "", "Bug", "Desc", "", "", ""));
        await svc.UpdateTicketByAdminAsync(created.Id, SupportTicketStatus.WaitingRating, "Done", "staff");

        var (rated, err) = await svc.RateTicketAsync(created.Id, "other-player", 5, "Hijack");

        Assert.Null(rated);
        Assert.Contains("not allowed", err!);
    }
}
