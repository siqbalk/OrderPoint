using BuildingBlocks.MultiTenancy;
using Identity.Application.Abstractions;
using Identity.Application.Features.RenameTenant;
using Identity.Domain;
using NSubstitute;

namespace Identity.Tests;

public sealed class RenameTenantHandlerTests
{
    private readonly IIdentityDbContext _dbContext = Substitute.For<IIdentityDbContext>();
    private readonly TenantContext _tenantContext = new();

    private RenameTenantHandler CreateHandler() => new(_dbContext, _tenantContext);

    private Tenant GivenTenant()
    {
        var tenant = Tenant.Register("Acme", DateTimeOffset.UtcNow);
        _tenantContext.SetTenant(tenant.Id);
        _dbContext.FindTenantAsync(tenant.Id, Arg.Any<CancellationToken>()).Returns(tenant);
        return tenant;
    }

    [Fact]
    public async Task Renames_TheSignedInTenant_TrimmingWhitespace()
    {
        var tenant = GivenTenant();

        var result = await CreateHandler().Handle(new RenameTenantCommand("  Acme Ltd  "), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(new RenameTenantResponse(tenant.Id, "Acme Ltd"), result.Value);
        Assert.Equal("Acme Ltd", tenant.Name);
        await _dbContext.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Returns_NotFound_WhenTheTenantNoLongerExists()
    {
        _tenantContext.SetTenant(Guid.NewGuid());

        var result = await CreateHandler().Handle(new RenameTenantCommand("Acme Ltd"), CancellationToken.None);

        Assert.Equal("Identity.TenantNotFound", result.Error.Code);
        await _dbContext.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Domain_RejectsABlankName()
    {
        var tenant = Tenant.Register("Acme", DateTimeOffset.UtcNow);

        Assert.Equal("Identity.TenantNameRequired", tenant.Rename("  ").Error.Code);
        Assert.Equal("Acme", tenant.Name);
    }

    [Fact]
    public void Validator_RequiresBetween2And100Characters()
    {
        var validator = new RenameTenantValidator();

        Assert.True(validator.Validate(new RenameTenantCommand("Acme Ltd")).IsValid);
        Assert.False(validator.Validate(new RenameTenantCommand("A")).IsValid);
        Assert.False(validator.Validate(new RenameTenantCommand(new string('x', 101))).IsValid);
    }
}
