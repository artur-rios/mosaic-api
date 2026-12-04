using ArturRios.Mediator.Command;

namespace ArturRios.Mosaic.Command.Output;

/// <summary>
///     Empty: the caller has proved only that they hold a reset link, which is not a sign-in, so the answer says the
///     password changed and nothing about whose it was. The device signs in afterwards (UC-02).
/// </summary>
public class ResetPasswordCommandOutput : CommandOutput;
