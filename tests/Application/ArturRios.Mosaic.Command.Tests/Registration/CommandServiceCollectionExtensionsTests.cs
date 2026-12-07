using ArturRios.Mediator.Command;
using ArturRios.Mediator.Command.Interfaces;
using ArturRios.Mosaic.Command.Handlers;
using ArturRios.Mosaic.Command.Input;
using ArturRios.Mosaic.Command.Output;
using ArturRios.Mosaic.Command.Registration;
using ArturRios.Mosaic.Command.Sessions;
using ArturRios.Mosaic.Command.Sync;
using ArturRios.Mosaic.Shared.Sync;
using ArturRios.Util.Test.Attributes;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Mosaic.Command.Tests.Registration;

public class CommandServiceCollectionExtensionsTests
{
    [UnitFact]
    public void GivenAnEmptyContainer_WhenTheCommandHandlersAreAdded_ThenTheMediatorAndTheHandlerAreRegistered()
    {
        // Arrange
        var services = new ServiceCollection();

        // Act
        services.AddCommandHandlers();

        // Assert
        Assert.Contains(services, d => d.ServiceType == typeof(CommandMediator));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(ICommandHandlerAsync<RecordPaddleNotificationCommand, RecordPaddleNotificationCommandOutput>)
            && d.ImplementationType == typeof(RecordPaddleNotificationCommandHandler));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(ICommandHandlerAsync<RegisterCommand, RegisterCommandOutput>)
            && d.ImplementationType == typeof(RegisterCommandHandler));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(ICommandHandlerAsync<SignInCommand, SignInCommandOutput>)
            && d.ImplementationType == typeof(SignInCommandHandler));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(ICommandHandlerAsync<GoogleSignInCommand, SignInCommandOutput>)
            && d.ImplementationType == typeof(GoogleSignInCommandHandler));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(ICommandHandlerAsync<VerifyTwoFactorCommand, SignInCommandOutput>)
            && d.ImplementationType == typeof(VerifyTwoFactorCommandHandler));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(ICommandHandlerAsync<ResendTwoFactorCodeCommand, ResendTwoFactorCodeCommandOutput>)
            && d.ImplementationType == typeof(ResendTwoFactorCodeCommandHandler));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(ICommandHandlerAsync<PasswordRecoveryCommand, PasswordRecoveryCommandOutput>)
            && d.ImplementationType == typeof(PasswordRecoveryCommandHandler));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(ICommandHandlerAsync<ResetPasswordCommand, ResetPasswordCommandOutput>)
            && d.ImplementationType == typeof(ResetPasswordCommandHandler));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(ICommandHandlerAsync<RenewSessionCommand, RenewSessionCommandOutput>)
            && d.ImplementationType == typeof(RenewSessionCommandHandler));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(ICommandHandlerAsync<SignOutCommand, SignOutCommandOutput>)
            && d.ImplementationType == typeof(SignOutCommandHandler));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(ICommandHandlerAsync<CloseAccountCommand, CloseAccountCommandOutput>)
            && d.ImplementationType == typeof(CloseAccountCommandHandler));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(ICommandHandlerAsync<CreateContentKeyCommand, CreateContentKeyCommandOutput>)
            && d.ImplementationType == typeof(CreateContentKeyCommandHandler));
        Assert.Contains(services, d =>
            d.ServiceType == typeof(ICommandHandlerAsync<DeleteItemCommand, DeleteItemCommandOutput>)
            && d.ImplementationType == typeof(DeleteItemCommandHandler));
        Assert.Contains(services, d => d.ServiceType == typeof(IItemDeleter) && d.ImplementationType == typeof(ItemDeleter)
                                       && d.Lifetime == ServiceLifetime.Scoped);
        Assert.Contains(services, d => d.ServiceType == typeof(DeviceSignIn) && d.Lifetime == ServiceLifetime.Scoped);
    }
}
