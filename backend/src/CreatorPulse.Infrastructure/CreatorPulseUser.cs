using Microsoft.AspNetCore.Identity;

namespace CreatorPulse.Infrastructure;

public sealed class CreatorPulseUser : IdentityUser<Guid>
{
    public string DisplayName { get; set; } = string.Empty;
}
