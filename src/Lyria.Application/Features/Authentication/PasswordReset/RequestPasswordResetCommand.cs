using Lyria.Application.Abstractions.Messaging;

namespace Lyria.Application.Features.Authentication.PasswordReset;

/// <summary>Solicita un código de restablecimiento de contraseña para el correo indicado (flujo anónimo).</summary>
/// <param name="Email">Correo electrónico de la cuenta.</param>
public sealed record RequestPasswordResetCommand(string Email) : ICommand<PasswordResetRequestedResponse>;
