using Lyria.Api.Authorization;
using Lyria.Api.Extensions;
using Lyria.Application.Common;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.UserRestrictions;
using Lyria.Application.Features.UserRestrictions.GetCurrent;
using Lyria.Application.Features.Users;
using Lyria.Application.Features.Users.ChangeEmail;
using Lyria.Application.Features.Users.ChangeOwnEmail;
using Lyria.Application.Features.Users.ChangeOwnPassword;
using Lyria.Application.Features.Users.ChangePassword;
using Lyria.Application.Features.Users.ChangeStatus;
using Lyria.Application.Features.Users.Create;
using Lyria.Application.Features.Users.GetById;
using Lyria.Application.Features.Users.GetCurrent;
using Lyria.Application.Features.Users.List;
using Lyria.Application.Features.Users.Update;
using Lyria.Domain.Permissions;
using Lyria.Domain.Users;
using Mediator;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Lyria.Api.Controllers.V1;

/// <summary>
/// Gestión de usuarios.
/// </summary>
[ApiController]
[Route("api/v1/users")]
[Produces("application/json")]
[Tags("Usuarios")]
public sealed class UsersController(IMediator mediator) : ControllerBase
{
    /// <summary>
    /// Crea un nuevo usuario.
    /// </summary>
    /// <param name="request">Datos del usuario a crear.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>Identificador del usuario creado.</returns>
    /// <response code="201">Usuario creado correctamente.</response>
    /// <response code="400">Datos de entrada inválidos.</response>
    /// <response code="409">Ya existe un usuario con el mismo correo electrónico.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="403">Operación contenida: no está habilitada para ningún usuario.</response>
    [HttpPost]
    [Authorize(Policy = PermissionPolicies.ContainedPolicyName)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status201Created)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create(
        [FromBody] CreateUserRequest request,
        CancellationToken cancellationToken)
    {
        var command = new CreateUserCommand(
            request.Name,
            request.LastName,
            request.Email,
            request.Password,
            request.Phone,
            request.BirthDate,
            request.PhotoUrl);

        Result<UserId> result = await mediator.Send(command, cancellationToken);

        if (result.IsFailure)
        {
            return result.ToProblemResult();
        }

        return CreatedAtAction(
            nameof(GetById),
            new { userId = result.Value.Value },
            new { id = result.Value.Value });
    }

