namespace ArturRios.Mosaic.Shared.Identity;

/// <summary>Who a Heimdall token speaks for in Mosaic's scope.</summary>
/// <param name="IdentityId">Heimdall's public identifier of the identity, to which the account is linked.</param>
/// <param name="Role">A User of the scope, or one of its Scope Admins.</param>
public sealed record HeimdallIdentity(Guid IdentityId, HeimdallRole Role);

/// <summary>The roles of Heimdall's identities that may use Mosaic, with Heimdall's own numbers.</summary>
public enum HeimdallRole
{
    /// <summary>An owner of Mosaic's scope: the Owner.</summary>
    ScopeAdmin = 2,

    /// <summary>A member of Mosaic's scope.</summary>
    User = 3
}
