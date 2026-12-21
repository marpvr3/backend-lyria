using Lyria.Application.Abstractions.Persistence;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.RefreshTokens;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.Administration;
using Lyria.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.RefreshTokens;

/// <summary>
/// Cambio de contraseña propio sobre SQLite: atomicidad (hash, versión, revocación de todos los refresh tokens y
/// eventos), reversión ante fallos y reproducción de las SECUENCIAS de las carreras (lectura obsoleta de la contraseña
/// actual, dos cambios, login, suspensión). SQLite no demuestra el aislamiento ni los bloqueos de SQL Server: el
/// interleaving real sigue pendiente.
/// </summary>
public sealed class PasswordChangeWriterTests : IDisposable
{
    private const string OldHash = "hash-antiguo";
    private const string NewHash = "hash-nuevo";
    private static readonly DateTime UtcNow = new(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);

    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private async Task<UserId> SeedActiveUserAsync(string hash = OldHash)
    {
        var user = User.Create(
            UserId.New(), "Ana", "Mora", $"{Guid.NewGuid():N}@example.com", hash, null, null, null);
        user.MarkEmailAsVerified();
        user.ChangeStatus(UserStatus.Active);

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<User>().Add(user);
        await context.SaveChangesAsync(Token);

        return user.Id;
    }

