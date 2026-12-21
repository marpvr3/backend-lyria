using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Services;
using Lyria.Domain.Users;
using Lyria.Domain.Users.PasswordResets;

namespace Lyria.Application.UnitTests.Fakes;

/// <summary>Valores de política del restablecimiento de contraseña.</summary>
internal sealed class FakePasswordResetDefaults : IPasswordResetDefaults
{
    public int ExpirationMinutes { get; set; } = 15;

    public int MaximumFailedAttempts { get; set; } = 5;

    public int RequestCooldownSeconds { get; set; } = 60;

    public int MaximumRequestsPerWindow { get; set; } = 5;

    public int RequestWindowHours { get; set; } = 24;
}

/// <summary>Repositorio de solicitudes de restablecimiento en memoria.</summary>
internal sealed class FakePasswordResetRequestRepository : IPasswordResetRequestRepository
{
    public List<PasswordResetRequest> Requests { get; } = [];

    public void Seed(PasswordResetRequest request) => Requests.Add(request);

    public Task<PasswordResetRequest?> GetPendingAsync(UserId userId, CancellationToken cancellationToken) =>
        Task.FromResult(Requests
            .Where(r => r.UserId == userId && !r.IsUsed && !r.IsRevoked)
            .OrderByDescending(r => r.CreatedAtUtc)
            .FirstOrDefault());
}

/// <summary>Escritor del restablecimiento: registra lo recibido y permite forzar resultados y fallos.</summary>
internal sealed class FakePasswordResetWriter : IPasswordResetWriter
{
    public PasswordResetRequestOutcome RequestOutcome { get; set; } = PasswordResetRequestOutcome.Created;

    public PasswordResetConfirmationOutcome ConfirmOutcome { get; set; } = PasswordResetConfirmationOutcome.Reset;

    public Exception? FailureToThrow { get; set; }

    public int RequestCalls { get; private set; }

    public int ConfirmCalls { get; private set; }

    public int FailedAttemptCalls { get; private set; }

    public PasswordResetRequest? CreatedRequest { get; private set; }

    public string? ReceivedPasswordHash { get; private set; }

    public int? ExpectedSecurityVersion { get; private set; }

    public CancellationToken ReceivedToken { get; private set; }

    public Task<PasswordResetRequestOutcome> RequestAsync(
        User user,
        PasswordResetRequest created,
        int expectedSecurityVersion,
        CancellationToken cancellationToken)
    {
        RequestCalls++;
        CreatedRequest = created;
        ExpectedSecurityVersion = expectedSecurityVersion;
        ReceivedToken = cancellationToken;

        return FailureToThrow is null ? Task.FromResult(RequestOutcome) : throw FailureToThrow;
    }

    public Task<PasswordResetConfirmationOutcome> ConfirmAsync(
        User user,
        PasswordResetRequest request,
        string newPasswordHash,
        int expectedSecurityVersion,
        int maximumFailedAttempts,
        CancellationToken cancellationToken)
    {
        ConfirmCalls++;
        ReceivedPasswordHash = newPasswordHash;
        ExpectedSecurityVersion = expectedSecurityVersion;
        ReceivedToken = cancellationToken;

        return FailureToThrow is null ? Task.FromResult(ConfirmOutcome) : throw FailureToThrow;
    }

    public Task RegisterFailedAttemptAsync(
        PasswordResetRequestId requestId,
        int maximumFailedAttempts,
        CancellationToken cancellationToken)
    {
        FailedAttemptCalls++;

        return Task.CompletedTask;
    }
}
