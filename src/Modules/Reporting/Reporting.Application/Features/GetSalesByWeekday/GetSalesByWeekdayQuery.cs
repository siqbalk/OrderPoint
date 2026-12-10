using BuildingBlocks.Results;
using FluentValidation;
using MediatR;
using Reporting.Application.Abstractions;
using Reporting.Application.Features.GetSalesReport;

namespace Reporting.Application.Features.GetSalesByWeekday;

/// <summary>
/// Sales per day of the week over a UTC date range, e.g. to plan staffing.
/// Defaults to the last 28 days, inclusive of today, so each weekday occurs
/// exactly four times.
/// </summary>
public sealed record GetSalesByWeekdayQuery(DateOnly? From, DateOnly? To) : IRequest<Result<SalesByWeekdayResponse>>;

/// <param name="Weekdays">All seven days, Monday first, including those with no sales.</param>
public sealed record SalesByWeekdayResponse(DateOnly From, DateOnly To, IReadOnlyList<WeekdaySalesRow> Weekdays);

/// <param name="Days">How many times this weekday occurs in the range, for averaging.</param>
/// <param name="Revenue">Total of confirmed orders that have not since been cancelled.</param>
public sealed record WeekdaySalesRow(DayOfWeek DayOfWeek, int Days, int ConfirmedOrders, int CancelledOrders, decimal Revenue, int ItemsSold);

public sealed class GetSalesByWeekdayValidator : AbstractValidator<GetSalesByWeekdayQuery>
{
    public GetSalesByWeekdayValidator()
    {
        RuleFor(x => x)
            .Must(q => q.From is null || q.To is null || q.From <= q.To)
            .WithMessage("'from' must be on or before 'to'.")
            .Must(q => q.From is null || q.To is null || q.To.Value.DayNumber - q.From.Value.DayNumber < GetSalesReportValidator.MaxDays)
            .WithMessage($"The report range may span at most {GetSalesReportValidator.MaxDays} days.");
    }
}

public sealed class GetSalesByWeekdayHandler(IReportingDbContext dbContext, TimeProvider timeProvider)
    : IRequestHandler<GetSalesByWeekdayQuery, Result<SalesByWeekdayResponse>>
{
    public const int DefaultDays = 28;

    public async Task<Result<SalesByWeekdayResponse>> Handle(GetSalesByWeekdayQuery request, CancellationToken cancellationToken)
    {
        var to = request.To ?? DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        var from = request.From ?? to.AddDays(-(DefaultDays - 1));

        // The range is at most a year, so rolling the daily rows up in memory is cheap
        // and keeps the database query shared with the sales report.
        var byWeekday = (await dbContext.GetDailySalesAsync(from, to, cancellationToken)).ToLookup(d => d.Date.DayOfWeek);
        var occurrences = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1)
            .GroupBy(offset => from.AddDays(offset).DayOfWeek)
            .ToDictionary(g => g.Key, g => g.Count());

        var weekdays = Enumerable.Range(1, 7)
            .Select(i => (DayOfWeek)(i % 7)) // Monday .. Sunday
            .Select(day =>
            {
                var rows = byWeekday[day];
                return new WeekdaySalesRow(
                    day,
                    occurrences.GetValueOrDefault(day),
                    rows.Sum(r => r.ConfirmedOrders),
                    rows.Sum(r => r.CancelledOrders),
                    rows.Sum(r => r.Revenue),
                    rows.Sum(r => r.ItemsSold));
            })
            .ToList();

        return new SalesByWeekdayResponse(from, to, weekdays);
    }
}
