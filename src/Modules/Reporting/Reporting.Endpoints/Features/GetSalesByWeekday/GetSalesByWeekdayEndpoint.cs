using BuildingBlocks.Web;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Reporting.Application.Features.GetSalesByWeekday;
using Reporting.Contracts;

namespace Reporting.Endpoints.Features.GetSalesByWeekday;

public static class GetSalesByWeekdayEndpoint
{
    public static void MapGetSalesByWeekday(this IEndpointRouteBuilder app)
    {
        app.MapGet("/sales/by-weekday", async (DateOnly? from, DateOnly? to, ISender sender, CancellationToken cancellationToken) =>
        {
            var result = await sender.Send(new GetSalesByWeekdayQuery(from, to), cancellationToken);
            return result.ToHttpResult(Results.Ok);
        })
        .WithName("GetSalesByWeekday")
        .WithSummary("Revenue and order counts per day of the week (UTC dates). Defaults to the last 28 days.")
        .Produces<SalesByWeekdayResponse>()
        .RequireAuthorization(ReportingPermissions.SalesRead);
    }
}
