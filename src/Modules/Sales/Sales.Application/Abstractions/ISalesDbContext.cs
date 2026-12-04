using BuildingBlocks.Outbox;
using BuildingBlocks.Pagination;
using Sales.Domain;

namespace Sales.Application.Abstractions;

/// <summary>
/// Application layer depends on this abstraction, not the concrete EF Core
/// DbContext — keeps Sales.Application free of any EF Core / Infrastructure
/// reference. Reads are purpose-built methods rather than an exposed IQueryable,
/// and are automatically limited to the current tenant by the DbContext.
/// </summary>
public interface ISalesDbContext
{
    void AddOrder(Order order);

    Task<Order?> GetOrderAsync(Guid orderId, CancellationToken cancellationToken);

    /// <param name="customerEmail">When set, only orders for this address (case-insensitive exact match).</param>
    /// <param name="placedFromUtc">When set, only orders placed at or after this instant.</param>
    /// <param name="placedBeforeUtc">When set, only orders placed strictly before this instant.</param>
    Task<PagedResult<Order>> ListOrdersAsync(
        OrderStatus? status,
        string? customerEmail,
        DateTimeOffset? placedFromUtc,
        DateTimeOffset? placedBeforeUtc,
        int page,
        int pageSize,
        CancellationToken cancellationToken);

    /// <summary>Number of orders per status; statuses with no orders are absent.</summary>
    /// <param name="placedFromUtc">When set, only orders placed at or after this instant.</param>
    /// <param name="placedBeforeUtc">When set, only orders placed before this instant.</param>
    Task<Dictionary<OrderStatus, int>> CountOrdersByStatusAsync(
        DateTimeOffset? placedFromUtc, DateTimeOffset? placedBeforeUtc, CancellationToken cancellationToken);

    /// <summary>One row per status the customer has orders in; empty when they have none.</summary>
    /// <param name="normalizedEmail">Trimmed and lower-cased; matched case-insensitively.</param>
    Task<IReadOnlyList<CustomerOrderStatusTotals>> GetCustomerOrderTotalsAsync(string normalizedEmail, CancellationToken cancellationToken);

    IOutboxWriter Outbox { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}

public sealed record CustomerOrderStatusTotals(
    OrderStatus Status,
    int Count,
    decimal Total,
    DateTimeOffset FirstPlacedOnUtc,
    DateTimeOffset LastPlacedOnUtc);
