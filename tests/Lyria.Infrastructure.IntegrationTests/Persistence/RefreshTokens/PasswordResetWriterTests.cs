using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;
using Lyria.Domain.Users.PasswordResets;
using Lyria.Domain.Users.RefreshTokens;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.Administration;
using Lyria.Infrastructure.Persistence.Repositories;
using Lyria.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.RefreshTokens;

/// <summary>
/// Restablecimiento de contraseña sobre SQLite: atomicidad (hash, solicitud consumida, versión, revocación de todos los
/// refresh tokens y eventos), reversión ante fallos, límites persistidos evaluados dentro de la transacción y reproducción de
/// las SECUENCIAS de las carreras (doble confirmación, cambio de contraseña, de correo, suspensión, login, refresh, solicitudes
/// nuevas). SQLite no demuestra el aislamiento ni los bloqueos de SQL Server: el interleaving real sigue pendiente.
/// </summary>
public sealed class PasswordResetWriterTests : IDisposable
{
    private const string Email = "ana@example.com";
    private const string OldHash = "hash-antiguo";
    private const string NewHash = "hash-nuevo";
    private const int MaxAttempts = 5;

    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string HashOf(int seed) => new((char)('a' + (seed % 6)), PasswordResetRequest.CodeHashLength);

    private static string Key(UserId userId) => userId.Value.ToString().ToUpperInvariant();

    private static string KeyOf(PasswordResetRequest request) => request.Id.Value.ToString().ToUpperInvariant();

