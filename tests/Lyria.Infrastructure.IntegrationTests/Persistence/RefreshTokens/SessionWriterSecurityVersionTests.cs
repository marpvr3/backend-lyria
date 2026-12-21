using Lyria.Application.Abstractions.Persistence;
using Lyria.Domain.Users;
using Lyria.Domain.Users.RefreshTokens;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.Administration;
using Lyria.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.RefreshTokens;

/// <summary>
/// El inicio de sesión y la rotación comprueban, dentro de su transacción, que la cuenta siga activa con la versión
/// de seguridad que leyó el manejador y que el refresh token presentado siguiera vigente. Se reproducen SECUENCIAS de
/// las carreras (la invalidación se confirma entre la lectura y la escritura); el interleaving real y los bloqueos de
/// SQL Server no se prueban aquí y siguen pendientes.
/// </summary>
public sealed class SessionWriterSecurityVersionTests : IDisposable
{
    private static readonly DateTime UtcNow = new(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);

    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string NewHash() => Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

    private async Task<UserId> SeedActiveUserAsync()
    {
        var user = User.Create(
            UserId.New(), "Ana", "Mora", $"{Guid.NewGuid():N}@example.com", "hash", null, null, null);
        user.MarkEmailAsVerified();
        user.ChangeStatus(UserStatus.Active);

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<User>().Add(user);
        await context.SaveChangesAsync(Token);

        return user.Id;
    }

    private static UserRefreshToken NewSession(UserId userId, string? hash = null) =>
        UserRefreshToken.Create(UserRefreshTokenId.New(), userId, hash ?? NewHash(), UtcNow, UtcNow.AddDays(30));

    private async Task<string> SeedSessionAsync(UserId userId, bool revoked = false)
    {
        UserRefreshToken session = NewSession(userId);

        if (revoked)
        {
            session.Revoke(UtcNow);
        }

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<UserRefreshToken>().Add(session);
        await context.SaveChangesAsync(Token);

        return session.TokenHash;
    }

    private async Task InvalidateAsync(UserId userId)
    {
        await using LyriaDbContext context = _fixture.CreateContext();
        await using var transaction = await context.Database.BeginTransactionAsync(Token);
        await new UserSessionInvalidator(context, TimeProvider.System).InvalidateAsync(userId, null, Token);
        await context.SaveChangesAsync(Token);
        await transaction.CommitAsync(Token);
    }

    private async Task<int> CountSessionsAsync(UserId userId, bool? revoked = null)
    {
        await using LyriaDbContext context = _fixture.CreateContext();

        return await context.Set<UserRefreshToken>().CountAsync(
            t => t.UserId == userId && (revoked == null || (t.RevokedAtUtc != null) == revoked), Token);
    }

    private async Task<SessionWriteOutcome> RotateAsync(
        string previousHash, UserId userId, int expectedVersion, Func<Task>? afterRead = null)
    {
        await using LyriaDbContext context = _fixture.CreateContext();
        UserRefreshToken previous = await context.Set<UserRefreshToken>().SingleAsync(t => t.TokenHash == previousHash, Token);
        previous.Revoke(UtcNow);

        // Lo que ocurre en otra transaccion entre la lectura del manejador y la escritura.
        if (afterRead is not null)
        {
            await afterRead();
        }


        return await new AuthenticationSessionWriter(context).RotateAsync(
            previous, NewSession(userId), expectedVersion, Token);
    }

    // --- Inicio de sesión ---

    [Fact]
    public async Task Login_WithTheCurrentVersion_Commits()
    {
        UserId userId = await SeedActiveUserAsync();

        await using LyriaDbContext context = _fixture.CreateContext();
        User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);
        user.RegisterLastLogin(UtcNow);

        SessionWriteOutcome outcome = await new AuthenticationSessionWriter(context)
            .CompleteLoginAsync(user, NewSession(userId), Token);

