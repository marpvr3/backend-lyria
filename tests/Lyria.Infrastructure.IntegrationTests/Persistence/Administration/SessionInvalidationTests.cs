using System.Text.RegularExpressions;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;
using Lyria.Domain.Permissions;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.RefreshTokens;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.Administration;
using Lyria.Infrastructure.Persistence.ReadServices;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.Administration;

/// <summary>
/// Versión de seguridad y revocación de sesiones sobre SQLite: incremento, revocación masiva, eventos, reversión,
/// integración con la suspensión y la eliminación, y efecto sobre la validación de access tokens. SQLite NO demuestra
/// las garantías de concurrencia de SQL Server (bloqueos de fila, orden de bloqueo, aislamiento): las pruebas
/// concurrentes reales siguen pendientes. Aquí se comprueban las secuencias de las carreras, no su interleaving.
/// </summary>
public sealed class SessionInvalidationTests : AdministrativeTestBase
{
    private static readonly DateTime CreatedAtUtc = new(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc);

    private sealed class CurrentUser : ICurrentUser
    {
        public UserId? UserId { get; set; }

        public SecurityVersionClaim SecurityVersion { get; set; } = SecurityVersionClaim.ForVersion(0);
    }

    // --- Datos ---

    private async Task<string> SeedTokenAsync(UserId userId, bool revoked = false)
    {
        string hash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        var token = UserRefreshToken.Create(
            UserRefreshTokenId.New(), userId, hash, CreatedAtUtc, CreatedAtUtc.AddDays(30));

        if (revoked)
        {
            token.Revoke(CreatedAtUtc.AddHours(1));
        }

        await using LyriaDbContext context = Fixture.CreateContext();
        context.Set<UserRefreshToken>().Add(token);
        await context.SaveChangesAsync(Token);

        return hash;
    }

    private async Task<(int Version, UserStatus Status)> ReadAccountAsync(UserId userId)
    {
        await using LyriaDbContext context = Fixture.CreateContext();
        User user = await context.Set<User>().AsNoTracking().SingleAsync(u => u.Id == userId, Token);

        return (user.SecurityVersion, user.Status);
    }

    private async Task<int> CountActiveTokensAsync(UserId userId)
    {
        await using LyriaDbContext context = Fixture.CreateContext();

        return await context.Set<UserRefreshToken>().CountAsync(t => t.UserId == userId && t.RevokedAtUtc == null, Token);
    }

    private async Task<SessionInvalidation> InvalidateInTransactionAsync(UserId userId, UserId? actor = null)
    {
        await using LyriaDbContext context = Fixture.CreateContext();
        await using var transaction = await context.Database.BeginTransactionAsync(Token);
        var invalidator = new UserSessionInvalidator(context, TimeProvider.System);

        SessionInvalidation result = await invalidator.InvalidateAsync(userId, actor, Token);
        await context.SaveChangesAsync(Token);
        await transaction.CommitAsync(Token);

        return result;
    }

    // --- El mecanismo común ---

    [Fact]
    public async Task ANewAccount_StartsAtVersionZero_AndAnExistingOneKeepsZero()
    {
        UserId user = await SeedUserAsync();

        Assert.Equal((0, UserStatus.Active), await ReadAccountAsync(user));
    }

    [Fact]
    public async Task Invalidating_RaisesTheVersionByOne_RevokesEveryActiveRefreshToken_AndLeavesTheOthersUntouched()
    {
        UserId target = await SeedUserAsync();
        UserId bystander = await SeedUserAsync();
        await SeedTokenAsync(target);
        await SeedTokenAsync(target);
        await SeedTokenAsync(target);
        await SeedTokenAsync(target, revoked: true);
        await SeedTokenAsync(bystander);

        SessionInvalidation result = await InvalidateInTransactionAsync(target);

        Assert.Equal(1, result.NewSecurityVersion);
        Assert.Equal(3, result.RevokedRefreshTokens);
        Assert.Equal(1, (await ReadAccountAsync(target)).Version);
        Assert.Equal(0, await CountActiveTokensAsync(target));
        Assert.Equal(1, await CountActiveTokensAsync(bystander));
        Assert.Equal(0, (await ReadAccountAsync(bystander)).Version);
    }

