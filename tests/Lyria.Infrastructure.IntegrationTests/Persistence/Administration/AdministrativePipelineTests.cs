using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Behaviors;
using Lyria.Application.Common.Results;
using Lyria.Application.Features.UserRestrictions;
using Lyria.Application.Features.UserRestrictions.GetByUserId;
using Lyria.Application.Features.UserRoles.Finalize;
using Lyria.Application.Features.Users;
using Lyria.Application.Features.Users.ChangeStatus;
using Lyria.Application.Features.Users.GetById;
using Lyria.Domain.Permissions;
using Lyria.Domain.Restrictions;
using Lyria.Domain.Roles;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRestrictions;
using Lyria.Domain.Users.UserRoles;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.Administration;
using Lyria.Infrastructure.Persistence.ReadServices;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.Administration;

/// <summary>
/// Ejecuta el pipeline de autorización con los componentes REALES —evaluador, lectura de
/// concesiones, <c>AuthorizationBehavior</c>, manejador y escritor administrativo— sobre SQLite.
/// No usa un evaluador que siempre autoriza. Limitaciones: SQLite no prueba <c>sp_getapplock</c>
/// (el bloqueo es un doble), la concurrencia ni la semántica de NULL del índice filtrado.
/// </summary>
public sealed class AdministrativePipelineTests : AdministrativeTestBase
{
    private sealed class CurrentUser : ICurrentUser
    {
        public UserId? UserId { get; set; }

        public SecurityVersionClaim SecurityVersion { get; set; } = SecurityVersionClaim.ForVersion(0);
    }

    private sealed class Scope : IAsyncDisposable
    {
        public required LyriaDbContext Context { get; init; }

        public required CurrentUser User { get; init; }

        public required PermissionEvaluator Evaluator { get; init; }

        public required AccessAudit Audit { get; init; }

        public required AdministrativeWriter Writer { get; init; }

        public ValueTask DisposeAsync() => Context.DisposeAsync();
    }

    private Scope Open(UserId? actor, string mobileRoleId = "")
    {
        LyriaDbContext context = Fixture.CreateContext();
        var user = new CurrentUser { UserId = actor };
        var recorder = new SecurityEventRecorder(
            Fixture.Options, TimeProvider.System, NullLogger<SecurityEventRecorder>.Instance);

        return new Scope
        {
            Context = context,
            User = user,
            Evaluator = new PermissionEvaluator(user, new AuthorizationReadService(context)),
            Audit = new AccessAudit(
                user, recorder, new SecurityEventThrottle(TimeProvider.System), NullLogger<AccessAudit>.Instance),
            Writer = CreateWriter(context, mobileRoleId)
        };
    }

    private static async Task<TResponse> SendAsync<TMessage, TResponse>(
        Scope scope,
        TMessage message,
        Func<TMessage, ValueTask<TResponse>> handler,
        Action? onHandlerStart = null)
        where TMessage : IMessage
    {
        var behavior = new AuthorizationBehavior<TMessage, TResponse>(
            scope.Evaluator, scope.Audit, NullLogger<AuthorizationBehavior<TMessage, TResponse>>.Instance);

        return await behavior.Handle(
            message,
            (m, _) =>
            {
                onHandlerStart?.Invoke();

                return handler(m);
            },
            Token);
    }

    // --- Escritura administrativa a través del pipeline ---

    [Fact]
    public async Task ChangeStatus_ByAnAdministrator_Succeeds_AndLeavesASuccessEvent()
    {
        var admin = await SeedAdministratorAsync();
        var second = await SeedAdministratorAsync();

        await using Scope scope = Open(admin.UserId);
        var handler = new ChangeUserStatusCommandHandler(scope.Writer, scope.User);

        Result result = await SendAsync(
            scope,
            new ChangeUserStatusCommand(second.UserId.Value, "Suspended"),
            command => handler.Handle(command, Token));

        Assert.True(result.IsSuccess);
        // Suspender invalida las sesiones: dos eventos de exito en la misma transaccion.
        List<SecurityEvent> events = await ReadEventsAsync();
        Assert.Equal(2, events.Count);
        SecurityEvent securityEvent = Assert.Single(events, e => e.EventType == SecurityEventTypes.UserStatusChanged);
        Assert.Equal(SecurityEventOutcome.Succeeded, securityEvent.Outcome);
        Assert.Equal(admin.UserId, securityEvent.ActorUserId);
        Assert.Contains(events, e => e.EventType == SecurityEventTypes.SessionsRevoked
                                      && e.Outcome == SecurityEventOutcome.Succeeded);
    }