    private async Task<UserId> SeedActiveUserAsync(string? email = null)
    {
        var user = User.Create(
            UserId.New(), "Ana", "Mora", email ?? $"{Guid.NewGuid():N}@example.com", OldHash, null, null, null);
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
            UserRefreshTokenId.New(), userId, Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            DateTime.UtcNow, DateTime.UtcNow.AddDays(30));

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<UserRefreshToken>().Add(token);
        await context.SaveChangesAsync(Token);
    }

    private static PasswordResetRequest NewRequest(UserId userId, int version = 0, DateTime? createdAtUtc = null, int seed = 0)
    {
        DateTime created = createdAtUtc ?? DateTime.UtcNow.AddMinutes(-1);

        return PasswordResetRequest.Create(
            PasswordResetRequestId.New(), userId, HashOf(seed), version, created, created.AddMinutes(15));
    }

    private async Task<PasswordResetRequest> SeedRequestAsync(
        UserId userId, int version = 0, DateTime? createdAtUtc = null, int seed = 0, bool closed = false)
    {
        PasswordResetRequest request = NewRequest(userId, version, createdAtUtc, seed);

        if (closed)
        {
            request.Revoke(request.CreatedAtUtc.AddMinutes(1));
        }

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<PasswordResetRequest>().Add(request);
        await context.SaveChangesAsync(Token);

        return request;
    }

    private static PasswordResetWriter CreateWriter(LyriaDbContext context, TestPasswordResetDefaults? defaults = null) =>
        new(context, new UserSessionInvalidator(context, TimeProvider.System), defaults ?? new TestPasswordResetDefaults(), TimeProvider.System);

    private async Task<User> ReadUserAsync(UserId userId)
    {
        await using LyriaDbContext context = _fixture.CreateContext();

        return await context.Set<User>().AsNoTracking().SingleAsync(u => u.Id == userId, Token);
    }

    private async Task<PasswordResetRequest> ReadRequestAsync(PasswordResetRequestId id)
    {
        await using LyriaDbContext context = _fixture.CreateContext();

        return await context.Set<PasswordResetRequest>().AsNoTracking().SingleAsync(r => r.Id == id, Token);
    }

    private async Task<int> PendingRequestsAsync(UserId userId)
    {
        await using LyriaDbContext context = _fixture.CreateContext();

        return await context.Set<PasswordResetRequest>()
            .CountAsync(r => r.UserId == userId && r.UsedAtUtc == null && r.RevokedAtUtc == null, Token);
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

    /// <summary>Lo que ocurre en otra transacción entre la lectura del manejador y la escritura.</summary>
    private async Task<PasswordResetConfirmationOutcome> ConfirmAsync(
        UserId userId,
        PasswordResetRequest request,
        int version = 0,
        Func<Task>? afterRead = null,
        CancellationToken? token = null)
    {
        await using LyriaDbContext context = _fixture.CreateContext();
        User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);

        if (afterRead is not null)
        {
            await afterRead();
        }

        return await CreateWriter(context).ConfirmAsync(user, request, NewHash, version, MaxAttempts, token ?? Token);
    }

    private async Task<PasswordResetRequestOutcome> RequestAsync(
        UserId userId,
        PasswordResetRequest created,
        int version = 0,
        Func<Task>? afterRead = null,
        TestPasswordResetDefaults? defaults = null)
    {
        await using LyriaDbContext context = _fixture.CreateContext();
        User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);

        if (afterRead is not null)
        {
            await afterRead();
        }

        return await CreateWriter(context, defaults).RequestAsync(user, created, version, Token);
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

    // --- Solicitud ---

    [Fact]
    public async Task ARequest_IsStored_RevokesThePreviousOnes_RecordsAnEvent_AndNeverTouchesThePasswordTheStatusOrTheVersion()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest previous = await SeedRequestAsync(userId, seed: 1);
        PasswordResetRequest created = NewRequest(userId, seed: 2);

        PasswordResetRequestOutcome outcome = await RequestAsync(userId, created);

        Assert.Equal(PasswordResetRequestOutcome.Created, outcome);
        Assert.NotNull((await ReadRequestAsync(previous.Id)).RevokedAtUtc);
        Assert.Null((await ReadRequestAsync(created.Id)).RevokedAtUtc);
        Assert.Equal(1, await PendingRequestsAsync(userId));

        User user = await ReadUserAsync(userId);
        Assert.Equal(OldHash, user.PasswordHash);
        Assert.Equal(UserStatus.Active, user.Status);
        Assert.Equal(0, user.SecurityVersion);

        SecurityEvent requested = Assert.Single(await EventsAsync());
        Assert.Equal(SecurityEventTypes.PasswordResetRequested, requested.EventType);
        Assert.Equal(SecurityEventOutcome.Succeeded, requested.Outcome);
    }

    [Fact]
    public async Task ARequest_DoesNotRevokeTheSessions_NorBumpTheVersion()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        await SeedTokenAsync(userId);

        await RequestAsync(userId, NewRequest(userId));

        Assert.Equal(1, await ActiveTokensAsync(userId));
        Assert.Equal(0, (await ReadUserAsync(userId)).SecurityVersion);
    }

    [Fact]
    public async Task ARequestUnderAStaleVersionOrASuspendedAccount_IsSuperseded_AndNothingIsStored()
    {
        UserId userId = await SeedActiveUserAsync();
        await InvalidateAsync(userId);

        Assert.Equal(PasswordResetRequestOutcome.Superseded, await RequestAsync(userId, NewRequest(userId), version: 0));

        UserId suspended = await SeedActiveUserAsync();
        await SqlAsync($"UPDATE Usuarios SET Estado = 'Suspended' WHERE UsuarioId = {Key(suspended)}");
        Assert.Equal(PasswordResetRequestOutcome.Superseded, await RequestAsync(suspended, NewRequest(suspended)));

        Assert.Equal(0, await PendingRequestsAsync(userId));
        Assert.Equal(0, await PendingRequestsAsync(suspended));
        Assert.DoesNotContain(await EventsAsync(), e => e.EventType == SecurityEventTypes.PasswordResetRequested);
    }

    [Fact]
    public async Task ARequest_WhoseAccountWasInvalidatedAfterTheRead_IsSuperseded()
    {
        UserId userId = await SeedActiveUserAsync();

        PasswordResetRequestOutcome outcome =
            await RequestAsync(userId, NewRequest(userId), afterRead: () => InvalidateAsync(userId));

        Assert.Equal(PasswordResetRequestOutcome.Superseded, outcome);
        Assert.Equal(0, await PendingRequestsAsync(userId));
    }

    // --- Solicitud: límites persistidos evaluados dentro de la transacción ---

    private static readonly TestPasswordResetDefaults ApprovedLimits = new() { RequestCooldownSeconds = 60 };

    [Fact]
    public async Task ARequestInsideTheCooldown_IsRateLimited_AndNothingIsStoredOrRevoked()
    {
        UserId userId = await SeedActiveUserAsync();
        PasswordResetRequest previous = await SeedRequestAsync(userId, createdAtUtc: DateTime.UtcNow.AddSeconds(-30), seed: 1);

        Assert.Equal(
            PasswordResetRequestOutcome.RateLimited,
            await RequestAsync(userId, NewRequest(userId, seed: 2), defaults: ApprovedLimits));

        Assert.Null((await ReadRequestAsync(previous.Id)).RevokedAtUtc);
        Assert.Equal(1, await PendingRequestsAsync(userId));
        Assert.Empty(await EventsAsync());
    }

    [Fact]
    public async Task ARequestAfterTheCooldown_IsCreated()
    {
        UserId userId = await SeedActiveUserAsync();
        await SeedRequestAsync(userId, createdAtUtc: DateTime.UtcNow.AddSeconds(-61), seed: 1);

        Assert.Equal(
            PasswordResetRequestOutcome.Created,
            await RequestAsync(userId, NewRequest(userId, seed: 2), defaults: ApprovedLimits));
    }

    [Fact]
    public async Task TheWindowCap_BoundsTheRequestsOfAnyState_SoAskingForANewCodeDoesNotResetTheCount()
    {
        UserId userId = await SeedActiveUserAsync();

        for (int i = 0; i < 5; i++)
        {
            await SeedRequestAsync(userId, createdAtUtc: DateTime.UtcNow.AddHours(-2).AddMinutes(-i * 10), seed: i, closed: true);
        }

        Assert.Equal(
            PasswordResetRequestOutcome.RateLimited,
            await RequestAsync(userId, NewRequest(userId, seed: 9), defaults: ApprovedLimits));
    }

    [Fact]
    public async Task RequestsOlderThanTheWindow_DoNotCount()
    {
        UserId userId = await SeedActiveUserAsync();

        for (int i = 0; i < 5; i++)
        {
            await SeedRequestAsync(userId, createdAtUtc: DateTime.UtcNow.AddHours(-25).AddMinutes(-i), seed: i, closed: true);
        }

        Assert.Equal(
            PasswordResetRequestOutcome.Created,
            await RequestAsync(userId, NewRequest(userId, seed: 9), defaults: ApprovedLimits));
    }

    [Fact]
    public async Task TwoRequestsThatBothReadBeforeEitherWrote_CannotOvershootTheCap_BecauseTheLimitIsEvaluatedInsideTheTransaction()
    {
        // Reproduce la SECUENCIA (la segunda ve lo que la primera confirmó). El bloqueo real de SQL Server sigue sin validar.
        UserId userId = await SeedActiveUserAsync();
        DateTime now = DateTime.UtcNow;

        for (int i = 0; i < 4; i++)
        {
            await SeedRequestAsync(userId, createdAtUtc: now.AddHours(-3).AddMinutes(-i), seed: i, closed: true);
        }

        await using LyriaDbContext firstContext = _fixture.CreateContext();
        await using LyriaDbContext secondContext = _fixture.CreateContext();
        User firstUser = await firstContext.Set<User>().SingleAsync(u => u.Id == userId, Token);
        User secondUser = await secondContext.Set<User>().SingleAsync(u => u.Id == userId, Token);

        var first = PasswordResetRequest.Create(PasswordResetRequestId.New(), userId, HashOf(1), 0, now, now.AddMinutes(15));
        var second = PasswordResetRequest.Create(PasswordResetRequestId.New(), userId, HashOf(2), 0, now.AddSeconds(1), now.AddMinutes(15));

        Assert.Equal(PasswordResetRequestOutcome.Created, await CreateWriter(firstContext).RequestAsync(firstUser, first, 0, Token));
        Assert.Equal(PasswordResetRequestOutcome.RateLimited, await CreateWriter(secondContext).RequestAsync(secondUser, second, 0, Token));

        await using LyriaDbContext verify = _fixture.CreateContext();
        Assert.Equal(5, await verify.Set<PasswordResetRequest>().CountAsync(Token));
        Assert.Equal(1, await verify.Set<PasswordResetRequest>().CountAsync(r => r.RevokedAtUtc == null && r.UsedAtUtc == null, Token));
    }

    [Fact]
    public async Task TwoSimultaneousRequestsOfTheSameUser_LeaveExactlyOneLiveRequest_TheLastOne()
    {
        UserId userId = await SeedActiveUserAsync();

        await using LyriaDbContext firstContext = _fixture.CreateContext();
        await using LyriaDbContext secondContext = _fixture.CreateContext();
        User firstUser = await firstContext.Set<User>().SingleAsync(u => u.Id == userId, Token);
        User secondUser = await secondContext.Set<User>().SingleAsync(u => u.Id == userId, Token);

        DateTime now = DateTime.UtcNow;
        var first = PasswordResetRequest.Create(PasswordResetRequestId.New(), userId, HashOf(1), 0, now.AddMinutes(-2), now.AddMinutes(13));
        var second = PasswordResetRequest.Create(PasswordResetRequestId.New(), userId, HashOf(2), 0, now.AddMinutes(-1), now.AddMinutes(14));

        Assert.Equal(PasswordResetRequestOutcome.Created, await CreateWriter(firstContext).RequestAsync(firstUser, first, 0, Token));
        Assert.Equal(PasswordResetRequestOutcome.Created, await CreateWriter(secondContext).RequestAsync(secondUser, second, 0, Token));

        await using LyriaDbContext verify = _fixture.CreateContext();
        PasswordResetRequest live = await verify.Set<PasswordResetRequest>().SingleAsync(r => r.RevokedAtUtc == null && r.UsedAtUtc == null, Token);
        Assert.Equal(second.Id, live.Id);
        Assert.Equal(2, await verify.Set<PasswordResetRequest>().CountAsync(Token));
    }

    // --- Confirmación ---

    [Fact]
    public async Task AConfirmation_ChangesTheHash_ConsumesTheRequest_BumpsTheVersion_RevokesEverySession_AndRecordsTheEvents()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        await SeedTokenAsync(userId);
        await SeedTokenAsync(userId);
        PasswordResetRequest request = await SeedRequestAsync(userId);

        PasswordResetConfirmationOutcome outcome = await ConfirmAsync(userId, request);

        Assert.Equal(PasswordResetConfirmationOutcome.Reset, outcome);
        User user = await ReadUserAsync(userId);
        Assert.Equal(NewHash, user.PasswordHash);
        Assert.Equal(Email, user.Email);
        Assert.Equal(UserStatus.Active, user.Status);
        Assert.Equal(1, user.SecurityVersion);
        Assert.NotNull((await ReadRequestAsync(request.Id)).UsedAtUtc);
        Assert.Equal(0, await PendingRequestsAsync(userId));
        Assert.Equal(0, await ActiveTokensAsync(userId));

        List<SecurityEvent> events = await EventsAsync();
        Assert.Contains(events, e => e.EventType == SecurityEventTypes.SessionsRevoked && e.Outcome == SecurityEventOutcome.Succeeded);
        SecurityEvent reset = Assert.Single(events, e => e.EventType == SecurityEventTypes.PasswordReset);
        Assert.Equal(SecurityEventOutcome.Succeeded, reset.Outcome);
        Assert.DoesNotContain(NewHash, reset.Detail ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AfterAReset_OnlyTheNewPasswordVerifies_WithTheRealHasher()
    {
        var hasher = new PasswordHasher();
        var user = User.Create(UserId.New(), "Ana", "Mora", Email, hasher.Hash("Actual-1234"), null, null, null);
        user.MarkEmailAsVerified();
        user.ChangeStatus(UserStatus.Active);

        await using (LyriaDbContext seed = _fixture.CreateContext())
        {
            seed.Set<User>().Add(user);
            await seed.SaveChangesAsync(Token);
        }

        PasswordResetRequest request = await SeedRequestAsync(user.Id);

        await using (LyriaDbContext context = _fixture.CreateContext())
        {
            User tracked = await context.Set<User>().SingleAsync(u => u.Id == user.Id, Token);
            Assert.Equal(
                PasswordResetConfirmationOutcome.Reset,
                await CreateWriter(context).ConfirmAsync(tracked, request, hasher.Hash("Nueva-Segura-5678"), 0, MaxAttempts, Token));
        }

        User after = await ReadUserAsync(user.Id);
        Assert.NotEqual(PasswordVerificationOutcome.Failed, hasher.Verify(after.PasswordHash, "Nueva-Segura-5678"));
        Assert.Equal(PasswordVerificationOutcome.Failed, hasher.Verify(after.PasswordHash, "Actual-1234"));
    }

    [Fact]
    public async Task AReset_MakesAPendingEmailChangeRequestUnusable_BecauseTheVersionAdvanced()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        DateTime created = DateTime.UtcNow.AddMinutes(-1);
        var emailChange = EmailChangeRequest.Create(
            EmailChangeRequestId.New(), userId, "nueva@example.com", HashOf(3), 0, created, created.AddMinutes(15));

        await using (LyriaDbContext seed = _fixture.CreateContext())
        {
            seed.Set<EmailChangeRequest>().Add(emailChange);
            await seed.SaveChangesAsync(Token);
        }

        PasswordResetRequest request = await SeedRequestAsync(userId);
        Assert.Equal(PasswordResetConfirmationOutcome.Reset, await ConfirmAsync(userId, request));

        User user = await ReadUserAsync(userId);
        Assert.False(emailChange.IsRedeemable(DateTime.UtcNow, user.SecurityVersion));

        // Ni siquiera con la versión nueva puede consumirse: la solicitud se emitió bajo la versión anterior.
        await using LyriaDbContext context = _fixture.CreateContext();
        User tracked = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);
        var emailWriter = new EmailChangeWriter(
            context, new UserSessionInvalidator(context, TimeProvider.System), new TestEmailChangeDefaults(), TimeProvider.System);

        Assert.Equal(
            EmailChangeConfirmationOutcome.RequestNoLongerValid,
            await emailWriter.ConfirmAsync(tracked, emailChange, 1, MaxAttempts, Token));
        Assert.Equal(Email, (await ReadUserAsync(userId)).Email);
    }

    [Fact]
    public async Task TheSecondConfirmation_ThatReadBeforeTheFirstCommitted_IsSuperseded()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId);

        PasswordResetConfirmationOutcome second = await ConfirmAsync(
            userId, request, afterRead: async () => Assert.Equal(PasswordResetConfirmationOutcome.Reset, await ConfirmAsync(userId, request)));

        Assert.Equal(PasswordResetConfirmationOutcome.Superseded, second);
        Assert.Equal(1, (await ReadUserAsync(userId)).SecurityVersion);
        Assert.Equal(1, (await EventsAsync()).Count(e => e.EventType == SecurityEventTypes.PasswordReset));
    }

    [Fact]
    public async Task IfTheCodeWasConsumedButTheVersionStillMatches_TheConsumptionStatementRejectsIt()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId);
        await SqlAsync($"UPDATE RestablecimientosContrasena SET FechaUso = {DateTime.UtcNow} WHERE RestablecimientoContrasenaId = {KeyOf(request)}");

        PasswordResetConfirmationOutcome outcome = await ConfirmAsync(userId, request);

        Assert.Equal(PasswordResetConfirmationOutcome.RequestNoLongerValid, outcome);
        User user = await ReadUserAsync(userId);
        Assert.Equal(OldHash, user.PasswordHash);
        Assert.Equal(0, user.SecurityVersion);
        Assert.Empty(await EventsAsync());
    }

    [Fact]
    public async Task APasswordChangeBetweenTheReadAndTheReset_SupersedesTheReset_AndKeepsTheChangedPassword()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId);

        PasswordResetConfirmationOutcome outcome = await ConfirmAsync(
            userId, request, afterRead: async () =>
            {
                await using LyriaDbContext context = _fixture.CreateContext();
                User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);
                var passwordWriter = new PasswordChangeWriter(
                    context, new UserSessionInvalidator(context, TimeProvider.System), TimeProvider.System);
                Assert.Equal(PasswordChangeOutcome.Changed, await passwordWriter.ChangeAsync(user, "hash-otro", 0, Token));
            });

        Assert.Equal(PasswordResetConfirmationOutcome.Superseded, outcome);
        User after = await ReadUserAsync(userId);
        Assert.Equal("hash-otro", after.PasswordHash);
        Assert.Equal(1, after.SecurityVersion);
        Assert.Null((await ReadRequestAsync(request.Id)).UsedAtUtc);
    }

    [Fact]
    public async Task AResetBeforeAPasswordChange_MakesThePasswordChangeSuperseded_TheOrderIsConsistent()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId);

        await using LyriaDbContext staleContext = _fixture.CreateContext();
        User stale = await staleContext.Set<User>().SingleAsync(u => u.Id == userId, Token);

        Assert.Equal(PasswordResetConfirmationOutcome.Reset, await ConfirmAsync(userId, request));

        var passwordWriter = new PasswordChangeWriter(
            staleContext, new UserSessionInvalidator(staleContext, TimeProvider.System), TimeProvider.System);

        Assert.Equal(PasswordChangeOutcome.Superseded, await passwordWriter.ChangeAsync(stale, "hash-otro", 0, Token));
        Assert.Equal(NewHash, (await ReadUserAsync(userId)).PasswordHash);
    }

    [Fact]
    public async Task AnEmailChangeBetweenTheReadAndTheReset_SupersedesTheReset()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId);
        DateTime created = DateTime.UtcNow.AddMinutes(-1);
        var emailChange = EmailChangeRequest.Create(
            EmailChangeRequestId.New(), userId, "nueva@example.com", HashOf(3), 0, created, created.AddMinutes(15));

        await using (LyriaDbContext seed = _fixture.CreateContext())
        {
            seed.Set<EmailChangeRequest>().Add(emailChange);
            await seed.SaveChangesAsync(Token);
        }

        PasswordResetConfirmationOutcome outcome = await ConfirmAsync(
            userId, request, afterRead: async () =>
            {
                await using LyriaDbContext context = _fixture.CreateContext();
                User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);
                var emailWriter = new EmailChangeWriter(
                    context, new UserSessionInvalidator(context, TimeProvider.System), new TestEmailChangeDefaults(), TimeProvider.System);
                Assert.Equal(EmailChangeConfirmationOutcome.Changed, await emailWriter.ConfirmAsync(user, emailChange, 0, MaxAttempts, Token));
            });

        Assert.Equal(PasswordResetConfirmationOutcome.Superseded, outcome);
        User after = await ReadUserAsync(userId);
        Assert.Equal(OldHash, after.PasswordHash);
        Assert.Equal("nueva@example.com", after.Email);
        Assert.Equal(1, after.SecurityVersion);
    }

    [Fact]
    public async Task ASuspensionBetweenTheReadAndTheReset_SupersedesTheReset()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId);

        PasswordResetConfirmationOutcome outcome = await ConfirmAsync(
            userId, request,
            afterRead: () => SqlAsync($"UPDATE Usuarios SET Estado = 'Suspended' WHERE UsuarioId = {Key(userId)}"));

        Assert.Equal(PasswordResetConfirmationOutcome.Superseded, outcome);
        Assert.Equal(OldHash, (await ReadUserAsync(userId)).PasswordHash);
    }

    [Fact]
    public async Task ALoginThatReadBeforeTheReset_IsSuperseded_AndCannotReviveASession()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId);

        await using LyriaDbContext loginContext = _fixture.CreateContext();
        User stale = await loginContext.Set<User>().SingleAsync(u => u.Id == userId, Token);
        stale.RegisterLastLogin(DateTime.UtcNow);

        Assert.Equal(PasswordResetConfirmationOutcome.Reset, await ConfirmAsync(userId, request));

        SessionWriteOutcome login = await new AuthenticationSessionWriter(loginContext).CompleteLoginAsync(
            stale,
            UserRefreshToken.Create(UserRefreshTokenId.New(), userId, new string('a', 64), DateTime.UtcNow, DateTime.UtcNow.AddDays(30)),
            Token);

        Assert.Equal(SessionWriteOutcome.Superseded, login);
        Assert.Equal(0, await ActiveTokensAsync(userId));
    }

    [Fact]
    public async Task ARefreshThatReadBeforeTheReset_IsSuperseded_NoRefreshTokenSurvives()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        await SeedTokenAsync(userId);
        PasswordResetRequest request = await SeedRequestAsync(userId);

        await using LyriaDbContext refreshContext = _fixture.CreateContext();
        UserRefreshToken presented = await refreshContext.Set<UserRefreshToken>().SingleAsync(t => t.UserId == userId, Token);
        presented.Revoke(DateTime.UtcNow);

        Assert.Equal(PasswordResetConfirmationOutcome.Reset, await ConfirmAsync(userId, request));

        SessionWriteOutcome refresh = await new AuthenticationSessionWriter(refreshContext).RotateAsync(
            presented,
            UserRefreshToken.Create(UserRefreshTokenId.New(), userId, new string('b', 64), DateTime.UtcNow, DateTime.UtcNow.AddDays(30)),
            0,
            Token);

        Assert.Equal(SessionWriteOutcome.Superseded, refresh);
        Assert.Equal(0, await ActiveTokensAsync(userId));
    }

    [Fact]
    public async Task ANewRequestBetweenTheReadAndTheReset_RevokesTheOldOne_SoTheOldCodeCannotBeConsumed()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest old = await SeedRequestAsync(userId, seed: 1);
        PasswordResetRequest replacement = NewRequest(userId, seed: 2);

        PasswordResetConfirmationOutcome outcome = await ConfirmAsync(
            userId, old, afterRead: async () =>
                Assert.Equal(PasswordResetRequestOutcome.Created, await RequestAsync(userId, replacement)));

        Assert.Equal(PasswordResetConfirmationOutcome.RequestNoLongerValid, outcome);
        Assert.Equal(OldHash, (await ReadUserAsync(userId)).PasswordHash);
        Assert.NotNull((await ReadRequestAsync(old.Id)).RevokedAtUtc);
        Assert.Null((await ReadRequestAsync(replacement.Id)).UsedAtUtc);
    }

    [Fact]
    public async Task AnExpiredRequest_IsNotConsumed_AndNothingChanges()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId, createdAtUtc: DateTime.UtcNow.AddMinutes(-30));

        Assert.Equal(PasswordResetConfirmationOutcome.RequestNoLongerValid, await ConfirmAsync(userId, request));
        Assert.Equal(OldHash, (await ReadUserAsync(userId)).PasswordHash);
    }

    [Fact]
    public async Task ARequestIssuedUnderAnotherVersion_IsNotConsumed_EvenIfTheCallerPassesTheRightVersion()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId, version: 7);

        Assert.Equal(PasswordResetConfirmationOutcome.RequestNoLongerValid, await ConfirmAsync(userId, request, version: 0));
        Assert.Equal(OldHash, (await ReadUserAsync(userId)).PasswordHash);
    }

    // --- Intentos fallidos ---

    [Fact]
    public async Task FailedAttempts_AreCountedPersistently_AndTheRequestIsRevokedWhenTheyAreExhausted()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId);

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            await using LyriaDbContext context = _fixture.CreateContext();
            await CreateWriter(context).RegisterFailedAttemptAsync(request.Id, MaxAttempts, Token);

            PasswordResetRequest stored = await ReadRequestAsync(request.Id);
            Assert.Equal(attempt, stored.FailedAttempts);
            Assert.Equal(attempt == MaxAttempts, stored.IsRevoked);
        }

        Assert.Equal(0, await PendingRequestsAsync(userId));
        Assert.Equal(PasswordResetConfirmationOutcome.RequestNoLongerValid, await ConfirmAsync(userId, request));
    }

    [Fact]
    public async Task ConcurrentFailedAttempts_DoNotLoseIncrements_TheyAreAtomicStatements()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId);

        await using LyriaDbContext first = _fixture.CreateContext();
        await using LyriaDbContext second = _fixture.CreateContext();
        await CreateWriter(first).RegisterFailedAttemptAsync(request.Id, MaxAttempts, Token);
        await CreateWriter(second).RegisterFailedAttemptAsync(request.Id, MaxAttempts, Token);

        Assert.Equal(2, (await ReadRequestAsync(request.Id)).FailedAttempts);
    }

    [Fact]
    public async Task AFailedAttemptOnAUsedOrRevokedRequest_ChangesNothing()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId);
        Assert.Equal(PasswordResetConfirmationOutcome.Reset, await ConfirmAsync(userId, request));

        await using LyriaDbContext context = _fixture.CreateContext();
        await CreateWriter(context).RegisterFailedAttemptAsync(request.Id, MaxAttempts, Token);

        Assert.Equal(0, (await ReadRequestAsync(request.Id)).FailedAttempts);
    }

    // --- Reversión ---

    private async Task InstallTriggerAsync(string table, string operation)
    {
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

    private async Task AssertNothingChangedAsync(UserId userId, PasswordResetRequest request, int activeTokens)
    {
        User user = await ReadUserAsync(userId);
        Assert.Equal(OldHash, user.PasswordHash);
        Assert.Equal(0, user.SecurityVersion);
        Assert.Null((await ReadRequestAsync(request.Id)).UsedAtUtc);
        Assert.Equal(activeTokens, await ActiveTokensAsync(userId));
        Assert.Empty(await EventsAsync());
    }

    [Fact]
    public async Task IfRevokingTheTokensFails_TheHashTheRequestAndTheVersionAreRolledBack()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        await SeedTokenAsync(userId);
        PasswordResetRequest request = await SeedRequestAsync(userId);
        await InstallTriggerAsync("UsuarioRefreshTokens", "UPDATE");

        await Assert.ThrowsAnyAsync<Exception>(async () => await ConfirmAsync(userId, request));

        await AssertNothingChangedAsync(userId, request, activeTokens: 1);
    }

    [Fact]
    public async Task IfTheMandatoryAuditEventCannotBeWritten_ThePasswordDoesNotChange_AndTheSessionsSurvive()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        await SeedTokenAsync(userId);
        PasswordResetRequest request = await SeedRequestAsync(userId);
        await InstallTriggerAsync("EventosSeguridad", "INSERT");

        await Assert.ThrowsAnyAsync<Exception>(async () => await ConfirmAsync(userId, request));

        await AssertNothingChangedAsync(userId, request, activeTokens: 1);
    }

    [Fact]
    public async Task IfTheRequestEventCannotBeWritten_NoRequestIsStored()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        await InstallTriggerAsync("EventosSeguridad", "INSERT");

        await Assert.ThrowsAnyAsync<Exception>(async () => await RequestAsync(userId, NewRequest(userId)));

        Assert.Equal(0, await PendingRequestsAsync(userId));
    }

    [Fact]
    public async Task ACancelledToken_PropagatesCancellation_AndNothingChanges()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await ConfirmAsync(userId, request, token: cancelled.Token));

        await AssertNothingChangedAsync(userId, request, activeTokens: 0);
    }

    [Fact]
    public async Task AtTheVersionLimit_TheResetFailsClosed_WithoutChangingThePassword()
    {
        UserId userId = await SeedActiveUserAsync(Email);
        PasswordResetRequest request = await SeedRequestAsync(userId, version: int.MaxValue);
        await SqlAsync($"UPDATE Usuarios SET VersionSeguridad = {int.MaxValue} WHERE UsuarioId = {Key(userId)}");

        await Assert.ThrowsAnyAsync<Exception>(async () => await ConfirmAsync(userId, request, version: int.MaxValue));

        User user = await ReadUserAsync(userId);
        Assert.Equal(OldHash, user.PasswordHash);
        Assert.Equal(int.MaxValue, user.SecurityVersion);
    }

    // --- Esquema ---

    [Fact]
    public async Task TheCheckConstraints_RejectNegativeAttemptsAndNegativeVersions()
    {
        UserId userId = await SeedActiveUserAsync();
        PasswordResetRequest request = await SeedRequestAsync(userId);

        await using LyriaDbContext first = _fixture.CreateContext();
        await Assert.ThrowsAnyAsync<Exception>(async () => await first.Database.ExecuteSqlAsync(
            $"UPDATE RestablecimientosContrasena SET IntentosFallidos = -1 WHERE RestablecimientoContrasenaId = {KeyOf(request)}", Token));

        await using LyriaDbContext second = _fixture.CreateContext();
        await Assert.ThrowsAnyAsync<Exception>(async () => await second.Database.ExecuteSqlAsync(
            $"UPDATE RestablecimientosContrasena SET VersionCuentaSolicitud = -1 WHERE RestablecimientoContrasenaId = {KeyOf(request)}", Token));
    }

    [Fact]
    public async Task TheForeignKey_IsRestrict_SoAUserWithHistoryCannotBeDeletedSilently()
    {
        UserId userId = await SeedActiveUserAsync();
        await SeedRequestAsync(userId, closed: true);

        await using LyriaDbContext context = _fixture.CreateContext();
        await Assert.ThrowsAnyAsync<Exception>(async () => await context.Database.ExecuteSqlAsync(
            $"DELETE FROM Usuarios WHERE UsuarioId = {Key(userId)}", Token));
    }

    [Fact]
    public async Task TheFilteredUniqueIndex_AllowsOnlyOneLiveRequestPerUser_ButAnyNumberOfClosedOnes()
    {
        UserId first = await SeedActiveUserAsync();
        UserId second = await SeedActiveUserAsync();
        PasswordResetRequest closed = await SeedRequestAsync(first, seed: 1, closed: true);
        await SeedRequestAsync(first, seed: 2, closed: true);
        await SeedRequestAsync(first, seed: 3);
        await SeedRequestAsync(second, seed: 4);

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<PasswordResetRequest>().Add(NewRequest(first, seed: 5));

        await Assert.ThrowsAnyAsync<DbUpdateException>(async () => await context.SaveChangesAsync(Token));
        Assert.NotNull((await ReadRequestAsync(closed.Id)).RevokedAtUtc);
    }

    // --- Repositorio de lectura ---

    [Fact]
    public async Task TheRepository_ReturnsThePendingRequestOfTheUserOnly()
    {
        UserId userId = await SeedActiveUserAsync();
        UserId other = await SeedActiveUserAsync();
        await SeedRequestAsync(userId, createdAtUtc: DateTime.UtcNow.AddHours(-30), seed: 1, closed: true);
        PasswordResetRequest live = await SeedRequestAsync(userId, createdAtUtc: DateTime.UtcNow.AddMinutes(-5), seed: 2);
        await SeedRequestAsync(other, seed: 3);

        await using LyriaDbContext context = _fixture.CreateContext();
        var repository = new PasswordResetRequestRepository(context);

        Assert.Equal(live.Id, (await repository.GetPendingAsync(userId, Token))!.Id);
        Assert.Null(await repository.GetPendingAsync(UserId.New(), Token));
    }
}
