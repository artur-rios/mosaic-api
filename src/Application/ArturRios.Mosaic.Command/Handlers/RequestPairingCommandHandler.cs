using System.Security.Cryptography;
using ArturRios.Data.Relational.Core.Interfaces;
using ArturRios.Data.Relational.Core.Repositories;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Domain.Accounts;
using ArturRios.Mosaic.Domain.Entities;
using ArturRios.Mosaic.Domain.Enums;
using ArturRios.Mosaic.Domain.Pairings;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Output;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     A new device asks to pair (UC-11 step 3, FR-VK-10), anonymously, with the typed code or the QR code's pairing
///     identifier and secret, and its name, platform, client and public keys. The pairing becomes requested, the device
///     that opened it is told <c>PairingRequested</c> (step 4), and the new device is handed the claim token it claims
///     its keys and session with.
/// </summary>
/// <remarks>
///     <para>
///         A code or secret that names no pairing is answered as not found, the same answer whether such a pairing never
///         existed, belongs to anyone or was removed (AF-02). A pairing found but expired or closed is answered as
///         expired (AF-01); one another device already requested, as such (AF-04): a pairing is requested once, even by
///         two devices at once, the status being the row's concurrency token. Only the CLI joins as an agent device.
///     </para>
///     <para>Neither the code, the secret, the claim token nor the keys are logged (NFR-10).</para>
/// </remarks>
public class RequestPairingCommandHandler(
    IAsyncRepository<Pairing, long> pairings,
    ILiveConnections liveConnections,
    TimeProvider clock,
    ILogger<RequestPairingCommandHandler> logger)
    : ICommandHandlerAsync<RequestPairingCommand, RequestPairingCommandOutput>
{
    private static readonly RequestPairingCommandValidator s_validator = new();

    public async Task<DataOutput<RequestPairingCommandOutput?>> HandleAsync(RequestPairingCommand command,
        CancellationToken cancellationToken = default)
    {
        var validation = await s_validator.ValidateAsync(command, cancellationToken);

        if (!validation.IsValid)
        {
            return Failure([.. validation.Errors.Select(error => error.ErrorMessage).Distinct()]);
        }

        var pairing = await FindAsync(command, cancellationToken);

        if (pairing is null)
        {
            logger.LogInformation("Refused a pairing request: its code or secret names no pairing");

            return Failure(PairingMessages.PairingNotFound);
        }

        var now = clock.GetUtcNow();

        switch (pairing.StatusAt(now))
        {
            case PairingStatus.Expired or PairingStatus.Declined:
                logger.LogInformation("Refused a pairing request: the pairing is {Status}", pairing.StatusAt(now));

                return Failure(PairingMessages.PairingExpired);
            case not PairingStatus.Open:
                logger.LogInformation("Refused a pairing request: another device already requested it");

                return Failure(PairingMessages.PairingAlreadyRequested);
        }

        var device = command.Device!;
        RegisterDeviceInputValidator.TryDecodeKey(device.EncryptionPublicKey, out var encryptionKey);
        RegisterDeviceInputValidator.TryDecodeKey(device.SigningPublicKey, out var signingKey);
        RegisterDeviceInputValidator.TryParse<DevicePlatform>(device.Platform, out var platform);
        RegisterDeviceInputValidator.TryParse<DeviceClient>(device.Client, out var client);

        if (pairing.DeviceKind == DeviceKind.Agent && client != DeviceClient.Cli)
        {
            return Failure(PairingMessages.AgentDeviceMustBeCli);
        }

        // Read apart from the pairing, so its update writes the pairing alone.
        var creatorDeviceId = await pairings.Query()
            .Where(x => x.Id == pairing.Id)
            .Select(x => x.CreatorDevice.PublicId)
            .FirstAsync(cancellationToken);

        var claimToken = PairingTokens.New();
        pairing.Request(new DeviceRegistration(device.Name, platform, client, pairing.DeviceKind, encryptionKey,
            signingKey), PairingTokens.HashOf(claimToken), now);

        var saved = await pairings.UpdateAsync(pairing, CancellationToken.None);

        if (!saved.Success)
        {
            if (saved.Errors.Contains(RelationalErrors.ConcurrencyMessage))
            {
                logger.LogInformation("Refused a pairing request: another device requested it at the same time");

                return Failure(PairingMessages.PairingAlreadyRequested);
            }

            logger.LogError("Could not save a pairing request: {Errors}", saved.Errors);

            return Failure(PairingMessages.PairingUnavailable);
        }

        logger.LogInformation("A {Platform} {Client} device asked to pair as a {Kind} device", platform, client,
            pairing.DeviceKind);

        await liveConnections.PairingRequestedAsync(creatorDeviceId, pairing.PublicId,
            CancellationToken.None);

        return DataOutput<RequestPairingCommandOutput?>.New
            .WithData(new RequestPairingCommandOutput
            {
                PairingId = pairing.PublicId,
                ClaimToken = claimToken,
                DeviceKind = pairing.DeviceKind.ToString(),
                ExpiresAt = pairing.ExpiresAt
            })
            .WithMessage(PairingMessages.PairingRequested);
    }

    /// <summary>
    ///     The pairing the code names among those in use, or the one the identifier names when the secret is its own;
    ///     <see langword="null" /> otherwise, whichever part did not match.
    /// </summary>
    private async Task<Pairing?> FindAsync(RequestPairingCommand command, CancellationToken cancellationToken)
    {
        var found = pairings.Query();

        if (command.Code is not null)
        {
            var codeHash = PairingCodes.HashOf(PairingCodes.Normalize(command.Code)!);

            return await found.FirstOrDefaultAsync(x => x.CodeHash.SequenceEqual(codeHash)
                                                        && (x.Status == PairingStatus.Open
                                                            || x.Status == PairingStatus.Requested
                                                            || x.Status == PairingStatus.Approved),
                cancellationToken);
        }

        var publicId = Guid.ParseExact(command.PairingId!, "D");
        var pairing = await found.FirstOrDefaultAsync(x => x.PublicId == publicId, cancellationToken);
        var secretHash = PairingTokens.HashOf(command.Secret!);

        return pairing is not null && CryptographicOperations.FixedTimeEquals(pairing.SecretHash, secretHash)
            ? pairing
            : null;
    }

    private static DataOutput<RequestPairingCommandOutput?> Failure(params string[] errors) =>
        DataOutput<RequestPairingCommandOutput?>.New.WithErrors(errors);
}