    [Fact]
    public async Task ChangeStatus_ByAUserWithoutPermission_IsDeniedByTheBehavior_AndTheHandlerNeverRuns()
    {
        var admin = await SeedAdministratorAsync();
        UserId nobody = await SeedUserAsync();
        int handlerRuns = 0;

        await using Scope scope = Open(nobody);
        var handler = new ChangeUserStatusCommandHandler(scope.Writer, scope.User);

        Result result = await SendAsync(
            scope,
            new ChangeUserStatusCommand(admin.UserId.Value, "Suspended"),
            command => handler.Handle(command, Token),
            () => handlerRuns++);

        Assert.Equal("Authorization.Forbidden", result.Error.Code);
        Assert.Equal(0, handlerRuns);
        Assert.Equal(1, await CountAdministratorsAsync());
        SecurityEvent securityEvent = Assert.Single(await ReadEventsAsync());
        Assert.Equal(SecurityEventTypes.AccessDenied, securityEvent.EventType);
        Assert.Equal(SecurityEventOutcome.Denied, securityEvent.Outcome);
        Assert.Equal(PermissionCodes.AdminManageUsers, securityEvent.Code);
    }

    [Fact]
    public async Task ChangeStatus_OfTheLastAdministrator_Answers409_AndTheDataIsUnchanged()
    {
        var onlyAdmin = await SeedAdministratorAsync();

        await using Scope scope = Open(onlyAdmin.UserId);
        var handler = new ChangeUserStatusCommandHandler(scope.Writer, scope.User);

        Result result = await SendAsync(
            scope,
            new ChangeUserStatusCommand(onlyAdmin.UserId.Value, "Suspended"),
            command => handler.Handle(command, Token));

        Assert.Equal("Authorization.LastAdministrator", result.Error.Code);
        Assert.Equal(Application.Common.Errors.ErrorType.Conflict, result.Error.Type);
        Assert.Equal(1, await CountAdministratorsAsync());
    }

    [Fact]
    public async Task Finalize_ByASuspendedAdministrator_Answers401_AndNothingChanges()
    {
        var admin = await SeedAdministratorAsync();
        var other = await SeedAdministratorAsync();

        await using (LyriaDbContext context = Fixture.CreateContext())
        {
            User user = await context.Set<User>().SingleAsync(u => u.Id == admin.UserId, Token);
            user.ChangeStatus(UserStatus.Suspended);
            await context.SaveChangesAsync(Token);
        }

        await using Scope scope = Open(admin.UserId);
        var handler = new FinalizeUserRoleCommandHandler(scope.Writer, scope.User);

        Result result = await SendAsync(
            scope,
            new FinalizeUserRoleCommand(other.UserId.Value, other.AssignmentId.Value),
            command => handler.Handle(command, Token));

        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
        Assert.Null((await ReadAssignmentAsync(other.AssignmentId)).EndedAtUtc);
    }

    [Fact]
    public async Task Finalize_WithoutAnIdentity_Answers401_AndNothingChanges()
    {
        var admin = await SeedAdministratorAsync();

        await using Scope scope = Open(actor: null);
        var handler = new FinalizeUserRoleCommandHandler(scope.Writer, scope.User);

        Result result = await SendAsync(
            scope,
            new FinalizeUserRoleCommand(admin.UserId.Value, admin.AssignmentId.Value),
            command => handler.Handle(command, Token));

        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
        Assert.Empty(await ReadEventsAsync());
    }

