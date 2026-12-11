using BuildingBlocks.Results;
using MediatR;

namespace Identity.Application.Features.RenameTenant;

/// <summary>The owner changes the signed-in tenant's organisation name.</summary>
public sealed record RenameTenantCommand(string Name) : IRequest<Result<RenameTenantResponse>>;

public sealed record RenameTenantResponse(Guid TenantId, string Name);
