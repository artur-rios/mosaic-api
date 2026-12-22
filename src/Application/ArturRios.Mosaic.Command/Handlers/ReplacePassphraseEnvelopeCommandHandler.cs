using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Metrics;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Changes the calling device's vault passphrase (UC-12 step 4, FR-VK-11): replaces the account's passphrase envelope
///     with the one the device wrapped with the new passphrase, and nothing else. The recovery envelope, the content keys
///     and every item stay as they are, and so does the vault key each device holds (step 5).
/// </summary>
/// <remarks>
///     <para>
///         The device checked the current passphrase itself, by opening the envelope it read (step 2): the server cannot,
///         and does not try. It names that envelope by its wrapped key, and the envelope is replaced only while it still
///         holds it. Of two devices changing the passphrase at once, both read the same envelope; the one that saves
///         second is refused with a conflict, its change stored nowhere, and asks again with the passphrase now current,
///         rather than both being told their passphrase is the vault's while only the last one is. The wrapped key is the
///         envelope's concurrency token too, so a replacement saved between this check and this write fails the same way.
///     </para>
///     <para>
///         Only the account's full devices may change it (System Requirements Document §7). Changes are counted per account
///         (NFR-08), so a stolen access token cannot rewrite the envelope in a loop. Nothing it stores is logged (NFR-10).
///     </para>
/// </remarks>
public class ReplacePassphraseEnvelopeCommandHandler(
    IAsyncReadOnlyRepository<Account, long> accounts,
    IAsyncRepository<VaultEnvelope, long> envelopes,
    ITargetRateLimiter limiter,
    TimeProvider clock,
    ILogger<ReplacePassphraseEnvelopeCommandHandler> logger)
    : ICommandHandlerAsync<ReplacePassphraseEnvelopeCommand, ReplacePassphraseEnvelopeCommandOutput>
{
    /// <summary>The rate limiter's scope for passphrase changes, counted per account (NFR-08).</summary>
    public const string RateLimitScope = "vault-passphrase";

    private static readonly ReplacePassphraseEnvelopeCommandValidator s_validator = new();

    public async Task<DataOutput<ReplacePassphraseEnvelopeCommandOutput?>> HandleAsync(
        ReplacePassphraseEnvelopeCommand command, CancellationToken cancellationToken = default)
    {
        if (command.DeviceKind != DeviceKind.Full)
        {
            MosaicMetrics.AgentDeviceRefused("vault-passphrase");

            return Failure(VaultMessages.AgentDeviceCannotChangePassphrase);
        }

        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return Failure([.. validation.Errors.Select(error => error.ErrorMessage).Distinct()]);
        }

        var accountId = await accounts.Query()
            .Where(x => x.PublicId == command.AccountId)
            .Select(x => (long?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (accountId is not { } id)
        {
            return Failure(AccountMessages.AccountNotFound);
        }

        if (!limiter.TryAcquire(RateLimitScope, command.AccountId.ToString()))
        {
            logger.LogWarning("Refused a vault passphrase change: the account spent its budget");

            return RateLimitedOutput.Refuse<ReplacePassphraseEnvelopeCommandOutput?>(IdentityMessages.TooManyAttempts,
                limiter.Window);
        }

        var envelope = await envelopes.Query()
            .FirstOrDefaultAsync(x => x.AccountId == id && x.Kind == VaultEnvelopeKind.Passphrase, cancellationToken);

        if (envelope is null)
        {
            return Failure(VaultMessages.VaultNotFound);
        }

        ReplacePassphraseEnvelopeCommandValidator.TryReadReplaced(command.ReplacedWrappedKey, out var replaced);

        if (!envelope.Holds(replaced))
        {
            logger.LogInformation("Refused a vault passphrase change: the envelope it replaces was replaced meanwhile");

            return Failure(VaultMessages.PassphraseEnvelopeChanged);
        }

        CreateVaultCommandValidator.TryRead(command.PassphraseEnvelope, out var key);
        envelope.Replace(key, clock.GetUtcNow());

        return await SaveAsync(envelope);
    }

    private async Task<DataOutput<ReplacePassphraseEnvelopeCommandOutput?>> SaveAsync(VaultEnvelope envelope)
    {
        // Not with the request's token: a replacement that has begun is saved or refused, even if the device stops waiting.
        var saved = await envelopes.UpdateAsync(envelope, CancellationToken.None);

        if (!saved.Success)
        {
            if (saved.Errors.Contains(RelationalErrors.ConcurrencyMessage))
            {
                logger.LogInformation("Refused a vault passphrase change: another one was saved first");

                return Failure(VaultMessages.PassphraseEnvelopeChanged);
            }

            logger.LogError("Could not save a vault's passphrase envelope: {Errors}", saved.Errors);

            return Failure(VaultMessages.PassphraseChangeUnavailable);
        }

        logger.LogInformation("Replaced a vault's passphrase envelope");

        return DataOutput<ReplacePassphraseEnvelopeCommandOutput?>.New
            .WithData(new ReplacePassphraseEnvelopeCommandOutput { Replaced = true })
            .WithMessage(VaultMessages.PassphraseEnvelopeReplaced);
    }

    private static DataOutput<ReplacePassphraseEnvelopeCommandOutput?> Failure(params string[] errors) =>
        DataOutput<ReplacePassphraseEnvelopeCommandOutput?>.New.WithErrors(errors);
}
