using Lyria.Application.Abstractions.Persistence;
using Lyria.Domain.Users;

namespace Lyria.Application.UnitTests.Fakes;

/// <summary>
/// Doble del escritor del cambio de contraseña: registra lo recibido y permite forzar un resultado o un fallo.
/// </summary>
internal sealed class FakePasswordChangeWriter : IPasswordChangeWriter
{
    public Exception? FailureToThrow { get; set; }

    public PasswordChangeOutcome Outcome { get; set; } = PasswordChangeOutcome.Changed;

    public int Calls { get; private set; }

    public User? User { get; private set; }

    public string? NewPasswordHash { get; private set; }

    public int? ExpectedSecurityVersion { get; private set; }

    public string? HashAtTheTimeOfTheCall { get; private set; }

    public CancellationToken ReceivedToken { get; private set; }

    public Task<PasswordChangeOutcome> ChangeAsync(
        User user,
        string newPasswordHash,
        int expectedSecurityVersion,
        CancellationToken cancellationToken)
    {
        Calls++;
        User = user;
        NewPasswordHash = newPasswordHash;
        ExpectedSecurityVersion = expectedSecurityVersion;
        HashAtTheTimeOfTheCall = user.PasswordHash;
        ReceivedToken = cancellationToken;

        return FailureToThrow is null ? Task.FromResult(Outcome) : throw FailureToThrow;
    }
}
