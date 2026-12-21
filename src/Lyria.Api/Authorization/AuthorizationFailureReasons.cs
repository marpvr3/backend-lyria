namespace Lyria.Api.Authorization;

internal static class AuthorizationFailureReasons
{
    /// <summary>
    /// La identidad del token ya no es válida para operar: la cuenta no está activa. La respuesta
    /// es 401, no 403.
    /// </summary>
    public const string AccountNotActive = "Lyria.AccountNotActive";
}
