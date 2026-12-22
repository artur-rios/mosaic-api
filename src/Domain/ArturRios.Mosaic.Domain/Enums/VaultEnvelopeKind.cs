namespace ArturRios.Mosaic.Domain.Enums;

/// <summary>
///     Which secret wraps the vault key in an envelope (System Requirements Document §4.3): the vault passphrase, or the
///     recovery key. An account with a vault has one envelope of each kind.
/// </summary>
public enum VaultEnvelopeKind
{
    Passphrase = 1,
    Recovery = 2
}