    /// <summary>
    /// Lista usuarios con filtros y paginación.
    /// </summary>
    /// <param name="search">Texto libre para buscar por nombre o apellido.</param>
    /// <param name="email">Filtrar por correo electrónico.</param>
    /// <param name="status">Filtrar por estado del usuario.</param>
    /// <param name="emailVerified">Filtrar por estado de verificación de correo.</param>
    /// <param name="page">Número de página (por defecto 1).</param>
    /// <param name="pageSize">Cantidad de elementos por página (por defecto 20).</param>
    /// <param name="sortBy">Campo por el cual ordenar.</param>
    /// <param name="sortDirection">Dirección del ordenamiento (asc o desc).</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>Lista paginada de usuarios.</returns>
    /// <response code="200">Lista paginada de usuarios.</response>
    /// <response code="400">Parámetros de consulta inválidos.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="403">El usuario autenticado no tiene el permiso o el alcance necesarios.</response>
    [HttpGet]
    [Authorize(Policy = PermissionCodes.AdminManageUsers)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<PagedResponse<UserListItemResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] string? search,
        [FromQuery] string? email,
        [FromQuery] string? status,
        [FromQuery] bool? emailVerified,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortDirection = null,
        CancellationToken cancellationToken = default)
    {
        var query = new GetUsersQuery(
            search, email, status, emailVerified, page, pageSize, sortBy, sortDirection);

        PagedResponse<UserListItemResponse> result =
            await mediator.Send(query, cancellationToken);

        return Ok(result);
    }

    /// <summary>
    /// Obtiene el perfil del usuario autenticado.
    /// </summary>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>Perfil mínimo del usuario autenticado.</returns>
    /// <remarks>
    /// Requiere la cabecera <c>Authorization: Bearer {accessToken}</c>. La identidad se
    /// resuelve exclusivamente desde el claim <c>sub</c> del access token: no admite
    /// identificadores enviados por el cliente.
    ///
    /// Las restricciones alimenticias, los favoritos y las reseñas se incorporarán en
    /// requerimientos posteriores.
    /// </remarks>
    /// <response code="200">Perfil del usuario autenticado.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType<CurrentUserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetCurrent(CancellationToken cancellationToken)
    {
        var query = new GetCurrentUserQuery();

        Result<CurrentUserResponse> result = await mediator.Send(query, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemResult();
    }

    /// <summary>
    /// Obtiene las restricciones del usuario autenticado.
    /// </summary>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>Restricciones del usuario autenticado. Puede estar vacía.</returns>
    /// <remarks>
    /// Requiere la cabecera <c>Authorization: Bearer {accessToken}</c>. La identidad se
    /// resuelve exclusivamente desde el claim <c>sub</c> del access token: no admite
    /// identificadores enviados por el cliente. La cuenta debe estar activa: una cuenta suspendida,
    /// eliminada o inexistente recibe 401, igual que una sin token; un usuario activo sin
    /// restricciones recibe una lista vacía.
    /// </remarks>
    /// <response code="200">Restricciones del usuario autenticado. Puede estar vacía.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    [HttpGet("me/restrictions")]
    [Authorize]
    [ProducesResponseType<IReadOnlyList<CurrentUserRestrictionResponse>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> GetCurrentRestrictions(CancellationToken cancellationToken)
    {
        var query = new GetCurrentUserRestrictionsQuery();

        Result<IReadOnlyList<CurrentUserRestrictionResponse>> result =
            await mediator.Send(query, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemResult();
    }

    /// <summary>
    /// Cambia la contraseña de la persona autenticada.
    /// </summary>
    /// <param name="request">Contraseña actual y nueva contraseña.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <remarks>
    /// Requiere <c>Authorization: Bearer {accessToken}</c>. La identidad se resuelve exclusivamente desde el access
    /// token: no admite identificadores enviados por el cliente. La cuenta debe estar activa y el token debe
    /// acreditar la versión de seguridad vigente. Si el cambio se confirma, TODAS las sesiones anteriores quedan
    /// invalidadas (access y refresh tokens, también los de este dispositivo) y no se emiten tokens nuevos: la
    /// persona debe iniciar sesión de nuevo. Limitado por persona autenticada (429 con <c>Retry-After</c>).
    /// </remarks>
    /// <response code="204">Contraseña cambiada; las sesiones anteriores dejaron de ser válidas.</response>
    /// <response code="400">Contraseña actual incorrecta, nueva contraseña inválida o igual a la actual.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="409">La cuenta cambió mientras se procesaba la solicitud; se puede reintentar.</response>
    /// <response code="429">Demasiados intentos.</response>
    [HttpPatch("me/password")]
    [Authorize]
    [EnableRateLimiting(RateLimitingExtensions.PasswordChangePolicyName)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ChangeCurrentPassword(
        [FromBody] ChangeOwnPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var command = new ChangeOwnPasswordCommand(request.CurrentPassword, request.NewPassword);

        Result result = await mediator.Send(command, cancellationToken);

        return result.IsSuccess
            ? NoContent()
            : result.ToProblemResult();
    }

    /// <summary>
    /// Solicita cambiar el correo de la persona autenticada.
    /// </summary>
    /// <param name="request">Contraseña actual y nuevo correo.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <remarks>
    /// Requiere <c>Authorization: Bearer {accessToken}</c>; la identidad sale solo del token. El correo actual NO cambia: se
    /// envía un código de seis dígitos al NUEVO correo y el cambio se aplica al confirmarlo en
    /// <c>POST /users/me/email-change/confirm</c>. El código nunca se devuelve. Solicitar un cambio nuevo invalida el
    /// anterior. Limitado por persona (429) y, además, por límites persistidos por cuenta (intervalo y tope diario).
    /// Si no se pudo enviar el código, responde 503 y la solicitud queda registrada sin efecto sobre el correo.
    /// </remarks>
    /// <response code="202">Solicitud registrada; el código se envió al nuevo correo.</response>
    /// <response code="400">Contraseña actual incorrecta, correo inválido o igual al actual.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="409">El correo ya está en uso o la cuenta cambió mientras se procesaba la solicitud.</response>
    /// <response code="429">Demasiados intentos o solicitudes.</response>
    /// <response code="503">No se pudo enviar el código.</response>
    [HttpPost("me/email-change/request")]
    [Authorize]
    [EnableRateLimiting(RateLimitingExtensions.EmailChangeRequestPolicyName)]
    [Consumes("application/json")]
    [ProducesResponseType<OwnEmailChangeRequestedResponse>(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> RequestEmailChange(
        [FromBody] RequestOwnEmailChangeRequest request,
        CancellationToken cancellationToken)
    {
        var command = new RequestOwnEmailChangeCommand(request.CurrentPassword, request.NewEmail);

        Result<OwnEmailChangeRequestedResponse> result = await mediator.Send(command, cancellationToken);

        return result.IsSuccess
            ? Accepted(result.Value)
            : result.ToProblemResult();
    }

    /// <summary>
    /// Confirma el cambio de correo de la persona autenticada con el código recibido en el nuevo correo.
    /// </summary>
    /// <param name="request">Código de seis dígitos.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <remarks>
    /// Requiere <c>Authorization: Bearer {accessToken}</c>. Si el código es correcto, vigente y la solicitud sigue ligada a
    /// la versión de seguridad de la cuenta, el correo cambia y queda verificado, y TODAS las sesiones anteriores (access y
    /// refresh tokens, también las de este dispositivo) dejan de ser válidas: no se emiten tokens nuevos y la persona debe
    /// iniciar sesión de nuevo con el nuevo correo. Se avisa al correo anterior (un fallo de ese aviso no revierte el
    /// cambio). Tras 5 intentos fallidos la solicitud se invalida.
    /// </remarks>
    /// <response code="204">Correo cambiado; las sesiones anteriores dejaron de ser válidas.</response>
    /// <response code="400">Código incorrecto, vencido, consumido, agotado o inexistente (respuesta genérica).</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="409">El correo pasó a estar en uso o la cuenta cambió mientras se procesaba la solicitud.</response>
    /// <response code="429">Demasiados intentos.</response>
    [HttpPost("me/email-change/confirm")]
    [Authorize]
    [EnableRateLimiting(RateLimitingExtensions.EmailChangeConfirmPolicyName)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ConfirmEmailChange(
        [FromBody] ConfirmOwnEmailChangeRequest request,
        CancellationToken cancellationToken)
    {
        var command = new ConfirmOwnEmailChangeCommand(request.Code);

        Result result = await mediator.Send(command, cancellationToken);

        return result.IsSuccess
            ? NoContent()
            : result.ToProblemResult();
    }

    /// <summary>
    /// Obtiene un usuario por su identificador.
    /// </summary>
    /// <param name="userId">Identificador único del usuario.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <returns>Detalle completo del usuario.</returns>
    /// <response code="200">Usuario encontrado.</response>
    /// <response code="400">Identificador con formato inválido.</response>
    /// <response code="404">No se encontró el usuario.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="403">El usuario autenticado no es el propietario del recurso.</response>
    [HttpGet("{userId:guid}")]
    [Authorize]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<UserResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid userId, CancellationToken cancellationToken)
    {
        var query = new GetUserByIdQuery(userId);

        Result<UserResponse> result = await mediator.Send(query, cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : result.ToProblemResult();
    }

    /// <summary>
    /// Actualiza el perfil de un usuario.
    /// </summary>
    /// <param name="userId">Identificador único del usuario.</param>
    /// <param name="request">Datos actualizados del perfil.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <remarks>
    /// Reemplaza todos los campos editables del perfil del usuario.
    /// No modifica correo electrónico, contraseña ni estado.
    /// </remarks>
    /// <response code="204">Perfil actualizado correctamente.</response>
    /// <response code="400">Datos de entrada inválidos.</response>
    /// <response code="404">No se encontró el usuario.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="403">El usuario autenticado no es el propietario del recurso.</response>
    [HttpPut("{userId:guid}")]
    [Authorize]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(
        Guid userId,
        [FromBody] UpdateUserRequest request,
        CancellationToken cancellationToken)
    {
        var command = new UpdateUserCommand(
            userId,
            request.Name,
            request.LastName,
            request.Phone,
            request.BirthDate,
            request.PhotoUrl);

        Result result = await mediator.Send(command, cancellationToken);

        return result.IsSuccess
            ? NoContent()
            : result.ToProblemResult();
    }

    /// <summary>
    /// Cambia el correo electrónico de un usuario.
    /// </summary>
    /// <param name="userId">Identificador único del usuario.</param>
    /// <param name="request">Nuevo correo electrónico.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <response code="204">Correo electrónico actualizado correctamente.</response>
    /// <response code="400">Datos de entrada inválidos.</response>
    /// <response code="404">No se encontró el usuario.</response>
    /// <response code="409">Ya existe un usuario con el mismo correo electrónico.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="403">Operación contenida: no está habilitada para ningún usuario.</response>
    [HttpPatch("{userId:guid}/email")]
    [Authorize(Policy = PermissionPolicies.ContainedPolicyName)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ChangeEmail(
        Guid userId,
        [FromBody] ChangeUserEmailRequest request,
        CancellationToken cancellationToken)
    {
        var command = new ChangeUserEmailCommand(userId, request.Email);

        Result result = await mediator.Send(command, cancellationToken);

        return result.IsSuccess
            ? NoContent()
            : result.ToProblemResult();
    }

    /// <summary>
    /// Cambia la contraseña de un usuario.
    /// </summary>
    /// <param name="userId">Identificador único del usuario.</param>
    /// <param name="request">Nueva contraseña.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <response code="204">Contraseña actualizada correctamente.</response>
    /// <response code="400">Datos de entrada inválidos.</response>
    /// <response code="404">No se encontró el usuario.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="403">Operación contenida: no está habilitada para ningún usuario.</response>
    [HttpPatch("{userId:guid}/password")]
    [Authorize(Policy = PermissionPolicies.ContainedPolicyName)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ChangePassword(
        Guid userId,
        [FromBody] ChangeUserPasswordRequest request,
        CancellationToken cancellationToken)
    {
        var command = new ChangeUserPasswordCommand(userId, request.Password);

        Result result = await mediator.Send(command, cancellationToken);

        return result.IsSuccess
            ? NoContent()
            : result.ToProblemResult();
    }

    /// <summary>
    /// Cambia el estado de un usuario.
    /// </summary>
    /// <param name="userId">Identificador único del usuario.</param>
    /// <param name="request">Nuevo estado del usuario.</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    /// <response code="204">Estado actualizado correctamente.</response>
    /// <response code="400">Datos de entrada inválidos.</response>
    /// <response code="404">No se encontró el usuario.</response>
    /// <response code="401">La solicitud no presenta un access token válido o la cuenta no está activa.</response>
    /// <response code="403">El usuario autenticado no tiene el permiso o el alcance necesarios.</response>
    [HttpPatch("{userId:guid}/status")]
    [Authorize(Policy = PermissionCodes.AdminManageUsers)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [Consumes("application/json")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ValidationProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ChangeStatus(
        Guid userId,
        [FromBody] ChangeUserStatusRequest request,
        CancellationToken cancellationToken)
    {
        var command = new ChangeUserStatusCommand(userId, request.Status);

        Result result = await mediator.Send(command, cancellationToken);

        return result.IsSuccess
            ? NoContent()
            : result.ToProblemResult();
    }
}

/// <summary>
/// Datos para crear un usuario.
/// </summary>
/// <param name="Name">Nombre del usuario.</param>
/// <param name="LastName">Apellido del usuario.</param>
/// <param name="Email">Correo electrónico del usuario.</param>
/// <param name="Password">Contraseña del usuario.</param>
/// <param name="Phone">Teléfono de contacto del usuario.</param>
/// <param name="BirthDate">Fecha de nacimiento del usuario.</param>
/// <param name="PhotoUrl">URL de la foto de perfil del usuario.</param>
public sealed record CreateUserRequest(
    string Name,
    string LastName,
    string Email,
    string Password,
    string? Phone,
    DateOnly? BirthDate,
    string? PhotoUrl);

/// <summary>
/// Datos para actualizar el perfil de un usuario.
/// </summary>
/// <param name="Name">Nombre del usuario.</param>
/// <param name="LastName">Apellido del usuario.</param>
/// <param name="Phone">Teléfono de contacto del usuario.</param>
/// <param name="BirthDate">Fecha de nacimiento del usuario.</param>
/// <param name="PhotoUrl">URL de la foto de perfil del usuario.</param>
public sealed record UpdateUserRequest(
    string Name,
    string LastName,
    string? Phone,
    DateOnly? BirthDate,
    string? PhotoUrl);

/// <summary>
/// Datos para cambiar el correo electrónico de un usuario.
/// </summary>
/// <param name="Email">Nuevo correo electrónico.</param>
public sealed record ChangeUserEmailRequest(string Email);

/// <summary>
/// Datos para cambiar la contraseña de un usuario.
/// </summary>
/// <param name="Password">Nueva contraseña.</param>
public sealed record ChangeUserPasswordRequest(string Password);

/// <summary>
/// Datos para solicitar el cambio del correo propio.
/// </summary>
/// <param name="CurrentPassword">Contraseña actual.</param>
/// <param name="NewEmail">Nuevo correo, al que se enviará el código.</param>
public sealed record RequestOwnEmailChangeRequest(string CurrentPassword, string NewEmail);

/// <summary>
/// Datos para confirmar el cambio del correo propio.
/// </summary>
/// <param name="Code">Código de seis dígitos recibido en el nuevo correo.</param>
public sealed record ConfirmOwnEmailChangeRequest(string Code);

/// <summary>
/// Datos para cambiar el estado de un usuario.
/// </summary>
/// <param name="Status">Nuevo estado del usuario.</param>
public sealed record ChangeUserStatusRequest(string Status);

/// <summary>
/// Datos para cambiar la contraseña propia.
/// </summary>
/// <param name="CurrentPassword">Contraseña actual.</param>
/// <param name="NewPassword">Nueva contraseña.</param>
public sealed record ChangeOwnPasswordRequest(string CurrentPassword, string NewPassword);
