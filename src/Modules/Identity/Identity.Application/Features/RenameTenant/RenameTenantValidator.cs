using FluentValidation;

namespace Identity.Application.Features.RenameTenant;

public sealed class RenameTenantValidator : AbstractValidator<RenameTenantCommand>
{
    public RenameTenantValidator()
    {
        // Same rule as at registration.
        RuleFor(x => x.Name).NotEmpty().MinimumLength(2).MaximumLength(100);
    }
}