    private async Task SeedTokenAsync(UserId userId)
    {
        var token = UserRefreshToken.Create(
            UserRefreshTokenId.New(), userId, Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), UtcNow, UtcNow.AddDays(30));

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<UserRefreshToken>().Add(token);
        await context.SaveChangesAsync(Token);
    }

    private static PasswordChangeWriter CreateWriter(LyriaDbContext context) =>
        new(context, new UserSessionInvalidator(context, TimeProvider.System), TimeProvider.System);

    private async Task<(string Hash, int Version, UserStatus Status)> ReadAsync(UserId userId)
    {
        await using LyriaDbContext context = _fixture.CreateContext();
        User user = await context.Set<User>().AsNoTracking().SingleAsync(u => u.Id == userId, Token);

        return (user.PasswordHash, user.SecurityVersion, user.Status);
    }

    private async Task<int> ActiveTokensAsync(UserId userId)
    {
        await using LyriaDbContext context = _fixture.CreateContext();

        return await context.Set<UserRefreshToken>().CountAsync(t => t.UserId == userId && t.RevokedAtUtc == null, Token);
    }

    private async Task<List<SecurityEvent>> EventsAsync()
    {
        await using LyriaDbContext context = _fixture.CreateContext();

        return await context.Set<SecurityEvent>().AsNoTracking().ToListAsync(Token);
    }

    private async Task<PasswordChangeOutcome> ChangeAsync(UserId userId, string newHash = NewHash, int version = 0, Func<Task>? afterRead = null, CancellationToken? token = null)
    {
        await using LyriaDbContext context = _fixture.CreateContext();
        User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);

        // Lo que ocurre en otra transaccion entre la lectura del manejador y la escritura.
        if (afterRead is not null)
        {
            await afterRead();
        }

        return await CreateWriter(context).ChangeAsync(user, newHash, version, token ?? Token);
    }

    private async Task SqlAsync(FormattableString sql)
    {
        await using LyriaDbContext context = _fixture.CreateContext();
        await context.Database.ExecuteSqlAsync(sql, Token);
    }

    private async Task InvalidateAsync(UserId userId)
    {
        await using LyriaDbContext context = _fixture.CreateContext();
        await using var transaction = await context.Database.BeginTransactionAsync(Token);
        await new UserSessionInvalidator(context, TimeProvider.System).InvalidateAsync(userId, null, Token);
        await context.SaveChangesAsync(Token);
        await transaction.CommitAsync(Token);
    }

    private static string Key(UserId userId) => userId.Value.ToString().ToUpperInvariant();

    // --- Atomicidad ---

    [Fact]
    public async Task AChange_UpdatesTheHash_RaisesTheVersion_RevokesEveryRefreshToken_AndRecordsBothEvents()
    {
        UserId userId = await SeedActiveUserAsync();
        UserId bystander = await SeedActiveUserAsync();
        await SeedTokenAsync(userId);
        await SeedTokenAsync(userId);
        await SeedTokenAsync(bystander);

        PasswordChangeOutcome outcome = await ChangeAsync(userId);

        Assert.Equal(PasswordChangeOutcome.Changed, outcome);
        Assert.Equal((NewHash, 1, UserStatus.Active), await ReadAsync(userId));
        Assert.Equal(0, await ActiveTokensAsync(userId));
        Assert.Equal(1, await ActiveTokensAsync(bystander));
        Assert.Equal(OldHash, (await ReadAsync(bystander)).Hash);
        Assert.Equal(0, (await ReadAsync(bystander)).Version);

        List<SecurityEvent> events = await EventsAsync();
        Assert.Equal(2, events.Count);
        SecurityEvent changed = Assert.Single(events, e => e.EventType == SecurityEventTypes.PasswordChanged);
        Assert.Equal(SecurityEventOutcome.Succeeded, changed.Outcome);
        Assert.Equal(userId, changed.ActorUserId);
        Assert.Equal("sessionsRevoked=2", changed.Detail);
        Assert.Single(events, e => e.EventType == SecurityEventTypes.SessionsRevoked);
    }

    [Fact]
    public async Task TheEvents_NeverContainPasswordsHashesOrTokens()
    {
        UserId userId = await SeedActiveUserAsync();
        await SeedTokenAsync(userId);

        await ChangeAsync(userId);

        foreach (SecurityEvent securityEvent in await EventsAsync())
        {
            string text = $"{securityEvent.Detail}{securityEvent.Code}{securityEvent.ResourceType}";

            Assert.DoesNotContain(NewHash, text, StringComparison.Ordinal);
            Assert.DoesNotContain(OldHash, text, StringComparison.Ordinal);
            Assert.DoesNotContain("hash", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task AChangeOfAnAccountWithoutSessions_StillRaisesTheVersion()
    {
        UserId userId = await SeedActiveUserAsync();

        Assert.Equal(PasswordChangeOutcome.Changed, await ChangeAsync(userId));
        Assert.Equal(1, (await ReadAsync(userId)).Version);
    }

    // --- Carreras: la escritura efectiva revalida la contraseña, la versión y la cuenta ---

    [Fact]
    public async Task AVerificationBasedOnAStaleRead_IsSuperseded_WhenAnotherChangeAlreadyCommitted()
    {
        UserId userId = await SeedActiveUserAsync();
        await SeedTokenAsync(userId);

        // Dos solicitudes verificaron la MISMA contraseña anterior; la del cierre confirma primero.
        PasswordChangeOutcome second = PasswordChangeOutcome.Changed;
        PasswordChangeOutcome first = await ChangeAsync(
            userId, "hash-del-segundo", afterRead: async () => second = await ChangeAsync(userId, "hash-del-primero"));

        Assert.Equal(PasswordChangeOutcome.Changed, second);
        Assert.Equal(PasswordChangeOutcome.Superseded, first);
        Assert.Equal(("hash-del-primero", 1, UserStatus.Active), await ReadAsync(userId));
        Assert.Equal(0, await ActiveTokensAsync(userId));
        Assert.Equal(2, (await EventsAsync()).Count);
    }

    [Fact]
    public async Task IfTheHashChangedAfterTheVerification_NothingIsWritten_EvenWithTheSameVersion()
    {
        UserId userId = await SeedActiveUserAsync();
        await SeedTokenAsync(userId);

        // Un rehash del login (mismo usuario y version, otro hash) entre la verificacion y la escritura.
        PasswordChangeOutcome outcome = await ChangeAsync(
            userId, afterRead: () => SqlAsync($"UPDATE Usuarios SET HashContrasena = 'hash-rehash' WHERE UsuarioId = {Key(userId)}"));

        Assert.Equal(PasswordChangeOutcome.Superseded, outcome);
        Assert.Equal(("hash-rehash", 0, UserStatus.Active), await ReadAsync(userId));
        Assert.Equal(1, await ActiveTokensAsync(userId));
        Assert.Empty(await EventsAsync());
    }

    [Fact]
    public async Task AnInvalidationBetweenTheReadAndTheWrite_SupersedesTheChange()
    {
        UserId userId = await SeedActiveUserAsync();
        await SeedTokenAsync(userId);

        PasswordChangeOutcome outcome = await ChangeAsync(userId, afterRead: () => InvalidateAsync(userId));

        Assert.Equal(PasswordChangeOutcome.Superseded, outcome);
        Assert.Equal((OldHash, 1, UserStatus.Active), await ReadAsync(userId));
    }

    [Fact]
    public async Task ATokenThatAccreditsAnOlderVersion_CannotChangeThePassword_EvenIfTheHashMatches()
    {
        UserId userId = await SeedActiveUserAsync();
        await InvalidateAsync(userId);

        PasswordChangeOutcome outcome = await ChangeAsync(userId, version: 0);

        Assert.Equal(PasswordChangeOutcome.Superseded, outcome);
        Assert.Equal((OldHash, 1, UserStatus.Active), await ReadAsync(userId));
    }

    [Fact]
    public async Task ASuspensionBetweenTheReadAndTheWrite_SupersedesTheChange()
    {
        UserId userId = await SeedActiveUserAsync();
        await SeedTokenAsync(userId);

        PasswordChangeOutcome outcome = await ChangeAsync(
            userId, afterRead: () => SqlAsync($"UPDATE Usuarios SET Estado = 'Suspended' WHERE UsuarioId = {Key(userId)}"));

        Assert.Equal(PasswordChangeOutcome.Superseded, outcome);
        Assert.Equal(OldHash, (await ReadAsync(userId)).Hash);
        Assert.Equal(1, await ActiveTokensAsync(userId));
    }

    [Fact]
    public async Task ALoginThatReadBeforeTheChange_IsSuperseded_AndCannotRevivePasswordOrSession()
    {
        UserId userId = await SeedActiveUserAsync();

        await using LyriaDbContext loginContext = _fixture.CreateContext();
        User stale = await loginContext.Set<User>().SingleAsync(u => u.Id == userId, Token);
        stale.RegisterLastLogin(UtcNow);

        Assert.Equal(PasswordChangeOutcome.Changed, await ChangeAsync(userId));

        SessionWriteOutcome login = await new AuthenticationSessionWriter(loginContext).CompleteLoginAsync(
            stale,
            UserRefreshToken.Create(UserRefreshTokenId.New(), userId, new string('a', 64), UtcNow, UtcNow.AddDays(30)),
            Token);

        Assert.Equal(SessionWriteOutcome.Superseded, login);
        Assert.Equal(0, await ActiveTokensAsync(userId));
        Assert.Equal((NewHash, 1, UserStatus.Active), await ReadAsync(userId));
    }

    [Fact]
    public async Task ARefreshThatReadBeforeTheChange_IsSuperseded_NoRefreshTokenSurvives()
    {
        UserId userId = await SeedActiveUserAsync();
        await SeedTokenAsync(userId);

        await using LyriaDbContext refreshContext = _fixture.CreateContext();
        UserRefreshToken presented = await refreshContext.Set<UserRefreshToken>().SingleAsync(t => t.UserId == userId, Token);
        presented.Revoke(UtcNow);

        Assert.Equal(PasswordChangeOutcome.Changed, await ChangeAsync(userId));

        SessionWriteOutcome refresh = await new AuthenticationSessionWriter(refreshContext).RotateAsync(
            presented,
            UserRefreshToken.Create(UserRefreshTokenId.New(), userId, new string('b', 64), UtcNow, UtcNow.AddDays(30)),
            0,
            Token);

        Assert.Equal(SessionWriteOutcome.Superseded, refresh);
        Assert.Equal(0, await ActiveTokensAsync(userId));
    }

    // --- Credenciales reales tras el cambio ---

    [Fact]
    public async Task WithTheRealHasher_TheNewPasswordVerifies_TheOldOneFails_AndNoRefreshTokenIsLeft()
    {
        var hasher = new Lyria.Infrastructure.Security.PasswordHasher();
        UserId userId = await SeedActiveUserAsync(hasher.Hash("Actual-1234"));
        await SeedTokenAsync(userId);

        Assert.Equal(PasswordChangeOutcome.Changed, await ChangeAsync(userId, hasher.Hash("Nueva-5678")));

        (string hash, int version, _) = await ReadAsync(userId);
        Assert.NotEqual(Lyria.Application.Abstractions.Security.PasswordVerificationOutcome.Failed, hasher.Verify(hash, "Nueva-5678"));
        Assert.Equal(Lyria.Application.Abstractions.Security.PasswordVerificationOutcome.Failed, hasher.Verify(hash, "Actual-1234"));
        Assert.Equal(1, version);
        Assert.Equal(0, await ActiveTokensAsync(userId));
        Assert.DoesNotContain("Nueva-5678", hash, StringComparison.Ordinal);
    }

    // --- Reversión ---

    private async Task InstallTriggerAsync(string table, string operation)
    {
        // Sentencias literales: solo hay dos disparadores posibles en estas pruebas.
        string sql = (table, operation) switch
        {
            ("UsuarioRefreshTokens", "UPDATE") =>
                "CREATE TRIGGER fallo_tokens BEFORE UPDATE ON UsuarioRefreshTokens BEGIN SELECT RAISE(ABORT, 'fallo simulado'); END;",
            ("EventosSeguridad", "INSERT") =>
                "CREATE TRIGGER fallo_eventos BEFORE INSERT ON EventosSeguridad BEGIN SELECT RAISE(ABORT, 'fallo simulado'); END;",
            _ => throw new ArgumentOutOfRangeException(nameof(table))
        };

        await using LyriaDbContext context = _fixture.CreateContext();
        await context.Database.ExecuteSqlRawAsync(sql, Token);
    }

    private async Task AssertNothingChangedAsync(UserId userId, int activeTokens)
    {
        Assert.Equal((OldHash, 0, UserStatus.Active), await ReadAsync(userId));
        Assert.Equal(activeTokens, await ActiveTokensAsync(userId));
        Assert.Empty(await EventsAsync());
    }

    [Fact]
    public async Task IfRevokingTheTokensFails_TheHashAndTheVersionAreRolledBack()
    {
        UserId userId = await SeedActiveUserAsync();
        await SeedTokenAsync(userId);
        await InstallTriggerAsync("UsuarioRefreshTokens", "UPDATE");

        await Assert.ThrowsAnyAsync<Exception>(() => ChangeAsync(userId));

        await AssertNothingChangedAsync(userId, activeTokens: 1);
    }

    [Fact]
    public async Task IfTheMandatoryAuditEventCannotBeWritten_ThePasswordDoesNotChange_AndTheSessionsSurvive()
    {
        UserId userId = await SeedActiveUserAsync();
        await SeedTokenAsync(userId);
        await InstallTriggerAsync("EventosSeguridad", "INSERT");

        await Assert.ThrowsAnyAsync<Exception>(() => ChangeAsync(userId));

        await AssertNothingChangedAsync(userId, activeTokens: 1);
    }

    [Fact]
    public async Task ACancelledToken_PropagatesCancellation_AndNothingChanges()
    {
        UserId userId = await SeedActiveUserAsync();
        await SeedTokenAsync(userId);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ChangeAsync(userId, token: cancelled.Token));

        await AssertNothingChangedAsync(userId, activeTokens: 1);
    }

    [Fact]
    public async Task AtTheVersionLimit_TheChangeFailsClosed_WithoutChangingThePassword()
    {
        UserId userId = await SeedActiveUserAsync();
        await SqlAsync($"UPDATE Usuarios SET VersionSeguridad = {int.MaxValue} WHERE UsuarioId = {Key(userId)}");

        await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(userId, version: int.MaxValue));

        Assert.Equal((OldHash, int.MaxValue, UserStatus.Active), await ReadAsync(userId));
        Assert.Empty(await EventsAsync());
    }
}
