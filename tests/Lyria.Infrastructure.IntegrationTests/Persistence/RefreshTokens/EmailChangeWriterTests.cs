using Lyria.Application.Abstractions.Persistence;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;
using Lyria.Domain.Users.RefreshTokens;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.Administration;
using Lyria.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.RefreshTokens;

/// <summary>
/// Cambio de correo propio sobre SQLite: atomicidad (correo verificado, solicitud consumida, versión, revocación de todos los
/// refresh tokens y eventos), reversión ante fallos y reproducción de las SECUENCIAS de las carreras (doble confirmación,
/// mismo correo, cambio de contraseña, suspensión, login/refresh, solicitudes nuevas). SQLite no demuestra el aislamiento ni
/// los bloqueos de SQL Server: el interleaving real sigue pendiente.
/// </summary>
public sealed class EmailChangeWriterTests : IDisposable
{
    private const string OldEmail = "ana@example.com";
    private const string NewEmail = "nueva@example.com";
    private const string Code = "482731";
    private const int MaxAttempts = 5;

    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string HashOf(int seed) => new((char)('a' + (seed % 6)), EmailChangeRequest.CodeHashLength);

    private async Task<UserId> SeedActiveUserAsync(string? email = null)
    {
        var user = User.Create(
            UserId.New(), "Ana", "Mora", email ?? $"{Guid.NewGuid():N}@example.com", "hash-antiguo", null, null, null);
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

    private static EmailChangeRequest NewRequest(
        UserId userId, string newEmail = NewEmail, int version = 0, DateTime? createdAtUtc = null, int seed = 0)
    {
        DateTime created = createdAtUtc ?? DateTime.UtcNow.AddMinutes(-1);

        return EmailChangeRequest.Create(
            EmailChangeRequestId.New(), userId, newEmail, HashOf(seed), version, created, created.AddMinutes(15));
    }

    private async Task<EmailChangeRequest> SeedRequestAsync(
        UserId userId, string newEmail = NewEmail, int version = 0, DateTime? createdAtUtc = null, int seed = 0)
    {
        EmailChangeRequest request = NewRequest(userId, newEmail, version, createdAtUtc, seed);

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<EmailChangeRequest>().Add(request);
        await context.SaveChangesAsync(Token);

        return request;
    }

    /// <summary>Solicitud ya cerrada (revocada): el índice único filtrado solo admite una vigente por cuenta.</summary>
    private async Task SeedClosedRequestAsync(UserId userId, string newEmail, DateTime createdAtUtc, int seed)
    {
        EmailChangeRequest request = NewRequest(userId, newEmail, 0, createdAtUtc, seed);
        request.Revoke(createdAtUtc.AddMinutes(1));

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<EmailChangeRequest>().Add(request);
        await context.SaveChangesAsync(Token);
    }

    private static EmailChangeWriter CreateWriter(LyriaDbContext context, TestEmailChangeDefaults? defaults = null) =>
        new(context, new UserSessionInvalidator(context, TimeProvider.System), defaults ?? new TestEmailChangeDefaults(), TimeProvider.System);

    private async Task<User> ReadUserAsync(UserId userId)
    {
        await using LyriaDbContext context = _fixture.CreateContext();

        return await context.Set<User>().AsNoTracking().SingleAsync(u => u.Id == userId, Token);
    }

    private async Task<EmailChangeRequest> ReadRequestAsync(EmailChangeRequestId id)
    {
        await using LyriaDbContext context = _fixture.CreateContext();

        return await context.Set<EmailChangeRequest>().AsNoTracking().SingleAsync(r => r.Id == id, Token);
    }

    private async Task<int> PendingRequestsAsync(UserId userId)
    {
        await using LyriaDbContext context = _fixture.CreateContext();

        return await context.Set<EmailChangeRequest>()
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
    private async Task<EmailChangeConfirmationOutcome> ConfirmAsync(
        UserId userId, EmailChangeRequest request, int version = 0, Func<Task>? afterRead = null, CancellationToken? token = null)
    {
        await using LyriaDbContext context = _fixture.CreateContext();
        User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);

        if (afterRead is not null)
        {
            await afterRead();
        }

        return await CreateWriter(context).ConfirmAsync(user, request, version, MaxAttempts, token ?? Token);
    }

    private async Task<EmailChangeRequestOutcome> RequestAsync(
        UserId userId,
        EmailChangeRequest created,
        int version = 0,
        Func<Task>? afterRead = null,
        TestEmailChangeDefaults? defaults = null)
    {
        await using LyriaDbContext context = _fixture.CreateContext();
        User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);

        if (afterRead is not null)
        {
            await afterRead();
        }

        return await CreateWriter(context, defaults).RequestAsync(user, created, version, Token);
    }

