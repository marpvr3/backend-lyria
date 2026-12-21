using Lyria.Domain.Permissions;
using Microsoft.AspNetCore.Authorization;

namespace Lyria.Api.Authorization;

/// <summary>
/// Registro explícito de las políticas de autorización, una por permiso del catálogo.
/// </summary>
/// <remarks>
/// Una política exige un usuario autenticado y el requisito de permiso. No se define una política
/// global ni se autoriza por nombre de rol; un código que no está en el catálogo no tiene
/// política. Que una política exista no protege ningún endpoint: cada endpoint declara la suya.
/// </remarks>
public static class PermissionPolicies
{
    /// <summary>
    /// Política de las operaciones contenidas: exige autenticación y nunca se satisface, de modo que
    /// un usuario anónimo recibe 401 y uno autenticado 403. No es un permiso del catálogo ni lo
    /// reemplaza: marca una operación que no está habilitada para nadie hasta que exista el flujo
    /// seguro que la sustituya.
    /// </summary>
    public const string ContainedPolicyName = "Lyria.Contained";

    public static void Register(AuthorizationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.AddPolicy(ContainedPolicyName, policy => policy
            .RequireAuthenticatedUser()
            .RequireAssertion(_ => false));

        foreach (PermissionDefinition definition in PermissionCatalog.All)
        {
            options.AddPolicy(definition.Code, policy => policy
                .RequireAuthenticatedUser()
                .AddRequirements(new PermissionRequirement(definition.Code)));
        }
    }
}
