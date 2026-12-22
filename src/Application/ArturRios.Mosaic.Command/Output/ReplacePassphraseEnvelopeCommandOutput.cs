using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>The passphrase envelope replaced (UC-12 step 4): the remote holds the one the new passphrase opens.</summary>
public class ReplacePassphraseEnvelopeCommandOutput : CommandOutput
{
    /// <summary>Whether the passphrase envelope was replaced.</summary>
    public bool Replaced { get; init; }
}
