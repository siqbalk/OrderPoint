using BuildingBlocks.Results;
using FluentValidation;
using MediatR;
using Sales.Application.Abstractions;
using Sales.Domain;

namespace Sales.Application.Features.GetOrderStatusCounts;

/// <summary>How many of the tenant's orders are in each status, e.g. for a dashboard.</summary>
/// <param name="From">When set, only orders placed on or after this UTC date.</param>
/// <param name="To">When set, only orders placed on or before this UTC date.</param>
public sealed record GetOrderStatusCountsQuery(DateOnly? From = null, DateOnly? To = null) : IRequest<Result<OrderStatusCountsResponse>>;

/// <param name="ByStatus">Every status, in lifecycle order, including those with zero orders.</param>
public sealed record OrderStatusCountsResponse(int Total, IReadOnlyList<OrderStatusCount> ByStatus);

public sealed class GetOrderStatusCountsValidator : AbstractValidator<GetOrderStatusCountsQuery>
{
    public GetOrderStatusCountsValidator()
    {
        RuleFor(x => x)
            .Must(q => q.From is null || q.To is null || q.From <= q.To)
            .WithMessage("'from' must be on or before 'to'.");
    }
}

public sealed class GetOrderStatusCountsHandler(ISalesDbContext dbContext)
    : IRequestHandler<GetOrderStatusCountsQuery, Result<OrderStatusCountsResponse>>
{
    public async Task<Result<OrderStatusCountsResponse>> Handle(GetOrderStatusCountsQuery request, CancellationToken cancellationToken)
    {
        // Whole UTC days: [From 00:00, To + 1 day 00:00), as in ListOrders.
        DateTimeOffset? placedFromUtc = request.From is { } from ? new(from, TimeOnly.MinValue, TimeSpan.Zero) : null;
        DateTimeOffset? placedBeforeUtc = request.To is { } to ? new(to.AddDays(1), TimeOnly.MinValue, TimeSpan.Zero) : null;

        var counts = await dbContext.CountOrdersByStatusAsync(placedFromUtc, placedBeforeUtc, cancellationToken);

        var byStatus = Enum.GetValues<OrderStatus>()
            .Select(s => new OrderStatusCount(s, counts.GetValueOrDefault(s)))
            .ToList();

        return new OrderStatusCountsResponse(byStatus.Sum(c => c.Count), byStatus);
    }
}
