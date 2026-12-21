using Lyria.Application.Abstractions.Messaging;

namespace Lyria.Application.Features.Users.ChangeOwnPassword;

/// <summary>
/// Cambio de la contraseña de la persona autenticada. La identidad no viaja en el comando: se obtiene
/// exclusivamente de <c>ICurrentUser</c>.
/// </summary>
public sealed record ChangeOwnPasswordCommand(
    string CurrentPassword,
    string NewPassword) : ICommand;