    [Fact]
    public async Task AnEvaluatorFailure_AnswersAGenericFailure_AndTheWriteDoesNotHappen()
    {
        var admin = await SeedAdministratorAsync();
        var second = await SeedAdministratorAsync();
        int handlerRuns = 0;

        await using Scope scope = Open(admin.UserId);
        var failing = new PermissionEvaluator(scope.User, new ThrowingReader());
        var behavior = new AuthorizationBehavior<FinalizeUserRoleCommand, Result>(
            failing, scope.Audit, NullLogger<AuthorizationBehavior<FinalizeUserRoleCommand, Result>>.Instance);

        Result result = await behavior.Handle(
            new FinalizeUserRoleCommand(second.UserId.Value, second.AssignmentId.Value),
            (_, _) =>
            {
                handlerRuns++;

                return new ValueTask<Result>(Result.Success());
            },
            Token);

        Assert.Equal("Authorization.EvaluationFailed", result.Error.Code);
        Assert.DoesNotContain("secreto", result.Error.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, handlerRuns);
        Assert.Null((await ReadAssignmentAsync(second.AssignmentId)).EndedAtUtc);
    }

    private sealed class ThrowingReader : IAuthorizationReadService
    {
        public Task<UserPermissionGrants> GetUserGrantsAsync(UserId userId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Server=interno;Password=secreto");

        public Task<Domain.Establishments.EstablishmentId?> FindBranchEstablishmentIdAsync(
            Domain.Establishments.Branches.EstablishmentBranchId branchId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("secreto");
    }

    // --- Propiedad: perfil y restricciones personales con la lectura real ---

    [Fact]
    public async Task GetUser_TheOwnerAndAnAdministratorMayRead_AnotherUserMayNot()
    {
        var admin = await SeedAdministratorAsync();
        UserId owner = await SeedUserAsync();
        UserId stranger = await SeedUserAsync();

        async Task<Result<UserResponse>> ReadAs(UserId actor)
        {
            await using Scope scope = Open(actor);
            var handler = new GetUserByIdQueryHandler(new UserReadService(scope.Context));

            return await SendAsync(scope, new GetUserByIdQuery(owner.Value), query => handler.Handle(query, Token));
        }

        Assert.True((await ReadAs(owner)).IsSuccess);
        Assert.True((await ReadAs(admin.UserId)).IsSuccess);
        Assert.Equal("Authorization.Forbidden", (await ReadAs(stranger)).Error.Code);
    }

    [Fact]
    public async Task PersonalRestrictions_AreReadableOnlyByTheOwner_NotEvenByAnAdministrator()
    {
        var admin = await SeedAdministratorAsync();
        UserId owner = await SeedUserAsync();

        var restriction = Restriction.Create(RestrictionId.New(), $"R-{Guid.NewGuid():N}", null);
        await using (LyriaDbContext context = Fixture.CreateContext())
        {
            context.Set<Restriction>().Add(restriction);
            context.Set<UserRestriction>().Add(UserRestriction.Create(
                owner, restriction.Id, UserRestrictionImportanceLevels.High, SeededAtUtc));
            await context.SaveChangesAsync(Token);
        }

        async Task<Result<IReadOnlyList<UserRestrictionResponse>>> ReadAs(UserId actor)
        {
            await using Scope scope = Open(actor);
            var handler = new GetUserRestrictionsQueryHandler(
                new UserRestrictionReadService(scope.Context), new UserReadService(scope.Context));

            return await SendAsync(scope, new GetUserRestrictionsQuery(owner.Value), query => handler.Handle(query, Token));
        }

        Result<IReadOnlyList<UserRestrictionResponse>> own = await ReadAs(owner);
        Result<IReadOnlyList<UserRestrictionResponse>> byAdmin = await ReadAs(admin.UserId);

        Assert.True(own.IsSuccess);
        Assert.Single(own.Value);
        Assert.Equal("Authorization.Forbidden", byAdmin.Error.Code);
        // La denegación al administrador se registró como un evento de seguridad.
        Assert.Contains(await ReadEventsAsync(), e =>
            e.EventType == SecurityEventTypes.AccessDenied && e.ActorUserId == admin.UserId);
    }

    [Fact]
    public async Task ASuspendedOwner_CannotReadItsOwnRestrictions_401()
    {
        UserId suspended = await SeedUserAsync(UserStatus.Suspended);

        await using Scope scope = Open(suspended);
        var handler = new GetUserRestrictionsQueryHandler(
            new UserRestrictionReadService(scope.Context), new UserReadService(scope.Context));

        Result<IReadOnlyList<UserRestrictionResponse>> result = await SendAsync(
            scope, new GetUserRestrictionsQuery(suspended.Value), query => handler.Handle(query, Token));

        Assert.Equal("Authentication.NotAuthenticated", result.Error.Code);
    }

    // --- Asignaciones duplicadas (UX_UsuarioRoles_Vigente) ---
    // SQLite solo aplica el índice cuando las cinco columnas no son NULL: se usa alcance Branch con
    // establecimiento y sede. Con SQL Server real la unicidad también cubre Global y Establishment
    // (pendiente de validar).

    private static AssignRoleRequest BranchAssignment(UserId actor, UserId target, RoleId role) =>
        new(
            actor,
            target,
            role,
            ScopeType.Branch,
            Domain.Establishments.EstablishmentId.New(),
            Domain.Establishments.Branches.EstablishmentBranchId.New());

    [Fact]
    public async Task AssigningTheSameRoleAndScopeTwice_AnswersConflict409_WithoutADuplicateRow()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync();
        AssignRoleRequest request = BranchAssignment(admin.UserId, target, role);

        await using LyriaDbContext first = Fixture.CreateContext();
        Result<UserRoleId> created = await CreateWriter(first).AssignRoleAsync(request, Token);
        await using LyriaDbContext second = Fixture.CreateContext();
        Result<UserRoleId> duplicate = await CreateWriter(second).AssignRoleAsync(request, Token);

        Assert.True(created.IsSuccess);
        Assert.True(duplicate.IsFailure);
        Assert.Equal("UserRoles.AlreadyAssigned", duplicate.Error.Code);
        Assert.Equal(Application.Common.Errors.ErrorType.Conflict, duplicate.Error.Type);
        Assert.Equal(2, await CountAssignmentsAsync());
    }