        Assert.Equal(SessionWriteOutcome.Committed, outcome);
        Assert.Equal(1, await CountSessionsAsync(userId));
    }

    [Fact]
    public async Task Login_WhenTheAccountWasInvalidatedAfterTheRead_IsSuperseded_NoSessionAndNoLastLogin()
    {
        UserId userId = await SeedActiveUserAsync();

        await using LyriaDbContext context = _fixture.CreateContext();
        User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);
        user.RegisterLastLogin(UtcNow);

        // Entre la lectura del usuario (version 0) y la escritura, otra transaccion invalida las sesiones.
        await InvalidateAsync(userId);

        SessionWriteOutcome outcome = await new AuthenticationSessionWriter(context)
            .CompleteLoginAsync(user, NewSession(userId), Token);

        Assert.Equal(SessionWriteOutcome.Superseded, outcome);
        Assert.Equal(0, await CountSessionsAsync(userId));

        await using LyriaDbContext verification = _fixture.CreateContext();
        Assert.Null((await verification.Set<User>().AsNoTracking().SingleAsync(u => u.Id == userId, Token)).LastLoginAtUtc);
    }

    [Fact]
    public async Task Login_WhenTheAccountWasSuspendedAfterTheRead_IsSuperseded()
    {
        UserId userId = await SeedActiveUserAsync();

        await using LyriaDbContext context = _fixture.CreateContext();
        User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);

        await using (LyriaDbContext other = _fixture.CreateContext())
        {
            await other.Database.ExecuteSqlAsync(
                $"UPDATE Usuarios SET Estado = 'Suspended' WHERE UsuarioId = {userId.Value.ToString().ToUpperInvariant()}", Token);
        }

        SessionWriteOutcome outcome = await new AuthenticationSessionWriter(context)
            .CompleteLoginAsync(user, NewSession(userId), Token);

        Assert.Equal(SessionWriteOutcome.Superseded, outcome);
        Assert.Equal(0, await CountSessionsAsync(userId));
    }

    [Fact]
    public async Task Login_AfterAnInvalidation_WithTheNewVersion_Commits()
    {
        UserId userId = await SeedActiveUserAsync();
        await InvalidateAsync(userId);

        await using LyriaDbContext context = _fixture.CreateContext();
        User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);

        SessionWriteOutcome outcome = await new AuthenticationSessionWriter(context)
            .CompleteLoginAsync(user, NewSession(userId), Token);

        Assert.Equal(1, user.SecurityVersion);
        Assert.Equal(SessionWriteOutcome.Committed, outcome);
    }

    [Fact]
    public async Task Login_WithACancelledToken_PropagatesCancellation_AndCreatesNothing()
    {
        UserId userId = await SeedActiveUserAsync();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await using LyriaDbContext context = _fixture.CreateContext();
        User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AuthenticationSessionWriter(context).CompleteLoginAsync(user, NewSession(userId), cancelled.Token));

        Assert.Equal(0, await CountSessionsAsync(userId));
    }

    // --- Rotación ---

    [Fact]
    public async Task Rotation_WithTheCurrentVersion_Commits_RevokesThePresentedToken_AndCreatesTheNewOne()
    {
        UserId userId = await SeedActiveUserAsync();
        string previous = await SeedSessionAsync(userId);

        SessionWriteOutcome outcome = await RotateAsync(previous, userId, expectedVersion: 0);

        Assert.Equal(SessionWriteOutcome.Committed, outcome);
        Assert.Equal(1, await CountSessionsAsync(userId, revoked: true));
        Assert.Equal(1, await CountSessionsAsync(userId, revoked: false));
    }

    [Fact]
    public async Task Rotation_AfterAMassRevocation_IsSuperseded_NoRefreshTokenSurvives()
    {
        UserId userId = await SeedActiveUserAsync();
        string previous = await SeedSessionAsync(userId);
        SessionWriteOutcome outcome = await RotateAsync(previous, userId, expectedVersion: 0, () => InvalidateAsync(userId));

        Assert.Equal(SessionWriteOutcome.Superseded, outcome);
        Assert.Equal(0, await CountSessionsAsync(userId, revoked: false));
        Assert.Equal(1, await CountSessionsAsync(userId, revoked: true));
    }

    [Fact]
    public async Task Rotation_WhenTheVersionIsStaleButTheTokenIsStillActive_IsSuperseded_AndTheTokenIsNotConsumed()
    {
        UserId userId = await SeedActiveUserAsync();
        string previous = await SeedSessionAsync(userId);

        await using (LyriaDbContext other = _fixture.CreateContext())
        {
            await other.Database.ExecuteSqlAsync(
                $"UPDATE Usuarios SET VersionSeguridad = 1 WHERE UsuarioId = {userId.Value.ToString().ToUpperInvariant()}", Token);
        }

        SessionWriteOutcome outcome = await RotateAsync(previous, userId, expectedVersion: 0);

        Assert.Equal(SessionWriteOutcome.Superseded, outcome);
        Assert.Equal(1, await CountSessionsAsync(userId));
        Assert.Equal(1, await CountSessionsAsync(userId, revoked: false));
    }

    [Fact]
    public async Task Rotation_OfATokenAlreadyRevokedByAConcurrentRotation_IsSuperseded_NoSecondTokenIsCreated()
    {
        UserId userId = await SeedActiveUserAsync();
        string previous = await SeedSessionAsync(userId);

        // Dos refrescos concurrentes con el mismo token: ambos lo leyeron activo; el interno confirma primero.
        SessionWriteOutcome inner = SessionWriteOutcome.Superseded;
        SessionWriteOutcome second = await RotateAsync(
            previous, userId, 0, async () => inner = await RotateAsync(previous, userId, 0));

        Assert.Equal(SessionWriteOutcome.Committed, inner);

        Assert.Equal(SessionWriteOutcome.Superseded, second);
        Assert.Equal(1, await CountSessionsAsync(userId, revoked: false));
    }

    [Fact]
    public async Task Rotation_OfASuspendedAccount_IsSuperseded()
    {
        UserId userId = await SeedActiveUserAsync();
        string previous = await SeedSessionAsync(userId);

        await using (LyriaDbContext other = _fixture.CreateContext())
        {
            await other.Database.ExecuteSqlAsync(
                $"UPDATE Usuarios SET Estado = 'Suspended' WHERE UsuarioId = {userId.Value.ToString().ToUpperInvariant()}", Token);
        }

        Assert.Equal(SessionWriteOutcome.Superseded, await RotateAsync(previous, userId, 0));
        Assert.Equal(1, await CountSessionsAsync(userId, revoked: false));
    }

    [Fact]
    public async Task Rotation_WithACancelledToken_PropagatesCancellation_AndChangesNothing()
    {
        UserId userId = await SeedActiveUserAsync();
        string previous = await SeedSessionAsync(userId);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await using LyriaDbContext context = _fixture.CreateContext();
        UserRefreshToken token = await context.Set<UserRefreshToken>().SingleAsync(t => t.TokenHash == previous, Token);
        token.Revoke(UtcNow);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new AuthenticationSessionWriter(context).RotateAsync(token, NewSession(userId), 0, cancelled.Token));

        Assert.Equal(1, await CountSessionsAsync(userId, revoked: false));
    }

    [Fact]
    public async Task Logout_StillRevokesASingleToken_WithoutTouchingTheAccountVersion()
    {
        UserId userId = await SeedActiveUserAsync();
        string first = await SeedSessionAsync(userId);
        await SeedSessionAsync(userId);

        await using (LyriaDbContext context = _fixture.CreateContext())
        {
            UserRefreshToken token = await context.Set<UserRefreshToken>().SingleAsync(t => t.TokenHash == first, Token);
            token.Revoke(UtcNow);
            await new AuthenticationSessionWriter(context).RevokeAsync(token, Token);
        }

        Assert.Equal(1, await CountSessionsAsync(userId, revoked: true));
        Assert.Equal(1, await CountSessionsAsync(userId, revoked: false));

        await using LyriaDbContext verification = _fixture.CreateContext();
        Assert.Equal(0, (await verification.Set<User>().AsNoTracking().SingleAsync(u => u.Id == userId, Token)).SecurityVersion);
    }
}
