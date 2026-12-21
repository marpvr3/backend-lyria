using Lyria.Application.Abstractions.Security;
using Lyria.Domain.Permissions;
using Lyria.Domain.SecurityEvents;
using Microsoft.Extensions.Logging;

namespace Lyria.Application.Common.Authorization;

/// <summary>
/// Registra las denegaciones y los fallos del Gate y del Behavior de autorización (antes de
/// cualquier transacción), limitadas por tasa por actor y tipo. Los 401 no se registran.
/// </summary>
public sealed class AccessAudit(
    ICurrentUser currentUser,
    ISecurityEventRecorder recorder,
    SecurityEventThrottle throttle,
    ILogger<AccessAudit> logger)
{
    public async Task DeniedAsync(string? permissionCode, CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } actor)
        {
            return;
        }

        if (!throttle.TryAcquire(actor, SecurityEventTypes.AccessDenied))
        {
            SecurityEventLog.Throttled(logger, SecurityEventTypes.AccessDenied, actor.Value);
            return;
        }

        await recorder.RecordAsync(
            SecurityEventDraft.Create(
                SecurityEventTypes.AccessDenied,
                SecurityEventOutcome.Denied,
                actor,
                code: SafeCode(permissionCode) ?? "Authorization.Forbidden"),
            cancellationToken);
    }

    public async Task EvaluationFailedAsync(CancellationToken cancellationToken)
    {
        // Un fallo de evaluación puede ser de la propia base de datos: el registro es de mejor
        // esfuerzo y el respaldo son los logs. No se limita la tasa para no ocultar una caída.
        await recorder.RecordAsync(
            SecurityEventDraft.Create(
                SecurityEventTypes.AuthorizationEvaluationFailed,
                SecurityEventOutcome.Failed,
                currentUser.UserId,
                code: "Authorization.EvaluationFailed"),
            cancellationToken);
    }

    // Solo códigos del catálogo: un valor arbitrario nunca llega a la tabla.
    private static string? SafeCode(string? permissionCode) =>
        PermissionCatalog.Contains(permissionCode) ? permissionCode : null;
}
