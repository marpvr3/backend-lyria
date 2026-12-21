using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Services;
using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;

namespace Lyria.Application.UnitTests.Fakes;

/// <summary>Valores de política del cambio de correo.</summary>
internal sealed class FakeEmailChangeDefaults : IEmailChangeDefaults
{
    public int ExpirationMinutes { get; set; } = 15;

    public int MaximumFailedAttempts { get; set; } = 5;

    public int RequestCooldownSeconds { get; set; } = 60;

    public int MaximumRequestsPerWindow { get; set; } = 5;

    public int RequestWindowHours { get; set; } = 24;
}

/// <summary>Repositorio de solicitudes de cambio de correo en memoria.</summary>
internal sealed class FakeEmailChangeRequestRepository : IEmailChangeRequestRepository
{
    public List<EmailChangeRequest> Requests { get; } = [];

    public void Seed(EmailChangeRequest request) => Requests.Add(request);

    public Task<EmailChangeRequest?> GetPendingAsync(UserId userId, CancellationToken cancellationToken) =>
        Task.FromResult(Requests
            .Where(r => r.UserId == userId && !r.IsUsed && !r.IsRevoked)
            .OrderByDescending(r => r.CreatedAtUtc)
            .FirstOrDefault());

    public Task<DateTime?> GetLastCreatedAtUtcAsync(UserId userId, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.Where(r => r.UserId == userId).Select(r => (DateTime?)r.CreatedAtUtc).Max());

    public Task<int> CountCreatedSinceAsync(UserId userId, DateTime sinceUtc, CancellationToken cancellationToken) =>
        Task.FromResult(Requests.Count(r => r.UserId == userId && r.CreatedAtUtc >= sinceUtc));
}

/// <summary>Escritor del cambio de correo: registra lo recibido y permite forzar resultados y fallos.</summary>
internal sealed class FakeEmailChangeWriter : IEmailChangeWriter
{
    public EmailChangeRequestOutcome RequestOutcome { get; set; } = EmailChangeRequestOutcome.Created;

    public EmailChangeConfirmationOutcome ConfirmOutcome { get; set; } = EmailChangeConfirmationOutcome.Changed;

    public Exception? FailureToThrow { get; set; }

    public int RequestCalls { get; private set; }

    public int ConfirmCalls { get; private set; }

    public int FailedAttemptCalls { get; private set; }

    public EmailChangeRequest? CreatedRequest { get; private set; }

    public int? ExpectedSecurityVersion { get; private set; }

    public CancellationToken ReceivedToken { get; private set; }

    public Task<EmailChangeRequestOutcome> RequestAsync(
        User user,
        EmailChangeRequest created,
        int expectedSecurityVersion,
        CancellationToken cancellationToken)
    {
        RequestCalls++;
        CreatedRequest = created;
        ExpectedSecurityVersion = expectedSecurityVersion;
        ReceivedToken = cancellationToken;

        return FailureToThrow is null ? Task.FromResult(RequestOutcome) : throw FailureToThrow;
    }

    public Task<EmailChangeConfirmationOutcome> ConfirmAsync(
        User user,
        EmailChangeRequest request,
        int expectedSecurityVersion,
        int maximumFailedAttempts,
        CancellationToken cancellationToken)
    {
        ConfirmCalls++;
        ExpectedSecurityVersion = expectedSecurityVersion;
        ReceivedToken = cancellationToken;

        return FailureToThrow is null ? Task.FromResult(ConfirmOutcome) : throw FailureToThrow;
    }

    public Task RegisterFailedAttemptAsync(
        EmailChangeRequestId requestId,
        int maximumFailedAttempts,
        CancellationToken cancellationToken)
    {
        FailedAttemptCalls++;

        return Task.CompletedTask;
    }
}
