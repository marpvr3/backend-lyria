using Lyria.Application.Abstractions.Messaging;

namespace Lyria.Application.Features.Authentication.PasswordReset;

/// <summary>Restablece la contraseña con el código recibido por correo (flujo anónimo).</summary>
/// <param name="Email">Correo electrónico de la cuenta.</param>
/// <param name="Code">Código de seis dígitos.</param>
/// <param name="NewPassword">Nueva contraseña.</param>
public sealed record ConfirmPasswordResetCommand(string Email, string Code, string NewPassword) : ICommand;
