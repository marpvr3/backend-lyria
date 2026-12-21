using Lyria.Application.Abstractions.Security;

namespace Lyria.Application.UnitTests.Fakes;

/// <summary>
/// Evaluador con un resultado fijo (o que falla). Solo para probar manejadores que consultan el
/// evaluador; las decisiones reales se prueban con el evaluador real.
/// </summary>
internal sealed class FixedPermissionEvaluator(AuthorizationOutcome outcome) : IPermissionEvaluator
{
    public Exception? Failure { get; init; }

    public int Calls { get; private set; }

    public ValueTask<AuthorizationOutcome> EvaluateAccessAsync(string permissionCode, CancellationToken cancellationToken) =>
        Evaluate();

    public ValueTask<AuthorizationOutcome> EvaluateAsync(AccessRequirement required, CancellationToken cancellationToken) =>
        Evaluate();

    private ValueTask<AuthorizationOutcome> Evaluate()
    {
        Calls++;

        return Failure is null ? new ValueTask<AuthorizationOutcome>(outcome) : throw Failure;
    }
}
