using ArturRios.Mediator.Command;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Admin;
using ArturRios.Mosaic.Command.Billing;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Command.Sync;
using ArturRios.Mosaic.Shared.Billing;
using ArturRios.Mosaic.Shared.Sync;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.Command.Registration;

public static class CommandServiceCollectionExtensions
{
    /// <summary>
    ///     Registers the command mediator, the command handlers, and <see cref="IItemDeleter" />, which the daily purge
    ///     (UC-53) deletes with too, and what the daily jobs of an ended subscription use (UC-76):
    ///     <see cref="ISubscriptionEnder" /> and <see cref="IEndedVaultDeleter" />.
    /// </summary>
    /// <remarks>
    ///     Commands are dispatched without the request's cancellation token: a write that has begun must
    ///     finish or roll back as one unit, not stop halfway because the caller went away.
    /// </remarks>
    public static IServiceCollection AddCommandHandlers(this IServiceCollection services)
    {
        services.AddScoped<CommandMediator>();

        services.AddScoped<
            ICommandHandlerAsync<RecordPaddleNotificationCommand, RecordPaddleNotificationCommandOutput>,
            RecordPaddleNotificationCommandHandler>();
        services.AddScoped<DeviceSignIn>();
        services.AddScoped<ICommandHandlerAsync<RegisterCommand, RegisterCommandOutput>, RegisterCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<SignInCommand, SignInCommandOutput>, SignInCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<GoogleSignInCommand, SignInCommandOutput>,
            GoogleSignInCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<VerifyTwoFactorCommand, SignInCommandOutput>,
            VerifyTwoFactorCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<ResendTwoFactorCodeCommand, ResendTwoFactorCodeCommandOutput>,
            ResendTwoFactorCodeCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<PasswordRecoveryCommand, PasswordRecoveryCommandOutput>,
            PasswordRecoveryCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<ResetPasswordCommand, ResetPasswordCommandOutput>,
            ResetPasswordCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<RenewSessionCommand, RenewSessionCommandOutput>,
            RenewSessionCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<SignOutCommand, SignOutCommandOutput>, SignOutCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<CloseAccountCommand, CloseAccountCommandOutput>,
            CloseAccountCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<CreateVaultCommand, CreateVaultCommandOutput>,
            CreateVaultCommandHandler>();
        services.AddScoped<
            ICommandHandlerAsync<ReplacePassphraseEnvelopeCommand, ReplacePassphraseEnvelopeCommandOutput>,
            ReplacePassphraseEnvelopeCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<RecordVaultMoveCommand, RecordVaultMoveCommandOutput>,
            RecordVaultMoveCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<StartCheckoutCommand, StartCheckoutCommandOutput>,
            StartCheckoutCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<ChangePlanCommand, ChangePlanCommandOutput>, ChangePlanCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<KeepPlanCommand, KeepPlanCommandOutput>, KeepPlanCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<OpenPortalCommand, OpenPortalCommandOutput>, OpenPortalCommandHandler>();
        services.AddScoped<OwnerCheck>();
        services.AddScoped<OwnerCommandServices>();
        services.AddScoped<ICommandHandlerAsync<GrantPlanCommand, GrantPlanCommandOutput>, GrantPlanCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<RemoveGrantCommand, RemoveGrantCommandOutput>,
            RemoveGrantCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<CreateContentKeyCommand, CreateContentKeyCommandOutput>,
            CreateContentKeyCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<OpenPairingCommand, OpenPairingCommandOutput>,
            OpenPairingCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<RequestPairingCommand, RequestPairingCommandOutput>,
            RequestPairingCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<ApprovePairingCommand, ApprovePairingCommandOutput>,
            ApprovePairingCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<ClaimPairingCommand, ClaimPairingCommandOutput>,
            ClaimPairingCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<RemoveDeviceCommand, RemoveDeviceCommandOutput>,
            RemoveDeviceCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<UploadItemCommand, UploadItemCommandOutput>,
            UploadItemCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<DeleteItemCommand, DeleteItemCommandOutput>,
            DeleteItemCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<ClaimKeyReplacementCommand, ClaimKeyReplacementCommandOutput>,
            ClaimKeyReplacementCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<ReplaceVaultKeyCommand, ReplaceVaultKeyCommandOutput>,
            ReplaceVaultKeyCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<SealKeysCommand, SealKeysCommandOutput>, SealKeysCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<TakeProjectCommand, TakeProjectCommandOutput>, TakeProjectCommandHandler>();
        services.AddScoped<ICommandHandlerAsync<RetireContentKeyCommand, RetireContentKeyCommandOutput>,
            RetireContentKeyCommandHandler>();
        services.AddScoped<IItemDeleter, ItemDeleter>();
        services.AddScoped<ISubscriptionEnder, SubscriptionEnder>();
        services.AddScoped<IEndedVaultDeleter, EndedVaultDeleter>();
        services.AddScoped<DeviceActivity>();

        return services;
    }
}
