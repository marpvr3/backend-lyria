using System.Diagnostics.CodeAnalysis;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.SecurityEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Lyria.Infrastructure.Persistence.Administration;

/// <summary>
/// Escribe eventos de seguridad con un contexto, una conexión y una transacción implícita
/// independientes de la operación principal, de modo que un rollback de esta no los elimine.
/// Es de mejor esfuerzo: nunca lanza y, si falla, anota el mismo contenido en los logs.
/// </summary>
internal sealed class SecurityEventRecorder(
    DbContextOptions<LyriaDbContext> options,
    TimeProvider timeProvider,
    ILogger<SecurityEventRecorder> logger)
    : ISecurityEventRecorder
{
    /// <summary>Tiempo máximo del registro independiente; no depende del token de la solicitud.</summary>
    internal static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "El registro es de mejor esfuerzo: ningun fallo de auditoria debe alterar la respuesta ni conceder acceso.")]
    public async Task RecordAsync(SecurityEventDraft draft, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);

        // La denegación de una petición cancelada también debe quedar registrada: se usa un plazo
        // propio en lugar del token de la solicitud.
        using var timeout = new CancellationTokenSource(WriteTimeout);

        try
        {
            SecurityEvent securityEvent = SecurityEventFactory.Create(draft, timeProvider);

            await using var context = new LyriaDbContext(options, timeProvider);
            context.Set<SecurityEvent>().Add(securityEvent);
            await context.SaveChangesAsync(timeout.Token);
        }
        catch (Exception exception)
        {
            SecurityEventLog.WriteFailed(
                logger,
                draft.EventType,
                draft.Outcome.ToString(),
                draft.ActorUserId?.Value,
                draft.ResourceType,
                draft.ResourceId,
                draft.Code,
                draft.Detail,
                exception.GetType().Name);
        }
    }
}

/// <summary>
/// Construye la entidad <see cref="SecurityEvent"/> a partir de un borrador controlado. La
/// correlación queda en <c>NULL</c>: no existe un mecanismo confiable de identificador de
/// correlación en el código.
/// </summary>
internal static class SecurityEventFactory
{
    public static SecurityEvent Create(SecurityEventDraft draft, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(timeProvider);

        return SecurityEvent.Create(
            SecurityEventId.New(),
            timeProvider.GetUtcNow().UtcDateTime,
            draft.EventType,
            draft.Outcome,
            draft.ActorUserId,
            databaseOperator: null,
            draft.ResourceType,
            draft.ResourceId,
            draft.Code,
            draft.Detail,
            correlationId: null);
    }
}
