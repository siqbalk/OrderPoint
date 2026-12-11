using BuildingBlocks.MultiTenancy;
using BuildingBlocks.Results;
using Identity.Application.Abstractions;
using MediatR;

namespace Identity.Application.Features.RenameTenant;

public sealed class RenameTenantHandler(IIdentityDbContext dbContext, ITenantContext tenantContext)
    : IRequestHandler<RenameTenantCommand, Result<RenameTenantResponse>>
{
    public async Task<Result<RenameTenantResponse>> Handle(RenameTenantCommand request, CancellationToken cancellationToken)
    {
        var tenant = await dbContext.FindTenantAsync(tenantContext.RequiredTenantId, cancellationToken);
        if (tenant is null)
        {
            return Result.Failure<RenameTenantResponse>(Error.NotFound("Identity.TenantNotFound", "Tenant not found."));
        }

        var renamed = tenant.Rename(request.Name);
        if (renamed.IsFailure)
        {
            return Result.Failure<RenameTenantResponse>(renamed.Error);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return new RenameTenantResponse(tenant.Id, tenant.Name);
    }
}
