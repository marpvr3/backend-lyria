using Lyria.Application.Abstractions.Messaging;

namespace Lyria.Application.Features.Users.ChangeOwnEmail;

/// <summary>
/// Confirma el cambio de correo de la persona autenticada con el código recibido en el nuevo correo. No lleva identificador
/// de usuario ni de solicitud: la solicitud vigente se resuelve por la identidad de <c>ICurrentUser</c>.
/// </summary>
/// <param name="Code">Código de seis dígitos. Solo se compara con el HMAC almacenado; nunca se persiste ni se registra.</param>
public sealed record ConfirmOwnEmailChangeCommand(string Code) : ICommand;
