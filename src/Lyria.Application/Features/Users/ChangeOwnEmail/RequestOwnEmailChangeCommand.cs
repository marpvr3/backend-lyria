using Lyria.Application.Abstractions.Messaging;

namespace Lyria.Application.Features.Users.ChangeOwnEmail;

/// <summary>
/// Solicita cambiar el correo de la persona autenticada. No lleva identificador de usuario: la identidad procede
/// exclusivamente de <c>ICurrentUser</c>.
/// </summary>
/// <param name="CurrentPassword">Contraseña actual. Solo se verifica; nunca se persiste ni se registra.</param>
/// <param name="NewEmail">Nuevo correo, al que se enviará el código.</param>
public sealed record RequestOwnEmailChangeCommand(string CurrentPassword, string NewEmail)
    : ICommand<OwnEmailChangeRequestedResponse>;

/// <summary>
/// Respuesta de la solicitud. Nunca contiene el código ni el correo.
/// </summary>
/// <param name="ExpiresAtUtc">Instante en el que el código deja de ser válido.</param>
public sealed record OwnEmailChangeRequestedResponse(DateTime ExpiresAtUtc);