    private async Task InvalidateAsync(UserId userId)
    {
        await using LyriaDbContext context = _fixture.CreateContext();
        await using var transaction = await context.Database.BeginTransactionAsync(Token);
        await new UserSessionInvalidator(context, TimeProvider.System).InvalidateAsync(userId, null, Token);
        await context.SaveChangesAsync(Token);
        await transaction.CommitAsync(Token);
    }

    private async Task SqlAsync(FormattableString sql)
    {
        await using LyriaDbContext context = _fixture.CreateContext();
        await context.Database.ExecuteSqlAsync(sql, Token);
    }

    private static string Key(UserId userId) => userId.Value.ToString().ToUpperInvariant();

    private static string KeyOf(EmailChangeRequest request) => request.Id.Value.ToString().ToUpperInvariant();

    // --- Solicitud ---

    [Fact]
    public async Task ARequest_IsStored_RevokesThePreviousOnes_RecordsAnEvent_AndNeverTouchesTheEmailOrTheVersion()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest previous = await SeedRequestAsync(userId, "otra@example.com", seed: 1);
        EmailChangeRequest created = NewRequest(userId, seed: 2);

        EmailChangeRequestOutcome outcome = await RequestAsync(userId, created);

        Assert.Equal(EmailChangeRequestOutcome.Created, outcome);
        Assert.NotNull((await ReadRequestAsync(previous.Id)).RevokedAtUtc);
        Assert.Null((await ReadRequestAsync(created.Id)).RevokedAtUtc);
        Assert.Equal(1, await PendingRequestsAsync(userId));

        User user = await ReadUserAsync(userId);
        Assert.Equal(OldEmail, user.Email);
        Assert.True(user.IsEmailVerified);
        Assert.Equal(0, user.SecurityVersion);

