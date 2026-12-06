using Microsoft.EntityFrameworkCore;
using SaveBite.Backend.Constants;
using SaveBite.Backend.Data;
using SaveBite.Backend.Messaging.Events;
using SaveBite.Backend.Models.DTOs;
using SaveBite.Backend.Models.Enums;
using SaveBite.Backend.Services.Interfaces;

namespace SaveBite.Backend.Services.Implementations;

public sealed class ShopDealNotificationService(
    AppDbContext db,
    INotificationService notifications,
    TimeProvider clock,
    ILogger<ShopDealNotificationService> logger)
{
    public async Task HandleAsync(ShopDealOpenedEvent data, CancellationToken ct)
    {
        if (data.FlashDealId == Guid.Empty || data.ShopId == Guid.Empty || data.OpenedAt == default || data.OpenedAt.Kind != DateTimeKind.Utc)
            throw new ArgumentException("A valid shop deal opening event is required.");

        var now = clock.GetUtcNow().UtcDateTime;
        var deal = await db.FlashDeals.AsNoTracking()
            .Include(d => d.Shop)
            .Include(d => d.Product)
            .SingleOrDefaultAsync(d => d.Id == data.FlashDealId && d.ShopId == data.ShopId, ct);

        // A delayed/replayed event must not advertise an unavailable deal.
        if (deal == null || deal.Status != FlashDealStatus.OnSale || deal.Shop.Status != ShopStatus.Active
            || deal.Product.DeletedAt != null || now < deal.SaleStartTime || now >= deal.OrderEndTime
            || now >= deal.ShopClosingTime)
        {
            logger.LogInformation("Deal {DealId} is unavailable; skipping notifications.", data.FlashDealId);
            return;
        }

        // Re-check deal status to ensure it was not Hidden while processing
        var currentDealStatus = await db.FlashDeals
            .Where(d => d.Id == deal.Id)
            .Select(d => d.Status)
            .FirstOrDefaultAsync(ct);

        if (currentDealStatus != FlashDealStatus.OnSale)
        {
            logger.LogWarning("Deal {DealId} status changed to {Status}; cancelling delivery.", deal.Id, currentDealStatus);
            return;
        }

        var notificationTitle = NotificationMessages.DealsAndProducts.FlashDealAvailableTitle(deal.Shop.Name);
        var notificationBody = NotificationMessages.DealsAndProducts.FlashDealAvailableBody(deal.Product.Name);
        var actionUrl = NotificationActionUrls.FlashDeal(deal.Id);

        // Following a shop is an explicit subscription, independent of search filters.
        await notifications.SendAsync(
            NotificationTarget.ShopFollowers(data.ShopId, data.OpenedAt),
            new CreateNotificationCommand(
                NotificationType.FlashDealAvailable,
                notificationTitle,
                notificationBody,
                actionUrl,
                $"flash-deal-opened:{deal.Id}"),
            ct);
    }
}
