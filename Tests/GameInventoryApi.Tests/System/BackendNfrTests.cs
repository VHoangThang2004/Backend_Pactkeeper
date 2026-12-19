using System.Diagnostics;
using System.Net;
using GameInventoryApi.Models;
using GameInventoryApi.Tests.Infrastructure;
using MongoDB.Bson;

namespace GameInventoryApi.Tests.SystemTests;

/// <summary>
/// Backend Non-Functional Requirement tests (NFR-02 Security, NFR-03 Performance, NFR-04 Reliability/Idempotency).
/// </summary>
public class BackendNfrTests
{
    [Fact] // TC-206 [System | NFR-02 | Security: Multi-Role RBAC & Authentication Matrix]
    public async Task TC206_NFR02_SecurityRbacMatrix_BlocksAnonymousWith401AndUnauthorizedRolesWith403()
    {
        using var host = new BackendTestServerFactory();
        var (player, _) = host.SeedPlayer("nfr_sec_player");
        var admin = host.SeedStaff("nfr_sec_admin", "Admin");
        var mod = host.SeedStaff("nfr_sec_mod", "Moderator");
        var tech = host.SeedStaff("nfr_sec_tech", "Technical Support");

        using var playerClient = host.CreateAuthenticatedClient(player.Id, player.Username, "Player");
        using var adminClient = host.CreateAuthenticatedClient(admin.Id, admin.Username, "Admin");
        using var modClient = host.CreateAuthenticatedClient(mod.Id, mod.Username, "Moderator");
        using var techClient = host.CreateAuthenticatedClient(tech.Id, tech.Username, "Technical Support");

        string[] adminEndpoints =
        [
            "/api/admin/accounts",
            "/api/admin/roles",
            "/api/admin/system-config",
            "/api/Payment/admin/orders",
            "/api/Analytics/balance",
            "/api/support/tickets/admin",
            "/api/shop/admin"
        ];

        foreach (var path in adminEndpoints)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await host.Client.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await playerClient.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync(path)).StatusCode);
        }

        // Moderator cannot access Admin governance, TechOps system-config, or Payment orders
        Assert.Equal(HttpStatusCode.Forbidden, (await modClient.GetAsync("/api/admin/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await modClient.GetAsync("/api/admin/system-config")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await modClient.GetAsync("/api/Payment/admin/orders")).StatusCode);

        // Technical Support cannot access Admin governance or Moderator balance/events
        Assert.Equal(HttpStatusCode.Forbidden, (await techClient.GetAsync("/api/admin/accounts")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await techClient.GetAsync("/api/Analytics/balance")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await techClient.GetAsync("/api/events/admin")).StatusCode);
    }

    [Fact] // TC-207 [System | NFR-03 | Performance: API P95 Latency < 1000ms]
    public async Task TC207_NFR03_Performance_30RequestsInProcessAchieveP95WellBelowThreshold()
    {
        using var host = new BackendTestServerFactory();
        var (player, _) = host.SeedPlayer("nfr_perf_player", rating: 300);
        using var client = host.CreateAuthenticatedClient(player.Id, player.Username, "Player");

        var latenciesMs = new List<double>(30);
        for (int i = 0; i < 30; i++)
        {
            var sw = Stopwatch.StartNew();
            var res = await client.GetAsync("/api/Ranking/leaderboard");
            sw.Stop();
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            latenciesMs.Add(sw.Elapsed.TotalMilliseconds);
        }

        latenciesMs.Sort();
        double p95 = latenciesMs[(int)Math.Ceiling(0.95 * latenciesMs.Count) - 1];
        Assert.True(p95 < 1000.0, $"Expected p95 < 1000ms, got {p95:F2}ms");
    }

    [Fact] // TC-208 [System | NFR-04 | Reliability: Payment & Event Idempotency]
    public async Task TC208_NFR04_ReliabilityIdempotency_RepeatedSyncAndEventClaimCreditStrictlyOnce()
    {
        using var host = new BackendTestServerFactory();
        var (player, _) = host.SeedPlayer("nfr_idem_player", gems: 0);
        await host.PurchaseOrders.CreateAsync(new PurchaseOrder
        {
            OrderCode = 999001,
            PlayerId = player.Id,
            TopUpPackId = ObjectId.GenerateNewId().ToString(),
            GemsAmount = 500,
            Amount = 99000,
            Status = PurchaseOrderStatus.Pending
        });

        using var client = host.CreateAuthenticatedClient(player.Id, player.Username, "Player");

        // Call sync 3 times in a row for the same order -> gems (500 base + 500 X2 first top-up = 1000) credited ONCE
        int? gemsAfterFirstSync = null;
        for (int i = 0; i < 3; i++)
        {
            var res = await client.PostAsync("/api/Payment/sync/999001?status=PAID", null);
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            var currentGems = (await host.Profiles.GetByFilterAsync(p => p.PlayerId == player.Id))!.Gems;
            if (i == 0) gemsAfterFirstSync = currentGems;
            else Assert.Equal(gemsAfterFirstSync, currentGems);
        }

        Assert.Equal(1000, gemsAfterFirstSync);

        // Call Login7 Day 1 claim twice -> second must fail (400) and gems must not increase
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/events/login7/claim/1", null)).StatusCode);
        var gemsAfterDay1 = (await host.Profiles.GetByFilterAsync(p => p.PlayerId == player.Id))!.Gems;

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/events/login7/claim/1", null)).StatusCode);
        var gemsAfterRetry = (await host.Profiles.GetByFilterAsync(p => p.PlayerId == player.Id))!.Gems;
        Assert.Equal(gemsAfterDay1, gemsAfterRetry);
    }
}
