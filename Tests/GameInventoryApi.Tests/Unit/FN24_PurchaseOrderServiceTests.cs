using GameInventoryApi.Models;
using GameInventoryApi.Services;
using GameInventoryApi.Tests.Infrastructure;

namespace GameInventoryApi.Tests.Unit;

/// <summary>
/// FN-24: PurchaseOrderService (F-14; BR-24, BR-25)
/// Tests order snapshot creation, idempotent Pending -> Confirmed guard, and Pending -> Cancelled guard.
/// </summary>
public class FN24_PurchaseOrderServiceTests
{
    private static TopUpPack SamplePack() => new()
    {
        Id = "pack-starter",
        Name = "Starter Gems",
        GemsAmount = 300,
        PriceVnd = 49000,
        IsAvailable = true
    };

    [Fact] // UTCID01 [N] -> TC-168
    public async Task UTCID01_CreateOrder_ValidPack_PersistsPendingSnapshot()
    {
        var repo = new InMemoryMongoRepository<PurchaseOrder>();
        var svc = new PurchaseOrderService(repo);

        var order = await svc.CreateOrderAsync("p1", SamplePack(), 900001, "https://checkout.payos.vn/test");

        Assert.Equal(PurchaseOrderStatus.Pending, order.Status);
        Assert.Equal(300, order.GemsAmount);
        Assert.Equal(49000, order.Amount);
        Assert.NotNull(await svc.GetByOrderCodeAsync(900001));
    }

    [Fact] // UTCID02 [N]
    public async Task UTCID02_ConfirmOrder_PendingOrder_TransitionsToConfirmedAndReturnsTrue()
    {
        var repo = new InMemoryMongoRepository<PurchaseOrder>();
        var svc = new PurchaseOrderService(repo);
        await svc.CreateOrderAsync("p1", SamplePack(), 900002);

        var confirmed = await svc.ConfirmOrderAsync(900002);

        Assert.True(confirmed);
        var saved = await svc.GetByOrderCodeAsync(900002);
        Assert.Equal(PurchaseOrderStatus.Confirmed, saved!.Status);
        Assert.NotNull(saved.ConfirmedAt);
    }

    [Fact] // UTCID03 [B] -> TC-169
    public async Task UTCID03_ConfirmOrder_DuplicateCallOnConfirmedOrder_ReturnsFalseIdempotently()
    {
        var repo = new InMemoryMongoRepository<PurchaseOrder>();
        var svc = new PurchaseOrderService(repo);
        await svc.CreateOrderAsync("p1", SamplePack(), 900003);
        Assert.True(await svc.ConfirmOrderAsync(900003));

        var secondConfirm = await svc.ConfirmOrderAsync(900003);

        Assert.False(secondConfirm);
    }

    [Fact] // UTCID04 [A] -> TC-170
    public async Task UTCID04_ConfirmOrder_NonExistentOrderCode_ReturnsFalse()
    {
        var svc = new PurchaseOrderService(new InMemoryMongoRepository<PurchaseOrder>());

        Assert.False(await svc.ConfirmOrderAsync(999999999));
    }

    [Fact] // UTCID05 [N]
    public async Task UTCID05_CancelOrder_PendingOrder_TransitionsToCancelled()
    {
        var repo = new InMemoryMongoRepository<PurchaseOrder>();
        var svc = new PurchaseOrderService(repo);
        await svc.CreateOrderAsync("p1", SamplePack(), 900005);

        await svc.CancelOrderAsync(900005);

        var saved = await svc.GetByOrderCodeAsync(900005);
        Assert.Equal(PurchaseOrderStatus.Cancelled, saved!.Status);
    }

    [Fact] // UTCID06 [B]
    public async Task UTCID06_CancelOrder_AlreadyConfirmedOrder_RemainsConfirmed()
    {
        var repo = new InMemoryMongoRepository<PurchaseOrder>();
        var svc = new PurchaseOrderService(repo);
        await svc.CreateOrderAsync("p1", SamplePack(), 900006);
        await svc.ConfirmOrderAsync(900006);

        await svc.CancelOrderAsync(900006);

        var saved = await svc.GetByOrderCodeAsync(900006);
        Assert.Equal(PurchaseOrderStatus.Confirmed, saved!.Status);
    }

    [Fact] // UTCID07 [A]
    public async Task UTCID07_ConfirmOrder_AlreadyCancelledOrder_ReturnsFalseAndStaysCancelled()
    {
        var repo = new InMemoryMongoRepository<PurchaseOrder>();
        var svc = new PurchaseOrderService(repo);
        await svc.CreateOrderAsync("p1", SamplePack(), 900007);
        await svc.CancelOrderAsync(900007);

        var confirmed = await svc.ConfirmOrderAsync(900007);

        Assert.False(confirmed);
        Assert.Equal(PurchaseOrderStatus.Cancelled, (await svc.GetByOrderCodeAsync(900007))!.Status);
    }
}
