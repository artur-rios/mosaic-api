using ArturRios.Mosaic.Domain.Sessions;
using ArturRios.Mosaic.Shared.Security;

namespace ArturRios.Mosaic.Infrastructure.Security;

/// <inheritdoc />
public sealed class RenewalTokenIssuer(DeviceSessionOptions options, TimeProvider clock) : IRenewalTokenIssuer
{
    public RenewalToken Issue()
    {
        var token = RenewalTokens.New();

        return new RenewalToken(token, RenewalTokens.HashOf(token),
            clock.GetUtcNow() + options.RenewalTokenLifetime);
    }
}
