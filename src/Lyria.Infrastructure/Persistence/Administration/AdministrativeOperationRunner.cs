using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Errors;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.Authentication;
using Lyria.Domain.Permissions;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Infrastructure.Persistence.ReadServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Lyria.Infrastructure.Persistence.Administration;

/// <summary>
/// Describe la operación para el evento de seguridad: tipo, recurso objetivo y detalle controlado.
/// </summary>
internal sealed record OperationDescriptor(string EventType, string ResourceType, Guid? ResourceId);

/// <summary>
/// Estado que el cuerpo de una operación recibe dentro de la transacción ya coordinada.
/// </summary>
internal sealed class OperationContext(
    UserId actor,
    UserPermissionGrants actorGrants,
    CancellationToken cancellationToken)
{
    public UserId Actor { get; } = actor;

    /// <summary>Concesiones del actor leídas dentro de la transacción, no las de la petición.</summary>
    public UserPermissionGrants ActorGrants { get; } = actorGrants;

    public CancellationToken CancellationToken { get; } = cancellationToken;

    /// <summary>Detalle controlado del evento; lo completa el cuerpo con una plantilla.</summary>
    public string? Detail { get; set; }

    /// <summary>Recurso resultante (por ejemplo, la asignación creada) para el evento de éxito.</summary>
    public Guid? ResourceId { get; set; }
}

/// <summary>
/// Ejecuta una operación administrativa con la coordinación aprobada: estrategia de ejecución,
/// transacción explícita, bloqueo común adquirido antes de cualquier lectura o escritura, nueva
/// lectura de las concesiones del actor dentro de la transacción, comprobación del permiso
/// exigido, evento de éxito en la misma transacción y evento de denegación o fallo después del
/// rollback, mediante una conexión independiente.
/// </summary>
internal sealed class AdministrativeOperationRunner(
    LyriaDbContext dbContext,
    IAdministrativeLock administrativeLock,
    ISecurityEventRecorder recorder,
    TimeProvider timeProvider)
{
    public async Task<Result<T>> RunAsync<T>(
        OperationDescriptor operation,
        UserId actor,
        string requiredPermissionCode,
        Func<OperationContext, Task<Result<T>>> body,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(body);

        Result<T>? result = null;
        SecurityEventDraft? afterRollback = null;

        IExecutionStrategy strategy = dbContext.Database.CreateExecutionStrategy();

        try
        {
            await strategy.ExecuteAsync(async () =>
            {
                // Un reintento de la estrategia no debe arrastrar entidades de un intento previo.
                dbContext.ChangeTracker.Clear();
                result = null;
                afterRollback = null;

                await using IDbContextTransaction transaction =
                    await dbContext.Database.BeginTransactionAsync(cancellationToken);

                try
                {
                    var context = await PrepareAsync(actor, requiredPermissionCode, cancellationToken);

                    if (context.Failure is { } failure)
                    {
                        result = Result.Failure<T>(failure);
                    }
                    else
                    {
                        result = await body(context.Operation!);
                    }

                    if (result.IsSuccess)
                    {
                        OperationContext operationContext = context.Operation!;

                        dbContext.Set<SecurityEvent>().Add(SecurityEventFactory.Create(
                            SecurityEventDraft.Create(
                                operation.EventType,
                                SecurityEventOutcome.Succeeded,
                                actor,
                                operation.ResourceType,
                                operationContext.ResourceId ?? operation.ResourceId,
                                code: null,
                                detail: operationContext.Detail),
                            timeProvider));

                        await dbContext.SaveChangesAsync(cancellationToken);
                        await transaction.CommitAsync(cancellationToken);
                        return;
                    }

                    await transaction.RollbackAsync(CancellationToken.None);
                    dbContext.ChangeTracker.Clear();

                    afterRollback = DescribeRejection(operation, actor, result.Error, context.Operation?.Detail);
                }
                catch
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    dbContext.ChangeTracker.Clear();
                    throw;
                }
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // El registro del fallo es de mejor esfuerzo (nunca lanza) y la excepción original
            // se propaga sin enmascararse.
            await recorder.RecordAsync(FailureDraft(operation, actor), CancellationToken.None);
            throw;
        }

        if (afterRollback is not null)
        {
            // Fuera de la transacción revertida: contexto y conexión independientes.
            await recorder.RecordAsync(afterRollback, cancellationToken);
        }

        return result!;
    }

    private static SecurityEventDraft FailureDraft(OperationDescriptor operation, UserId actor)
    {
        return SecurityEventDraft.Create(
            operation.EventType,
            SecurityEventOutcome.Failed,
            actor,
            operation.ResourceType,
            operation.ResourceId,
            code: "Authorization.OperationFailed");
    }

    private async Task<PreparedOperation> PrepareAsync(
        UserId actor,
        string requiredPermissionCode,
        CancellationToken cancellationToken)
    {
        try
        {
            // El bloqueo se adquiere primero: fija el orden y asegura que las lecturas siguientes
            // vean todo lo confirmado por las operaciones que lo tenían.
            await administrativeLock.AcquireAsync(
                dbContext, AdministrativeLockMode.Exclusive, cancellationToken);
        }
        catch (AdministrativeLockException exception) when (exception.IsBusy)
        {
            return PreparedOperation.Rejected(AuthorizationErrors.OperationBusy());
        }

        // Las concesiones del actor se vuelven a leer aquí: las de la evaluación inicial de la
        // petición pueden estar desactualizadas por una operación concurrente.
        UserPermissionGrants grants =
            await new AuthorizationReadService(dbContext).GetUserGrantsAsync(actor, cancellationToken);

        if (!grants.IsActive)
        {
            return PreparedOperation.Rejected(AuthenticationErrors.NotAuthenticated());
        }

        PermissionDefinition? required = PermissionCatalog.Find(requiredPermissionCode);

        if (!PermissionGrantRules.HasEffectiveGrant(grants.Grants, required))
        {
            return PreparedOperation.Rejected(AuthorizationErrors.Forbidden());
        }

        return PreparedOperation.Ready(new OperationContext(actor, grants, cancellationToken));
    }

    /// <summary>
    /// Solo las guardas y los fallos de coordinación generan evento. Los 401, los 404 y las
    /// validaciones de entrada no se registran.
    /// </summary>
    private static SecurityEventDraft? DescribeRejection(
        OperationDescriptor operation,
        UserId actor,
        Error error,
        string? detail)
    {
        if (!error.Code.StartsWith("Authorization.", StringComparison.Ordinal))
        {
            return null;
        }

        SecurityEventOutcome outcome =
            error.Code is "Authorization.OperationBusy" or "Authorization.EvaluationFailed"
                ? SecurityEventOutcome.Failed
                : SecurityEventOutcome.Denied;

        return SecurityEventDraft.Create(
            operation.EventType,
            outcome,
            actor,
            operation.ResourceType,
            operation.ResourceId,
            error.Code,
            detail);
    }

    private sealed record PreparedOperation(OperationContext? Operation, Error? Failure)
    {
        public static PreparedOperation Ready(OperationContext context) => new(context, null);

        public static PreparedOperation Rejected(Error error) => new(null, error);
    }
}
