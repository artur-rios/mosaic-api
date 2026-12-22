using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Validators;
using ArturRios.Mosaic.Shared.Identity;
using ArturRios.Mosaic.Shared.Messages;
using ArturRios.Mosaic.Shared.RateLimiting;
using ArturRios.Output;
using Microsoft.Extensions.Logging;

namespace ArturRios.Mosaic.Command.Handlers;

/// <summary>
///     Asks Heimdall to email a new code for a sign-in's challenge (UC-02 AF-01, FR-AC-04). Heimdall answers alike
///     whether or not the challenge was real and a code went out, and so does Mosaic; too many attempts are a 429,
///     and anything else a 503. The challenge is never logged (NFR-10).
/// </summary>
public class ResendTwoFactorCodeCommandHandler(IHeimdallClient heimdall, ILogger<ResendTwoFactorCodeCommandHandler> logger)
    : ICommandHandlerAsync<ResendTwoFactorCodeCommand, ResendTwoFactorCodeCommandOutput>
{
    public async Task<DataOutput<ResendTwoFactorCodeCommandOutput?>> HandleAsync(ResendTwoFactorCodeCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!VerifyTwoFactorCommandValidator.IsChallenge(command.ChallengeToken))
        {
            return DataOutput<ResendTwoFactorCodeCommandOutput?>.New.WithError(IdentityMessages.ChallengeExpired);
        }

        var result = await heimdall.ResendTwoFactorCodeAsync(command.ChallengeToken!.Trim(), cancellationToken);

        switch (result)
        {
            case { Answered: true, StatusCode: 200 }:
                return DataOutput<ResendTwoFactorCodeCommandOutput?>.New
                    .WithData(new ResendTwoFactorCodeCommandOutput())
                    .WithMessage(IdentityMessages.CodeResent);
            case { Answered: true, StatusCode: 429 }:
                return RateLimitedOutput.Refuse<ResendTwoFactorCodeCommandOutput?>(IdentityMessages.TooManyAttempts,
                    result.RetryAfter);
            default:
                logger.LogWarning("A sign-in code could not be resent: Heimdall answered {Failure} {StatusCode}",
                    result.Failure, result.StatusCode);

                return DataOutput<ResendTwoFactorCodeCommandOutput?>.New.WithError(IdentityMessages.SignInUnavailable);
        }
    }
}
