using Microsoft.AspNetCore.Authorization;

namespace Lyria.Api.Authorization;

public static class AuthorizationServiceCollectionExtensions
{
    /// <summary>
    /// Registra las políticas por permiso y su manejador. No protege ningún endpoint por sí
    /// solo: cada endpoint declara la política que exige. No se define una política global.
    /// </summary>
    public static IServiceCollection AddLyriaAuthorization(this IServiceCollection services)
    {
        services.AddAuthorization(PermissionPolicies.Register);

        services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, LyriaAuthorizationMiddlewareResultHandler>();

        return services;
    }
}
