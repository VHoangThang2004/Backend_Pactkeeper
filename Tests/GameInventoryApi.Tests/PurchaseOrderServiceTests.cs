using System.Linq.Expressions;
using GameInventoryApi.Models;
using GameInventoryApi.Repositories;
using GameInventoryApi.Services;
using Moq;
using Xunit;

namespace GameInventoryApi.Tests;

public class PurchaseOrderServiceTests
{
    private readonly Mock<IMongoRepository<PurchaseOrder>> _repo = new();
    private readonly PurchaseOrderService _sut;

    public PurchaseOrderServiceTests()
    {
        _sut = new PurchaseOrderService(_repo.Object);
    }

    [Fact]
    [Trait("Function", "FN04")]
    [Trait("UTCID", "UTCID01")]
    [Trait("Type", "N")]
    public async Task UTCID01_CreateOrderAsync_SetsPendingStatusAndPackFields()
    {
        var pack = new TopUpPack { Id = "pack-1", GemsAmount = 600, PriceVnd = 50000 };

        var order = await _sut.CreateOrderAsync("player-1", pack, 123456L, "https://pay.test/123456");

        Assert.Equal(PurchaseOrderStatus.Pending, order.Status);
        Assert.Equal(600, order.GemsAmount);
        Assert.Equal(50000, order.Amount);
        Assert.Equal(123456L, order.OrderCode);
        _repo.Verify(r => r.CreateAsync(It.IsAny<PurchaseOrder>()), Times.Once);
    }

    [Fact]
    [Trait("Function", "FN04")]
    [Trait("UTCID", "UTCID02")]
    [Trait("Type", "N")]
    public async Task UTCID02_ConfirmOrderAsync_PendingOrder_ConfirmsAndReturnsTrue()
    {
        var order = new PurchaseOrder { Id = "ord-1", OrderCode = 1001L, Status = PurchaseOrderStatus.Pending };
        _repo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<PurchaseOrder, bool>>>())).ReturnsAsync(order);

        bool confirmed = await _sut.ConfirmOrderAsync(1001L);

        Assert.True(confirmed);
        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        Assert.NotNull(order.ConfirmedAt);
        _repo.Verify(r => r.UpdateAsync("ord-1", order), Times.Once);
    }

    [Fact]
    [Trait("Function", "FN04")]
    [Trait("UTCID", "UTCID03")]
    [Trait("Type", "B")]
    public async Task UTCID03_ConfirmOrderAsync_AlreadyConfirmed_IdempotentReturnsFalse()
    {
        var order = new PurchaseOrder { Id = "ord-1", OrderCode = 1001L, Status = PurchaseOrderStatus.Confirmed };
        _repo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<PurchaseOrder, bool>>>())).ReturnsAsync(order);

        bool confirmed = await _sut.ConfirmOrderAsync(1001L);

        Assert.False(confirmed);
        _repo.Verify(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<PurchaseOrder>()), Times.Never);
    }

    [Fact]
    [Trait("Function", "FN04")]
    [Trait("UTCID", "UTCID04")]
    [Trait("Type", "A")]
    public async Task UTCID04_ConfirmOrderAsync_OrderNotFound_ReturnsFalse()
    {
        _repo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<PurchaseOrder, bool>>>())).ReturnsAsync((PurchaseOrder?)null);

        bool confirmed = await _sut.ConfirmOrderAsync(9999L);

        Assert.False(confirmed);
        _repo.Verify(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<PurchaseOrder>()), Times.Never);
    }

    [Fact]
    [Trait("Function", "FN04")]
    [Trait("UTCID", "UTCID05")]
    [Trait("Type", "N")]
    public async Task UTCID05_CancelOrderAsync_PendingOrder_MarksCancelled()
    {
        var order = new PurchaseOrder { Id = "ord-2", OrderCode = 2002L, Status = PurchaseOrderStatus.Pending };
        _repo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<PurchaseOrder, bool>>>())).ReturnsAsync(order);

        await _sut.CancelOrderAsync(2002L);

        Assert.Equal(PurchaseOrderStatus.Cancelled, order.Status);
        _repo.Verify(r => r.UpdateAsync("ord-2", order), Times.Once);
    }

    [Fact]
    [Trait("Function", "FN04")]
    [Trait("UTCID", "UTCID06")]
    [Trait("Type", "A")]
    public async Task UTCID06_CancelOrderAsync_ConfirmedOrder_DoesNotOverwriteStatus()
    {
        var order = new PurchaseOrder { Id = "ord-3", OrderCode = 3003L, Status = PurchaseOrderStatus.Confirmed };
        _repo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<PurchaseOrder, bool>>>())).ReturnsAsync(order);

        await _sut.CancelOrderAsync(3003L);

        Assert.Equal(PurchaseOrderStatus.Confirmed, order.Status);
        _repo.Verify(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<PurchaseOrder>()), Times.Never);
    }

    [Fact]
    [Trait("Function", "FN04")]
    [Trait("UTCID", "UTCID07")]
    [Trait("Type", "A")]
    public async Task UTCID07_CancelOrderAsync_OrderNotFound_NoOpWithoutException()
    {
        _repo.Setup(r => r.GetByFilterAsync(It.IsAny<Expression<Func<PurchaseOrder, bool>>>())).ReturnsAsync((PurchaseOrder?)null);

        await _sut.CancelOrderAsync(8888L);

        _repo.Verify(r => r.UpdateAsync(It.IsAny<string>(), It.IsAny<PurchaseOrder>()), Times.Never);
    }
}
