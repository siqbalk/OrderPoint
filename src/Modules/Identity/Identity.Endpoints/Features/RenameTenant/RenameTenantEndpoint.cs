using BuildingBlocks.Web;
using Identity.Application.Features.RenameTenant;
using Identity.Contracts;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Identity.Endpoints.Features.RenameTenant;

public sealed record RenameTenantRequest(string Name);

public static class RenameTenantEndpoint
{
    public static void MapRenameTenant(this IEndpointRouteBuilder app)
    {
        app.MapPut("/tenant/name", async (RenameTenantRequest request, ISender sender, CancellationToken cancellationToken) =>
        {
            var result = await sender.Send(new RenameTenantCommand(request.Name), cancellationToken);
            return result.ToHttpResult(Results.Ok);
        })
        .WithName("RenameTenant")
        .WithSummary("Change the organisation's name")
        .Produces<RenameTenantResponse>()
        .RequireAuthorization(IdentityPermissions.TenantManage);
    }
}