    [Fact]
    public async Task AFailedDuplicate_LeavesTheContextUsable_AndNoSuccessEventForTheFailedAttempt()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync();
        AssignRoleRequest request = BranchAssignment(admin.UserId, target, role);

        await using LyriaDbContext context = Fixture.CreateContext();
        AdministrativeWriter writer = CreateWriter(context);

        await writer.AssignRoleAsync(request, Token);
        Result<UserRoleId> duplicate = await writer.AssignRoleAsync(request, Token);
        Result<UserRoleId> different = await writer.AssignRoleAsync(
            BranchAssignment(admin.UserId, target, role), Token);

        Assert.Equal("UserRoles.AlreadyAssigned", duplicate.Error.Code);
        Assert.True(different.IsSuccess);
        Assert.Equal(2, (await ReadEventsAsync()).Count(e => e.Outcome == SecurityEventOutcome.Succeeded));
    }

    [Fact]
    public async Task AnotherDatabaseError_IsNotTurnedIntoAConflict_ItPropagates()
    {
        var admin = await SeedAdministratorAsync();
        UserId target = await SeedUserAsync();
        RoleId role = await SeedRoleAsync();
        Lock.AfterAcquired = _ => throw new DbUpdateException(
            "otra restriccion", new InvalidOperationException("FOREIGN KEY constraint failed"));

        await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            await using LyriaDbContext context = Fixture.CreateContext();
            await CreateWriter(context).AssignRoleAsync(
                new AssignRoleRequest(admin.UserId, target, role, ScopeType.Global, null, null), Token);
        });

        Assert.Equal(1, await CountAssignmentsAsync());
    }

    // --- Auditoría transaccional ---

    [Fact]
    public async Task IfTheSuccessEventCannotBePersisted_TheAdministrativeOperationIsRolledBack()
    {
        var admin = await SeedAdministratorAsync();
        var second = await SeedAdministratorAsync();

        await using (LyriaDbContext context = Fixture.CreateContext())
        {
            // Simula que EventosSeguridad rechaza la escritura (por ejemplo, permisos de base de datos).
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER bloquea_eventos BEFORE INSERT ON EventosSeguridad " +
                "BEGIN SELECT RAISE(ABORT, 'auditoria no disponible'); END;",
                Token);
        }

        await using LyriaDbContext writerContext = Fixture.CreateContext();

        await Assert.ThrowsAnyAsync<Exception>(() => CreateWriter(writerContext).FinalizeAssignmentAsync(
            admin.UserId, second.UserId, second.AssignmentId, Token));

        // La operación no quedó a medias: la asignación sigue vigente y no hay evento alguno.
        Assert.Null((await ReadAssignmentAsync(second.AssignmentId)).EndedAtUtc);
        Assert.Equal(2, await CountAdministratorsAsync());
        Assert.Empty(await ReadEventsAsync());
    }

    [Fact]
    public async Task IfTheIndependentWriterFails_TheDenialStillHoldsAndNothingIsGranted()
    {
        UserId nobody = await SeedUserAsync();
        await using (LyriaDbContext context = Fixture.CreateContext())
        {
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER bloquea_eventos BEFORE INSERT ON EventosSeguridad " +
                "BEGIN SELECT RAISE(ABORT, 'auditoria no disponible'); END;",
                Token);
        }

        await using LyriaDbContext writerContext = Fixture.CreateContext();
        Result result = await CreateWriter(writerContext).SetUserStatusAsync(
            nobody, nobody, UserStatus.Suspended, Token);

        Assert.Equal("Authorization.Forbidden", result.Error.Code);
        Assert.True(SecurityLog.ContainsMessage("No se pudo registrar el evento de seguridad"));
        Assert.DoesNotContain("auditoria no disponible", SecurityLog.ToString(), StringComparison.Ordinal);
    }

    // --- Reconocimiento exacto de la violación del índice ---

    [Theory]
    [InlineData(2601, "Cannot insert duplicate key row in object 'dbo.UsuarioRoles' with unique index 'UX_UsuarioRoles_Vigente'.", true)]
    [InlineData(2627, "Violation of UNIQUE KEY constraint 'UX_UsuarioRoles_Vigente'.", true)]
    [InlineData(2601, "Cannot insert duplicate key row in object 'dbo.Usuarios' with unique index 'UX_Usuarios_Email'.", false)]
    [InlineData(2627, "Violation of PRIMARY KEY constraint 'PK_UsuarioRoles'.", false)]
    [InlineData(547, "The INSERT statement conflicted with the FOREIGN KEY constraint 'FK_UsuarioRoles_Roles_RolId' 'UX_UsuarioRoles_Vigente'.", false)]
    [InlineData(1205, "Transaction was deadlocked 'UX_UsuarioRoles_Vigente'.", false)]
    [InlineData(2601, null, false)]
    public void ASqlServerError_IsRecognizedOnlyForTheActiveAssignmentIndex(int number, string? message, bool expected)
    {
        Assert.Equal(expected, UniqueConstraintViolation.IsSqlServerViolation(number, message));
    }

    [Theory]
    [InlineData("SQLite Error 19: 'UNIQUE constraint failed: UsuarioRoles.UsuarioId, UsuarioRoles.RolId, UsuarioRoles.AlcanceTipo, UsuarioRoles.EstablecimientoId, UsuarioRoles.SedeId'.", true)]
    [InlineData("SQLite Error 19: 'UNIQUE constraint failed: Usuarios.Email'.", false)]
    [InlineData("SQLite Error 19: 'UNIQUE constraint failed: UsuarioRoles.UsuarioId, UsuarioRoles.RolId'.", false)]
    [InlineData("SQLite Error 19: 'FOREIGN KEY constraint failed'.", false)]
    [InlineData(null, false)]
    public void ASqliteError_IsRecognizedOnlyForTheSameColumns(string? message, bool expected)
    {
        Assert.Equal(expected, UniqueConstraintViolation.IsSqliteViolation(message));
    }
}