    [Fact]
    public async Task TheAlreadyRevokedTokens_KeepTheirOriginalRevocationDate()
    {
        UserId target = await SeedUserAsync();
        string revokedHash = await SeedTokenAsync(target, revoked: true);

        await InvalidateInTransactionAsync(target);

        await using LyriaDbContext context = Fixture.CreateContext();
        UserRefreshToken token = await context.Set<UserRefreshToken>().SingleAsync(t => t.TokenHash == revokedHash, Token);
        Assert.Equal(CreatedAtUtc.AddHours(1), token.RevokedAtUtc);
    }

    [Fact]
    public async Task EachInvalidation_AddsOne_NoIncrementIsLostInSequence()
    {
        UserId target = await SeedUserAsync();

        for (int expected = 1; expected <= 5; expected++)
        {
            Assert.Equal(expected, (await InvalidateInTransactionAsync(target)).NewSecurityVersion);
        }

        Assert.Equal(5, (await ReadAccountAsync(target)).Version);
    }

    [Fact]
    public async Task WithoutATransaction_TheInvalidationIsRefused()
    {
        UserId target = await SeedUserAsync();
        await using LyriaDbContext context = Fixture.CreateContext();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new UserSessionInvalidator(context, TimeProvider.System).InvalidateAsync(target, null, Token));

