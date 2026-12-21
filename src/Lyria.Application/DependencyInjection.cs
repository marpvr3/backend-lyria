using FluentValidation;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Behaviors;
using Lyria.Application.Features.Media;
using Mediator;
using Microsoft.Extensions.DependencyInjection;

namespace Lyria.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddValidatorsFromAssembly(
            typeof(DependencyInjection).Assembly,
            includeInternalTypes: true);

        // Las concesiones de permisos se leen una vez por solicitud y se reutilizan dentro de ella
        // (ciclo de vida Scoped); no se conservan entre solicitudes.
        services.AddScoped<IPermissionEvaluator, PermissionEvaluator>();

        // Auditoría de denegaciones y fallos del Gate y del Behavior. El limitador solo decide si un
        // rechazo se anota en EventosSeguridad; no interviene en ninguna decisión de autorización.
        services.AddSingleton<SecurityEventThrottle>();
        services.AddScoped<AccessAudit>();

        // Validación común de la carga de imágenes (logo y galería).
        services.AddScoped<ImageUploadValidator>();

        // La autorización se registra antes que la validación para que se ejecute primero: quien
        // no está autorizado no debe conocer las reglas de validación de la operación.
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(AuthorizationBehavior<,>));
        services.AddTransient(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));

        return services;
    }
}