        SecurityEvent requested = Assert.Single(await EventsAsync());
        Assert.Equal(SecurityEventTypes.EmailChangeRequested, requested.EventType);
        Assert.Equal(SecurityEventOutcome.Succeeded, requested.Outcome);
    }

    // --- Solicitud: límites persistidos evaluados dentro de la transacción (movidos desde las pruebas del manejador) ---

    private static readonly TestEmailChangeDefaults ApprovedLimits = new() { RequestCooldownSeconds = 60 };

    [Fact]
    public async Task ARequestInsideTheCooldown_IsRateLimited_AndNothingIsStoredOrRevoked()
    {
        UserId userId = await SeedActiveUserAsync();
        EmailChangeRequest previous = await SeedRequestAsync(userId, createdAtUtc: DateTime.UtcNow.AddSeconds(-30), seed: 1);
        EmailChangeRequest created = NewRequest(userId, "otra@example.com", seed: 2);

        Assert.Equal(EmailChangeRequestOutcome.RateLimited, await RequestAsync(userId, created, defaults: ApprovedLimits));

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
            EmailChangeRequestOutcome.Created,
            await RequestAsync(userId, NewRequest(userId, "otra@example.com", seed: 2), defaults: ApprovedLimits));
    }

    [Fact]
    public async Task TheWindowCap_BoundsTheRequestsOfAnyState_SoResendingDoesNotResetTheCount()
    {
        UserId userId = await SeedActiveUserAsync();

        for (int i = 0; i < 5; i++)
        {
            await SeedClosedRequestAsync(userId, $"c{i}@example.com", DateTime.UtcNow.AddHours(-2).AddMinutes(-i * 10), i);
        }

        Assert.Equal(
            EmailChangeRequestOutcome.RateLimited,
            await RequestAsync(userId, NewRequest(userId, "otra@example.com", seed: 9), defaults: ApprovedLimits));
    }

    [Fact]
    public async Task RequestsOlderThanTheWindow_DoNotCount()
    {
        UserId userId = await SeedActiveUserAsync();

        for (int i = 0; i < 5; i++)
        {
            await SeedClosedRequestAsync(userId, $"v{i}@example.com", DateTime.UtcNow.AddHours(-25).AddMinutes(-i), i);
        }

        Assert.Equal(
            EmailChangeRequestOutcome.Created,
            await RequestAsync(userId, NewRequest(userId, "otra@example.com", seed: 9), defaults: ApprovedLimits));
    }

    [Fact]
    public async Task ARequestUnderAStaleVersionOrASuspendedAccount_IsSuperseded_AndNothingIsStored()
    {
        UserId userId = await SeedActiveUserAsync();
        await InvalidateAsync(userId);

        Assert.Equal(EmailChangeRequestOutcome.Superseded, await RequestAsync(userId, NewRequest(userId), version: 0));
        Assert.Equal(0, await PendingRequestsAsync(userId));

        UserId suspended = await SeedActiveUserAsync();
        await SqlAsync($"UPDATE Usuarios SET Estado = 'Suspended' WHERE UsuarioId = {Key(suspended)}");

        Assert.Equal(EmailChangeRequestOutcome.Superseded, await RequestAsync(suspended, NewRequest(suspended)));
        Assert.Equal(0, await PendingRequestsAsync(suspended));
    }

    [Fact]
    public async Task AVersionBumpBetweenTheReadAndTheRequest_Supersedes_TheRequest()
    {
        UserId userId = await SeedActiveUserAsync();

        EmailChangeRequestOutcome outcome =
            await RequestAsync(userId, NewRequest(userId), afterRead: () => InvalidateAsync(userId));

        Assert.Equal(EmailChangeRequestOutcome.Superseded, outcome);
        Assert.Equal(0, await PendingRequestsAsync(userId));
    }

    [Fact]
    public async Task TheStore_NeverAllowsTwoLiveRequestsForTheSameUser_TheFilteredUniqueIndexBacksTheTransaction()
    {
        UserId userId = await SeedActiveUserAsync();
        await SeedRequestAsync(userId, seed: 1);

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<EmailChangeRequest>().Add(NewRequest(userId, "otra@example.com", seed: 2));

        await Assert.ThrowsAsync<DbUpdateException>(async () => await context.SaveChangesAsync(Token));
    }

    [Fact]
    public async Task TheStore_RejectsTwoLiveRequests_ButKeepsTheHistoryOfUsedAndRevokedOnes()
    {
        UserId userId = await SeedActiveUserAsync();
        EmailChangeRequest first = await SeedRequestAsync(userId, seed: 1);
        await SqlAsync($"UPDATE CambiosCorreo SET FechaRevocacion = {DateTime.UtcNow} WHERE CambioCorreoId = {KeyOf(first)}");

        await SeedRequestAsync(userId, "otra@example.com", seed: 2);

        await using LyriaDbContext context = _fixture.CreateContext();
        Assert.Equal(2, await context.Set<EmailChangeRequest>().CountAsync(r => r.UserId == userId, Token));
    }

    // --- Confirmación: atomicidad ---

    [Fact]
    public async Task AConfirmation_ChangesAndVerifiesTheEmail_ConsumesTheRequest_RaisesTheVersion_RevokesEveryRefreshToken_AndRecordsTheEvents()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        UserId bystander = await SeedActiveUserAsync();
        await SeedTokenAsync(userId);
        await SeedTokenAsync(userId);
        await SeedTokenAsync(bystander);
        EmailChangeRequest request = await SeedRequestAsync(userId);

        EmailChangeConfirmationOutcome outcome = await ConfirmAsync(userId, request);

        Assert.Equal(EmailChangeConfirmationOutcome.Changed, outcome);
        User user = await ReadUserAsync(userId);
        Assert.Equal(NewEmail, user.Email);
        Assert.True(user.IsEmailVerified);
        Assert.Equal(1, user.SecurityVersion);
        Assert.NotNull((await ReadRequestAsync(request.Id)).UsedAtUtc);
        Assert.Equal(0, await ActiveTokensAsync(userId));
        Assert.Equal(1, await ActiveTokensAsync(bystander));
        Assert.Equal(0, (await ReadUserAsync(bystander)).SecurityVersion);

        List<SecurityEvent> events = await EventsAsync();
        Assert.Equal(2, events.Count);
        SecurityEvent changed = Assert.Single(events, e => e.EventType == SecurityEventTypes.EmailChanged);
        Assert.Equal(SecurityEventOutcome.Succeeded, changed.Outcome);
        Assert.Equal(userId, changed.ActorUserId);
        Assert.Contains(events, e => e.EventType == SecurityEventTypes.SessionsRevoked);
    }

    [Fact]
    public async Task TheEvents_NeverContainEmailsCodesOrHashes()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        await SeedTokenAsync(userId);
        EmailChangeRequest created = NewRequest(userId, "otra@example.com", seed: 3);

        await RequestAsync(userId, created);
        await ConfirmAsync(userId, created);

        foreach (SecurityEvent securityEvent in await EventsAsync())
        {
            string everything = string.Join(
                '|', securityEvent.Detail, securityEvent.Code, securityEvent.ResourceType, securityEvent.ResourceId, securityEvent.DatabaseOperator);

            Assert.DoesNotContain("@", everything, StringComparison.Ordinal);
            Assert.DoesNotContain(Code, everything, StringComparison.Ordinal);
            Assert.DoesNotContain(HashOf(0), everything, StringComparison.Ordinal);
            Assert.DoesNotContain("hash-antiguo", everything, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task AConfirmationOfAnAccountWithoutSessions_StillRaisesTheVersion()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId);

        Assert.Equal(EmailChangeConfirmationOutcome.Changed, await ConfirmAsync(userId, request));
        Assert.Equal(1, (await ReadUserAsync(userId)).SecurityVersion);
    }

    // --- Confirmación: carreras (secuencias reproducibles; no certifican SQL Server) ---

    [Fact]
    public async Task TwoConfirmationsOfTheSameCode_OnlyTheFirstWins_TheCodeIsNeverConsumedTwice()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId);

        Assert.Equal(EmailChangeConfirmationOutcome.Changed, await ConfirmAsync(userId, request));
        Assert.Equal(EmailChangeConfirmationOutcome.Superseded, await ConfirmAsync(userId, request));

        Assert.Equal(1, (await ReadUserAsync(userId)).SecurityVersion);
        Assert.Single(await EventsAsync(), e => e.EventType == SecurityEventTypes.EmailChanged);
    }

    [Fact]
    public async Task TheSecondConfirmation_ThatReadBeforeTheFirstCommitted_IsSuperseded()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId);

        EmailChangeConfirmationOutcome second = await ConfirmAsync(
            userId, request, afterRead: async () => Assert.Equal(EmailChangeConfirmationOutcome.Changed, await ConfirmAsync(userId, request)));

        Assert.Equal(EmailChangeConfirmationOutcome.Superseded, second);
        Assert.Equal(NewEmail, (await ReadUserAsync(userId)).Email);
        Assert.Equal(1, (await ReadUserAsync(userId)).SecurityVersion);
    }

    [Fact]
    public async Task IfTheCodeWasConsumedButTheVersionStillMatches_TheConsumptionStatementRejectsIt()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId);
        await SqlAsync($"UPDATE CambiosCorreo SET FechaUso = {DateTime.UtcNow} WHERE CambioCorreoId = {KeyOf(request)}");

        EmailChangeConfirmationOutcome outcome = await ConfirmAsync(userId, request);

        Assert.Equal(EmailChangeConfirmationOutcome.RequestNoLongerValid, outcome);
        User user = await ReadUserAsync(userId);
        Assert.Equal(OldEmail, user.Email);
        Assert.Equal(0, user.SecurityVersion);
        Assert.Empty(await EventsAsync());
    }

    [Fact]
    public async Task TwoAccountsContendingForTheSameEmail_OnlyTheFirstConfirmationChangesIt()
    {
        UserId first = await SeedActiveUserAsync("uno@example.com");
        UserId second = await SeedActiveUserAsync("dos@example.com");
        EmailChangeRequest firstRequest = await SeedRequestAsync(first);
        EmailChangeRequest secondRequest = await SeedRequestAsync(second, seed: 4);

        Assert.Equal(EmailChangeConfirmationOutcome.Changed, await ConfirmAsync(first, firstRequest));
        Assert.Equal(EmailChangeConfirmationOutcome.EmailTaken, await ConfirmAsync(second, secondRequest));

        User loser = await ReadUserAsync(second);
        Assert.Equal("dos@example.com", loser.Email);
        Assert.Equal(0, loser.SecurityVersion);
        Assert.Null((await ReadRequestAsync(secondRequest.Id)).UsedAtUtc);
    }

    [Fact]
    public async Task IfTheEmailIsTakenAtConfirmationTime_NothingIsChanged_AndTheRequestIsNotConsumed()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId);
        await SeedActiveUserAsync(NewEmail);

        EmailChangeConfirmationOutcome outcome = await ConfirmAsync(userId, request);

        Assert.Equal(EmailChangeConfirmationOutcome.EmailTaken, outcome);
        User user = await ReadUserAsync(userId);
        Assert.Equal(OldEmail, user.Email);
        Assert.Equal(0, user.SecurityVersion);
        Assert.Null((await ReadRequestAsync(request.Id)).UsedAtUtc);
        Assert.Empty(await EventsAsync());
    }

    [Fact]
    public async Task APasswordChangeBetweenTheReadAndTheConfirmation_Supersedes_TheConfirmation()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId);

        EmailChangeConfirmationOutcome outcome = await ConfirmAsync(
            userId, request, afterRead: async () =>
            {
                await using LyriaDbContext context = _fixture.CreateContext();
                User user = await context.Set<User>().SingleAsync(u => u.Id == userId, Token);
                var passwordWriter = new PasswordChangeWriter(
                    context, new UserSessionInvalidator(context, TimeProvider.System), TimeProvider.System);
                Assert.Equal(PasswordChangeOutcome.Changed, await passwordWriter.ChangeAsync(user, "hash-nuevo", 0, Token));
            });

        Assert.Equal(EmailChangeConfirmationOutcome.Superseded, outcome);
        User after = await ReadUserAsync(userId);
        Assert.Equal(OldEmail, after.Email);
        Assert.Equal("hash-nuevo", after.PasswordHash);
        Assert.Equal(1, after.SecurityVersion);
        Assert.Null((await ReadRequestAsync(request.Id)).UsedAtUtc);
    }

    [Fact]
    public async Task AConfirmationBeforeAPasswordChange_MakesThePasswordChangeSuperseded_TheOrderIsConsistent()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId);

        await using LyriaDbContext staleContext = _fixture.CreateContext();
        User stale = await staleContext.Set<User>().SingleAsync(u => u.Id == userId, Token);

        Assert.Equal(EmailChangeConfirmationOutcome.Changed, await ConfirmAsync(userId, request));

        var passwordWriter = new PasswordChangeWriter(
            staleContext, new UserSessionInvalidator(staleContext, TimeProvider.System), TimeProvider.System);

        Assert.Equal(PasswordChangeOutcome.Superseded, await passwordWriter.ChangeAsync(stale, "hash-nuevo", 0, Token));
        Assert.Equal("hash-antiguo", (await ReadUserAsync(userId)).PasswordHash);
    }

    [Fact]
    public async Task ASuspensionBetweenTheReadAndTheConfirmation_Supersedes_TheConfirmation()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId);

        EmailChangeConfirmationOutcome outcome = await ConfirmAsync(
            userId, request,
            afterRead: () => SqlAsync($"UPDATE Usuarios SET Estado = 'Suspended' WHERE UsuarioId = {Key(userId)}"));

        Assert.Equal(EmailChangeConfirmationOutcome.Superseded, outcome);
        Assert.Equal(OldEmail, (await ReadUserAsync(userId)).Email);
    }

    [Fact]
    public async Task ALoginThatReadBeforeTheEmailChange_IsSuperseded_AndCannotReviveASession()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId);

        await using LyriaDbContext loginContext = _fixture.CreateContext();
        User stale = await loginContext.Set<User>().SingleAsync(u => u.Id == userId, Token);
        stale.RegisterLastLogin(DateTime.UtcNow);

        Assert.Equal(EmailChangeConfirmationOutcome.Changed, await ConfirmAsync(userId, request));

        SessionWriteOutcome login = await new AuthenticationSessionWriter(loginContext).CompleteLoginAsync(
            stale,
            UserRefreshToken.Create(UserRefreshTokenId.New(), userId, new string('a', 64), DateTime.UtcNow, DateTime.UtcNow.AddDays(30)),
            Token);

        Assert.Equal(SessionWriteOutcome.Superseded, login);
        Assert.Equal(0, await ActiveTokensAsync(userId));
    }

    [Fact]
    public async Task ARefreshThatReadBeforeTheEmailChange_IsSuperseded_NoRefreshTokenSurvives()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        await SeedTokenAsync(userId);
        EmailChangeRequest request = await SeedRequestAsync(userId);

        await using LyriaDbContext refreshContext = _fixture.CreateContext();
        UserRefreshToken presented = await refreshContext.Set<UserRefreshToken>().SingleAsync(t => t.UserId == userId, Token);
        presented.Revoke(DateTime.UtcNow);

        Assert.Equal(EmailChangeConfirmationOutcome.Changed, await ConfirmAsync(userId, request));

        SessionWriteOutcome refresh = await new AuthenticationSessionWriter(refreshContext).RotateAsync(
            presented,
            UserRefreshToken.Create(UserRefreshTokenId.New(), userId, new string('b', 64), DateTime.UtcNow, DateTime.UtcNow.AddDays(30)),
            0,
            Token);

        Assert.Equal(SessionWriteOutcome.Superseded, refresh);
        Assert.Equal(0, await ActiveTokensAsync(userId));
    }

    [Fact]
    public async Task ANewRequestBetweenTheReadAndTheConfirmation_RevokesTheOldOne_SoTheOldCodeCannotBeConsumed()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest old = await SeedRequestAsync(userId, seed: 1);
        EmailChangeRequest replacement = NewRequest(userId, "otra@example.com", seed: 2);

        EmailChangeConfirmationOutcome outcome = await ConfirmAsync(
            userId, old, afterRead: async () =>
                Assert.Equal(EmailChangeRequestOutcome.Created, await RequestAsync(userId, replacement)));

        Assert.Equal(EmailChangeConfirmationOutcome.RequestNoLongerValid, outcome);
        User user = await ReadUserAsync(userId);
        Assert.Equal(OldEmail, user.Email);
        Assert.Equal(0, user.SecurityVersion);
        Assert.NotNull((await ReadRequestAsync(old.Id)).RevokedAtUtc);
        Assert.Null((await ReadRequestAsync(replacement.Id)).UsedAtUtc);
    }

    [Fact]
    public async Task AnExpiredRequest_IsNotConsumed_AndNothingChanges()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId, createdAtUtc: DateTime.UtcNow.AddMinutes(-30));

        Assert.Equal(EmailChangeConfirmationOutcome.RequestNoLongerValid, await ConfirmAsync(userId, request));
        Assert.Equal(OldEmail, (await ReadUserAsync(userId)).Email);
    }

    [Fact]
    public async Task ARequestIssuedUnderAnotherVersion_IsNotConsumed_EvenIfTheCallerPassesTheRightVersion()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId, version: 7);

        Assert.Equal(EmailChangeConfirmationOutcome.RequestNoLongerValid, await ConfirmAsync(userId, request, version: 0));
        Assert.Equal(OldEmail, (await ReadUserAsync(userId)).Email);
    }

    // --- Intentos fallidos ---

    [Fact]
    public async Task FailedAttempts_AreCountedPersistently_AndTheRequestIsRevokedWhenTheyAreExhausted()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId);

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            await using LyriaDbContext context = _fixture.CreateContext();
            await CreateWriter(context).RegisterFailedAttemptAsync(request.Id, MaxAttempts, Token);

            EmailChangeRequest stored = await ReadRequestAsync(request.Id);
            Assert.Equal(attempt, stored.FailedAttempts);
            Assert.Equal(attempt == MaxAttempts, stored.IsRevoked);
        }

        Assert.Equal(0, await PendingRequestsAsync(userId));
        Assert.Equal(EmailChangeConfirmationOutcome.RequestNoLongerValid, await ConfirmAsync(userId, request));
    }

    [Fact]
    public async Task ConcurrentFailedAttempts_DoNotLoseIncrements_TheyAreAtomicStatements()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId);

        await using LyriaDbContext first = _fixture.CreateContext();
        await using LyriaDbContext second = _fixture.CreateContext();
        await CreateWriter(first).RegisterFailedAttemptAsync(request.Id, MaxAttempts, Token);
        await CreateWriter(second).RegisterFailedAttemptAsync(request.Id, MaxAttempts, Token);

        Assert.Equal(2, (await ReadRequestAsync(request.Id)).FailedAttempts);
    }

    [Fact]
    public async Task AFailedAttemptOnAUsedOrRevokedRequest_ChangesNothing()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId);
        Assert.Equal(EmailChangeConfirmationOutcome.Changed, await ConfirmAsync(userId, request));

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

    private async Task AssertNothingChangedAsync(UserId userId, EmailChangeRequest request, int activeTokens)
    {
        User user = await ReadUserAsync(userId);
        Assert.Equal(OldEmail, user.Email);
        Assert.True(user.IsEmailVerified);
        Assert.Equal(0, user.SecurityVersion);
        Assert.Null((await ReadRequestAsync(request.Id)).UsedAtUtc);
        Assert.Equal(activeTokens, await ActiveTokensAsync(userId));
        Assert.Empty(await EventsAsync());
    }

    [Fact]
    public async Task IfRevokingTheTokensFails_TheEmailTheRequestAndTheVersionAreRolledBack()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        await SeedTokenAsync(userId);
        EmailChangeRequest request = await SeedRequestAsync(userId);
        await InstallTriggerAsync("UsuarioRefreshTokens", "UPDATE");

        await Assert.ThrowsAnyAsync<Exception>(async () => await ConfirmAsync(userId, request));

        await AssertNothingChangedAsync(userId, request, activeTokens: 1);
    }

    [Fact]
    public async Task IfTheMandatoryAuditEventCannotBeWritten_TheEmailDoesNotChange_AndTheSessionsSurvive()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        await SeedTokenAsync(userId);
        EmailChangeRequest request = await SeedRequestAsync(userId);
        await InstallTriggerAsync("EventosSeguridad", "INSERT");

        await Assert.ThrowsAnyAsync<Exception>(async () => await ConfirmAsync(userId, request));

        await AssertNothingChangedAsync(userId, request, activeTokens: 1);
    }

    [Fact]
    public async Task IfTheRequestEventCannotBeWritten_NoRequestIsStored()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        await InstallTriggerAsync("EventosSeguridad", "INSERT");

        await Assert.ThrowsAnyAsync<Exception>(async () => await RequestAsync(userId, NewRequest(userId)));

        Assert.Equal(0, await PendingRequestsAsync(userId));
    }

    [Fact]
    public async Task ACancelledToken_PropagatesCancellation_AndNothingChanges()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await ConfirmAsync(userId, request, token: cancelled.Token));

        await AssertNothingChangedAsync(userId, request, activeTokens: 0);
    }

    [Fact]
    public async Task AtTheVersionLimit_TheConfirmationFailsClosed_WithoutChangingTheEmail()
    {
        UserId userId = await SeedActiveUserAsync(OldEmail);
        EmailChangeRequest request = await SeedRequestAsync(userId, version: int.MaxValue);
        await SqlAsync($"UPDATE Usuarios SET VersionSeguridad = {int.MaxValue} WHERE UsuarioId = {Key(userId)}");

        await Assert.ThrowsAnyAsync<Exception>(async () => await ConfirmAsync(userId, request, version: int.MaxValue));

        User user = await ReadUserAsync(userId);
        Assert.Equal(OldEmail, user.Email);
        Assert.Equal(int.MaxValue, user.SecurityVersion);
    }

    // --- Repositorio de lectura ---

    [Fact]
    public async Task TheRepository_ReturnsThePendingRequest_TheLastCreationAndTheWindowCount_ForTheUserOnly()
    {
        UserId userId = await SeedActiveUserAsync();
        UserId other = await SeedActiveUserAsync();
        DateTime now = DateTime.UtcNow;
        EmailChangeRequest old = await SeedRequestAsync(userId, createdAtUtc: now.AddHours(-30), seed: 1);
        await SqlAsync($"UPDATE CambiosCorreo SET FechaRevocacion = {now} WHERE CambioCorreoId = {KeyOf(old)}");
        EmailChangeRequest live = await SeedRequestAsync(userId, "otra@example.com", createdAtUtc: now.AddMinutes(-5), seed: 2);
        await SeedRequestAsync(other, createdAtUtc: now.AddMinutes(-1), seed: 3);

        await using LyriaDbContext context = _fixture.CreateContext();
        var repository = new EmailChangeRequestRepository(context);

        Assert.Equal(live.Id, (await repository.GetPendingAsync(userId, Token))!.Id);
        Assert.Equal(now.AddMinutes(-5), (await repository.GetLastCreatedAtUtcAsync(userId, Token))!.Value, TimeSpan.FromSeconds(1));
        Assert.Equal(1, await repository.CountCreatedSinceAsync(userId, now.AddHours(-24), Token));
        Assert.Equal(2, await repository.CountCreatedSinceAsync(userId, now.AddHours(-48), Token));
        Assert.Null(await repository.GetLastCreatedAtUtcAsync(UserId.New(), Token));
    }
}