        Assert.Equal(0, (await ReadAccountAsync(target)).Version);
    }

    [Fact]
    public async Task AtTheLimitOfTheType_TheVersionDoesNotOverflow_TheOperationFailsClosed_AndNothingChanges()
    {
        UserId target = await SeedUserAsync();
        await SeedTokenAsync(target);

        await using (LyriaDbContext context = Fixture.CreateContext())
        {
            await context.Database.ExecuteSqlAsync(
                $"UPDATE Usuarios SET VersionSeguridad = {int.MaxValue} WHERE UsuarioId = {target.Value.ToString().ToUpperInvariant()}", Token);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => InvalidateInTransactionAsync(target));

        Assert.Equal(int.MaxValue, (await ReadAccountAsync(target)).Version);
        Assert.Equal(1, await CountActiveTokensAsync(target));
    }

    [Fact]
    public async Task TheDatabase_RejectsANegativeVersion_EvenWrittenByAnyOtherPath()
    {
        UserId target = await SeedUserAsync();
        await using LyriaDbContext context = Fixture.CreateContext();

        await Assert.ThrowsAnyAsync<Exception>(() => context.Database.ExecuteSqlAsync(
                $"UPDATE Usuarios SET VersionSeguridad = -1 WHERE UsuarioId = {target.Value.ToString().ToUpperInvariant()}", Token));

        Assert.Equal(0, (await ReadAccountAsync(target)).Version);
    }

    [Fact]
    public async Task TheEvent_RecordsOnlyIds_VersionAndCounts_NeverTokensHashesOrCredentials()
    {
        UserId target = await SeedUserAsync();
        UserId actor = await SeedUserAsync();
        string tokenHash = await SeedTokenAsync(target);

        await InvalidateInTransactionAsync(target, actor);

        SecurityEvent securityEvent = Assert.Single(await ReadEventsAsync());
        Assert.Equal(SecurityEventTypes.SessionsRevoked, securityEvent.EventType);
        Assert.Equal(SecurityEventOutcome.Succeeded, securityEvent.Outcome);
        Assert.Equal(actor, securityEvent.ActorUserId);
        Assert.Matches(new Regex(@"^targetUser=[0-9a-f\-]{36};version=1;revoked=1$"), securityEvent.Detail!);
        Assert.DoesNotContain(tokenHash, securityEvent.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("hash", securityEvent.Detail, StringComparison.OrdinalIgnoreCase);
    }

    // --- Integración con la suspensión y la eliminación ---

    [Fact]
    public async Task Suspending_InvalidatesTheSessions_InTheSameTransaction_AsTheStatusChange()
    {
        var admin = await SeedAdministratorAsync();
        var second = await SeedAdministratorAsync();
        await SeedTokenAsync(second.UserId);
        await SeedTokenAsync(second.UserId);

        await using LyriaDbContext context = Fixture.CreateContext();
        Result result = await CreateWriter(context).SetUserStatusAsync(admin.UserId, second.UserId, UserStatus.Suspended, Token);

        Assert.True(result.IsSuccess);
        Assert.Equal((1, UserStatus.Suspended), await ReadAccountAsync(second.UserId));
        Assert.Equal(0, await CountActiveTokensAsync(second.UserId));
        Assert.Contains(await ReadEventsAsync(), e => e.EventType == SecurityEventTypes.SessionsRevoked);
        Assert.Contains(await ReadEventsAsync(), e => e.EventType == SecurityEventTypes.UserStatusChanged);
    }

    [Fact]
    public async Task Deleting_AfterSuspending_RaisesTheVersionAgain_AndKeepsEverySessionRevoked()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();

        await using (LyriaDbContext first = Fixture.CreateContext())
        {
            Assert.True((await CreateWriter(first).SetUserStatusAsync(admin.UserId, target, UserStatus.Suspended, Token)).IsSuccess);
        }

        await SeedTokenAsync(target);

        await using (LyriaDbContext second = Fixture.CreateContext())
        {
            Assert.True((await CreateWriter(second).SetUserStatusAsync(admin.UserId, target, UserStatus.Deleted, Token)).IsSuccess);
        }

        Assert.Equal((2, UserStatus.Deleted), await ReadAccountAsync(target));
        Assert.Equal(0, await CountActiveTokensAsync(target));
    }

    [Fact]
    public async Task ActivatingAnUnverifiedAccount_DoesNotInvalidateAnything_ItCannotHaveSessions()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync(UserStatus.Unverified);

        await using LyriaDbContext context = Fixture.CreateContext();
        Result result = await CreateWriter(context).SetUserStatusAsync(admin.UserId, target, UserStatus.Active, Token);

        Assert.True(result.IsSuccess);
        Assert.Equal((0, UserStatus.Active), await ReadAccountAsync(target));
        Assert.DoesNotContain(await ReadEventsAsync(), e => e.EventType == SecurityEventTypes.SessionsRevoked);
    }

    [Fact]
    public async Task ARejectedTransition_DoesNotInvalidateAnything()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();

        await using LyriaDbContext context = Fixture.CreateContext();
        // Active -> Deleted no es una transición válida del dominio.
        Result result = await CreateWriter(context).SetUserStatusAsync(admin.UserId, target, UserStatus.Deleted, Token);

        Assert.True(result.IsFailure);
        Assert.Equal((0, UserStatus.Active), await ReadAccountAsync(target));
    }

    [Fact]
    public async Task TheLastAdministrator_CannotBeSuspended_AndHisSessionsAreNotInvalidated()
    {
        var onlyAdmin = await SeedAdministratorAsync();
        await SeedTokenAsync(onlyAdmin.UserId);

        await using LyriaDbContext context = Fixture.CreateContext();
        Result result = await CreateWriter(context).SetUserStatusAsync(
            onlyAdmin.UserId, onlyAdmin.UserId, UserStatus.Suspended, Token);

        Assert.Equal("Authorization.LastAdministrator", result.Error.Code);
        Assert.Equal((0, UserStatus.Active), await ReadAccountAsync(onlyAdmin.UserId));
        Assert.Equal(1, await CountActiveTokensAsync(onlyAdmin.UserId));
        Assert.DoesNotContain(await ReadEventsAsync(), e => e.EventType == SecurityEventTypes.SessionsRevoked);
    }

    // --- Reversión ---

    private async Task InstallTriggerAsync(string table, string operation)
    {
        // Sentencias literales (sin concatenar): solo hay dos disparadores posibles en estas pruebas.
        string sql = (table, operation) switch
        {
            ("UsuarioRefreshTokens", "UPDATE") =>
                "CREATE TRIGGER fallo_tokens BEFORE UPDATE ON UsuarioRefreshTokens BEGIN SELECT RAISE(ABORT, 'fallo simulado'); END;",
            ("EventosSeguridad", "INSERT") =>
                "CREATE TRIGGER fallo_eventos BEFORE INSERT ON EventosSeguridad BEGIN SELECT RAISE(ABORT, 'fallo simulado'); END;",
            _ => throw new ArgumentOutOfRangeException(nameof(table))
        };

        await using LyriaDbContext context = Fixture.CreateContext();
        await context.Database.ExecuteSqlRawAsync(sql, Token);
    }

    private async Task AssertNothingChangedAsync(UserId target, int activeTokens)
    {
        Assert.Equal((0, UserStatus.Active), await ReadAccountAsync(target));
        Assert.Equal(activeTokens, await CountActiveTokensAsync(target));
        Assert.DoesNotContain(await ReadEventsAsync(), e => e.Outcome == SecurityEventOutcome.Succeeded);
    }

    [Fact]
    public async Task IfRevokingTheTokensFails_TheWholeSuspensionIsRolledBack()
    {
        var admin = await SeedAdministratorAsync();
        var target = await SeedAdministratorAsync();
        await SeedTokenAsync(target.UserId);
        await InstallTriggerAsync("UsuarioRefreshTokens", "UPDATE");

        await using LyriaDbContext context = Fixture.CreateContext();
        await Assert.ThrowsAnyAsync<Exception>(() =>
            CreateWriter(context).SetUserStatusAsync(admin.UserId, target.UserId, UserStatus.Suspended, Token));

        await AssertNothingChangedAsync(target.UserId, activeTokens: 1);
    }

    [Fact]
    public async Task IfTheMandatoryAuditEventCannotBeWritten_TheWholeSuspensionIsRolledBack_IncludingTheVersion()
    {
        var admin = await SeedAdministratorAsync();
        var target = await SeedAdministratorAsync();
        await SeedTokenAsync(target.UserId);
        await InstallTriggerAsync("EventosSeguridad", "INSERT");

        await using LyriaDbContext context = Fixture.CreateContext();
        await Assert.ThrowsAnyAsync<Exception>(() =>
            CreateWriter(context).SetUserStatusAsync(admin.UserId, target.UserId, UserStatus.Suspended, Token));

        await AssertNothingChangedAsync(target.UserId, activeTokens: 1);
    }

    [Fact]
    public async Task ACancelledToken_PropagatesCancellation_AndNothingIsInvalidated()
    {
        var admin = await SeedAdministratorAsync();
        var target = await SeedAdministratorAsync();
        await SeedTokenAsync(target.UserId);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await using LyriaDbContext context = Fixture.CreateContext();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateWriter(context).SetUserStatusAsync(admin.UserId, target.UserId, UserStatus.Suspended, cancelled.Token));

        await AssertNothingChangedAsync(target.UserId, activeTokens: 1);
    }

    [Fact]
    public async Task AnInfrastructureFailure_FailsClosed_TheExceptionPropagatesWithoutLeakingSecrets()
    {
        var admin = await SeedAdministratorAsync();
        var target = await SeedAdministratorAsync();
        Lock.AfterAcquired = _ => throw new InvalidOperationException("Server=interno;Password=secreto");

        await using LyriaDbContext context = Fixture.CreateContext();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateWriter(context).SetUserStatusAsync(admin.UserId, target.UserId, UserStatus.Suspended, Token));

        Assert.DoesNotContain("secreto", SecurityLog.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, (await ReadAccountAsync(target.UserId)).Version);
    }

    // --- Efecto sobre los access tokens ---

    private async Task<AuthorizationOutcome> EvaluateAsync(UserId user, SecurityVersionClaim claim)
    {
        await using LyriaDbContext context = Fixture.CreateContext();
        var evaluator = new PermissionEvaluator(
            new CurrentUser { UserId = user, SecurityVersion = claim }, new AuthorizationReadService(context));

        return await evaluator.EvaluateAsync(
            new AccessRequirement(PermissionCodes.ProfilesReadOwn, AuthorizationTarget.ForOwner(user)), Token);
    }

    [Fact]
    public async Task ATokenIssuedBeforeTheInvalidation_StopsWorking_AndOneIssuedAfterwardsWorks()
    {
        UserId user = await SeedUserAsync();

        Assert.Equal(AuthorizationOutcome.Allowed, await EvaluateAsync(user, SecurityVersionClaim.ForVersion(0)));

        await InvalidateInTransactionAsync(user);

        Assert.Equal(AuthorizationOutcome.Unauthenticated, await EvaluateAsync(user, SecurityVersionClaim.ForVersion(0)));
        Assert.Equal(AuthorizationOutcome.Unauthenticated, await EvaluateAsync(user, SecurityVersionClaim.LegacyAbsent));
        Assert.Equal(AuthorizationOutcome.Unauthenticated, await EvaluateAsync(user, SecurityVersionClaim.ForVersion(2)));
        Assert.Equal(AuthorizationOutcome.Allowed, await EvaluateAsync(user, SecurityVersionClaim.ForVersion(1)));
    }

    [Fact]
    public async Task AReactivatedAccount_NeverRecoversTheTokensIssuedBeforeTheSuspension()
    {
        var admin = await SeedAdministratorAsync();
        UserId user = await SeedUserAsync();

        await using (LyriaDbContext context = Fixture.CreateContext())
        {
            Assert.True((await CreateWriter(context).SetUserStatusAsync(admin.UserId, user, UserStatus.Suspended, Token)).IsSuccess);
        }

        // El dominio no tiene Suspended -> Active; se simula una reactivacion hecha fuera de la API (SQL directo).
        await using (LyriaDbContext context = Fixture.CreateContext())
        {
            await context.Database.ExecuteSqlAsync(
                $"UPDATE Usuarios SET Estado = 'Active' WHERE UsuarioId = {user.Value.ToString().ToUpperInvariant()}", Token);
        }

        Assert.Equal(AuthorizationOutcome.Unauthenticated, await EvaluateAsync(user, SecurityVersionClaim.ForVersion(0)));
        Assert.Equal(AuthorizationOutcome.Allowed, await EvaluateAsync(user, SecurityVersionClaim.ForVersion(1)));
    }

    [Fact]
    public async Task AStaleTokenOnAnAdminEndpoint_IsUnauthenticated_NotForbidden_AndCarriesNoAdminAccess()
    {
        var admin = await SeedAdministratorAsync();
        await InvalidateInTransactionAsync(admin.UserId);

        await using LyriaDbContext context = Fixture.CreateContext();
        var evaluator = new PermissionEvaluator(
            new CurrentUser { UserId = admin.UserId, SecurityVersion = SecurityVersionClaim.ForVersion(0) },
            new AuthorizationReadService(context));

        Assert.Equal(AuthorizationOutcome.Unauthenticated, await evaluator.EvaluateAccessAsync(PermissionCodes.AdminManageUsers, Token));
    }

    [Fact]
    public void TheVersion_IsNeverExposedInThePublicContracts()
    {
        Type[] contracts =
        [
            typeof(Application.Features.Users.UserResponse),
            typeof(Application.Features.Users.CurrentUserResponse),
            typeof(Application.Features.Users.UserListItemResponse),
            typeof(Application.Features.Authentication.AuthenticatedUserResponse),
            typeof(Application.Features.Authentication.AuthenticationResponse)
        ];

        foreach (Type contract in contracts)
        {
            Assert.DoesNotContain(
                contract.GetProperties(),
                property => property.Name.Contains("Version", StringComparison.OrdinalIgnoreCase));
        }
    }
}
