namespace Lyria.Application.Common.Errors;

public enum ErrorType
{
    Validation,
    NotFound,
    Conflict,
    Forbidden,
    Failure,

    /// <summary>
    /// La solicitud no acredita una identidad válida. Se traduce a 401.
    /// Se agrega al final para no alterar los valores ordinales existentes.
    /// </summary>
    Unauthorized,

    /// <summary>
    /// Se superó un límite de solicitudes persistido por cuenta. Se traduce a 429. Se agrega al final para no alterar
    /// los valores ordinales existentes.
    /// </summary>
    TooManyRequests,

    /// <summary>
    /// Una dependencia externa necesaria (por ejemplo, el envío de correo) no está disponible. Se traduce a 503. Se
    /// agrega al final para no alterar los valores ordinales existentes.
    /// </summary>
    Unavailable,

    /// <summary>
    /// El archivo recibido supera el tamaño máximo permitido. Se traduce a 413. Se agrega al final para no alterar los
    /// valores ordinales existentes.
    /// </summary>
    PayloadTooLarge,

    /// <summary>
    /// El tipo de archivo recibido no está permitido. Se traduce a 415. Se agrega al final para no alterar los valores
    /// ordinales existentes.
    /// </summary>
    UnsupportedMediaType
}
