using System.Reflection;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Features.BranchImages.Create;
using Lyria.Application.Features.EstablishmentBranches.Create;
using Lyria.Application.Features.EstablishmentBranches.Update;
using Lyria.Application.Features.EstablishmentBranches.UpdateStatus;
using Lyria.Application.Features.Establishments.Create;
using Lyria.Application.Features.Establishments.Update;
using Lyria.Application.Features.Restrictions.Create;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Establishments.Categories;
using Lyria.Domain.Permissions;
using Lyria.Domain.Roles;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.ReadServices;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.Administration;

/// <summary>
/// Alcances de establecimientos y sedes con el evaluador real y la lectura real de concesiones sobre
/// SQLite, usando los mensajes reales de la API. Las sedes y los establecimientos existen en la base,
/// de modo que el establecimiento de cada sede se resuelve con la consulta real. SQLite no prueba el
/// bloqueo ni la concurrencia.
/// </summary>
public sealed class ScopedAuthorizationRelationalTests : AdministrativeTestBase
{
    private sealed class CurrentUser : ICurrentUser
    {
        public UserId? UserId { get; set; }

        public SecurityVersionClaim SecurityVersion { get; set; } = SecurityVersionClaim.ForVersion(0);
    }

    private EstablishmentId _e1;
    private EstablishmentId _e2;
    private EstablishmentBranchId _b1;
    private EstablishmentBranchId _b2;
    private EstablishmentBranchId _b3;

    private async Task SeedWorldAsync()
    {
        var category = EstablishmentCategoryId.New();
        _e1 = EstablishmentId.New();
        _e2 = EstablishmentId.New();
        _b1 = EstablishmentBranchId.New();
        _b2 = EstablishmentBranchId.New();
        _b3 = EstablishmentBranchId.New();

        EstablishmentBranch Branch(EstablishmentBranchId id, EstablishmentId parent, string name) =>
            EstablishmentBranch.Create(
                id, parent, name, "Calle", "1", null, "Centro", "Ciudad", "Provincia", "1000", "Pais",
                -34.5m, -58.4m, null, null, null, "America/Argentina/Buenos_Aires");

        await using LyriaDbContext context = Fixture.CreateContext();
        context.Set<EstablishmentCategory>().Add(EstablishmentCategory.Create(category, "Restaurante", null, null, 1));
        context.Set<Establishment>().Add(Establishment.Create(_e1, category, "Uno", "uno", null, null, null, null, null, null));
        context.Set<Establishment>().Add(Establishment.Create(_e2, category, "Dos", "dos", null, null, null, null, null, null));
        context.Set<EstablishmentBranch>().Add(Branch(_b1, _e1, "Sede 1"));
        context.Set<EstablishmentBranch>().Add(Branch(_b3, _e1, "Sede 3"));
        context.Set<EstablishmentBranch>().Add(Branch(_b2, _e2, "Sede 2"));
        await context.SaveChangesAsync(Token);
    }

    private async Task<UserId> ManagerAsync(
        ScopeType scope,
        EstablishmentId? establishment,
        EstablishmentBranchId? branch,
        params string[] codes)
    {
        UserId user = await SeedUserAsync();
        RoleId role = await SeedRoleAsync(true, codes);
        await AssignAsync(user, role, scope, establishment, branch);

        return user;
    }

    private async Task<AuthorizationOutcome> AuthorizeAsync(UserId? actor, IAuthorizedRequest request)
    {
        await using LyriaDbContext context = Fixture.CreateContext();
        var evaluator = new PermissionEvaluator(new CurrentUser { UserId = actor }, new AuthorizationReadService(context));

        foreach (AccessRequirement requirement in request.AccessRequirements)
        {
            AuthorizationOutcome outcome = await evaluator.EvaluateAsync(requirement, Token);

            if (outcome != AuthorizationOutcome.Denied)
            {
                return outcome;
            }
        }

        return AuthorizationOutcome.Denied;
    }

    /// <summary>Crea un mensaje real rellenando sus parámetros: los identificadores con el valor indicado.</summary>
    private static T Message<T>(Guid id)
        where T : IAuthorizedRequest
    {
        ConstructorInfo constructor = typeof(T).GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();

        object?[] arguments = [.. constructor.GetParameters().Select(p =>
        {
            Type type = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;

            return type == typeof(Guid) ? id : type == typeof(string) ? "valor" : p.HasDefaultValue ? p.DefaultValue : null;
        })];

        return (T)constructor.Invoke(arguments);
    }

    private const AuthorizationOutcome Allowed = AuthorizationOutcome.Allowed;
    private const AuthorizationOutcome Denied = AuthorizationOutcome.Denied;

    [Fact]
    public async Task AnEstablishmentManager_UpdatesItsEstablishment_NotAnother()
    {
        await SeedWorldAsync();
        UserId manager = await ManagerAsync(ScopeType.Establishment, _e1, null, PermissionCodes.EstablishmentsUpdate);

        Assert.Equal(Allowed, await AuthorizeAsync(manager, Message<UpdateEstablishmentCommand>(_e1.Value)));
        Assert.Equal(Denied, await AuthorizeAsync(manager, Message<UpdateEstablishmentCommand>(_e2.Value)));
    }

    [Fact]
    public async Task AnEstablishmentManager_ManagesTheBranchesOfItsEstablishment_NotThoseOfAnother()
    {
        await SeedWorldAsync();
        UserId manager = await ManagerAsync(
            ScopeType.Establishment, _e1, null, PermissionCodes.BranchesUpdate, PermissionCodes.BranchesManageImages);

        Assert.Equal(Allowed, await AuthorizeAsync(manager, Message<UpdateEstablishmentBranchCommand>(_b1.Value)));
        Assert.Equal(Allowed, await AuthorizeAsync(manager, Message<UpdateEstablishmentBranchCommand>(_b3.Value)));
        Assert.Equal(Denied, await AuthorizeAsync(manager, Message<UpdateEstablishmentBranchCommand>(_b2.Value)));
        Assert.Equal(Allowed, await AuthorizeAsync(manager, Message<CreateBranchImageCommand>(_b1.Value)));
        Assert.Equal(Denied, await AuthorizeAsync(manager, Message<CreateBranchImageCommand>(_b2.Value)));
    }

    [Fact]
    public async Task AnEstablishmentManager_CreatesBranchesOnlyInItsEstablishment()
    {
        await SeedWorldAsync();
        UserId manager = await ManagerAsync(ScopeType.Establishment, _e1, null, PermissionCodes.BranchesCreate);

        Assert.Equal(Allowed, await AuthorizeAsync(manager, Message<CreateEstablishmentBranchCommand>(_e1.Value)));
        Assert.Equal(Denied, await AuthorizeAsync(manager, Message<CreateEstablishmentBranchCommand>(_e2.Value)));
    }

    [Fact]
    public async Task ABranchManager_ManagesOnlyItsBranch()
    {
        await SeedWorldAsync();
        UserId manager = await ManagerAsync(
            ScopeType.Branch, _e1, _b1, PermissionCodes.BranchesUpdate, PermissionCodes.BranchesManageImages);

        Assert.Equal(Allowed, await AuthorizeAsync(manager, Message<UpdateEstablishmentBranchCommand>(_b1.Value)));
        Assert.Equal(Denied, await AuthorizeAsync(manager, Message<UpdateEstablishmentBranchCommand>(_b3.Value)));
        Assert.Equal(Denied, await AuthorizeAsync(manager, Message<UpdateEstablishmentBranchCommand>(_b2.Value)));
        Assert.Equal(Denied, await AuthorizeAsync(manager, Message<CreateBranchImageCommand>(_b3.Value)));
    }

    [Fact]
    public async Task ABranchAssignment_DoesNotAuthorizeUpdatingTheParentEstablishment_NorCreatingBranches()
    {
        await SeedWorldAsync();
        UserId manager = await ManagerAsync(
            ScopeType.Branch,
            _e1,
            _b1,
            PermissionCodes.EstablishmentsUpdate,
            PermissionCodes.BranchesCreate,
            PermissionCodes.BranchesUpdate);

        Assert.Equal(Denied, await AuthorizeAsync(manager, Message<UpdateEstablishmentCommand>(_e1.Value)));
        Assert.Equal(Denied, await AuthorizeAsync(manager, Message<CreateEstablishmentBranchCommand>(_e1.Value)));
        Assert.Equal(Allowed, await AuthorizeAsync(manager, Message<UpdateEstablishmentBranchCommand>(_b1.Value)));
    }

    [Fact]
    public async Task GlobalOnlyPermissions_RequireAGlobalAssignment_AScopedOneDoesNotGrantThem()
    {
        await SeedWorldAsync();
        UserId scoped = await ManagerAsync(
            ScopeType.Establishment,
            _e1,
            null,
            PermissionCodes.EstablishmentsCreate,
            PermissionCodes.BranchesChangeStatus,
            PermissionCodes.AdminManageCatalogs);
        UserId global = await ManagerAsync(
            ScopeType.Global,
            null,
            null,
            PermissionCodes.EstablishmentsCreate,
            PermissionCodes.BranchesChangeStatus,
            PermissionCodes.AdminManageCatalogs);

        foreach (IAuthorizedRequest request in new IAuthorizedRequest[]
                 {
                     Message<CreateEstablishmentCommand>(Guid.NewGuid()),
                     Message<UpdateEstablishmentBranchStatusCommand>(_b1.Value),
                     Message<CreateRestrictionCommand>(Guid.NewGuid())
                 })
        {
            Assert.Equal(Denied, await AuthorizeAsync(scoped, request));
            Assert.Equal(Allowed, await AuthorizeAsync(global, request));
        }
    }

    [Fact]
    public async Task APermissionFromOneAssignment_IsNeverCombinedWithTheScopeOfAnother()
    {
        await SeedWorldAsync();
        UserId user = await SeedUserAsync();
        await AssignAsync(user, await SeedRoleAsync(true, PermissionCodes.BranchesUpdate), ScopeType.Establishment, _e2);
        await AssignAsync(user, await SeedRoleAsync(true, PermissionCodes.BranchesManageImages), ScopeType.Establishment, _e1);

        Assert.Equal(Denied, await AuthorizeAsync(user, Message<UpdateEstablishmentBranchCommand>(_b1.Value)));
        Assert.Equal(Allowed, await AuthorizeAsync(user, Message<UpdateEstablishmentBranchCommand>(_b2.Value)));
        Assert.Equal(Denied, await AuthorizeAsync(user, Message<CreateBranchImageCommand>(_b2.Value)));
        Assert.Equal(Allowed, await AuthorizeAsync(user, Message<CreateBranchImageCommand>(_b1.Value)));
    }

    [Theory]
    [InlineData(UserStatus.Suspended)]
    [InlineData(UserStatus.Deleted)]
    public async Task ASuspendedOrDeletedManager_IsNotAuthenticated_EvenWithTheAssignmentStillActive(UserStatus status)
    {
        await SeedWorldAsync();
        UserId user = await SeedUserAsync(status);
        await AssignAsync(
            user, await SeedRoleAsync(true, PermissionCodes.EstablishmentsUpdate), ScopeType.Establishment, _e1);

        Assert.Equal(
            AuthorizationOutcome.Unauthenticated,
            await AuthorizeAsync(user, Message<UpdateEstablishmentCommand>(_e1.Value)));
    }

    [Fact]
    public async Task ANonExistentBranch_IsCoveredOnlyByAGlobalAssignment()
    {
        await SeedWorldAsync();
        UserId establishmentManager = await ManagerAsync(
            ScopeType.Establishment, _e1, null, PermissionCodes.BranchesUpdate);
        UserId global = await ManagerAsync(ScopeType.Global, null, null, PermissionCodes.BranchesUpdate);

        Assert.Equal(Denied, await AuthorizeAsync(establishmentManager, Message<UpdateEstablishmentBranchCommand>(Guid.NewGuid())));
        Assert.Equal(Allowed, await AuthorizeAsync(global, Message<UpdateEstablishmentBranchCommand>(Guid.NewGuid())));
    }

    [Fact]
    public async Task AnAnonymousCaller_IsNeverAuthorized()
    {
        await SeedWorldAsync();

        Assert.Equal(
            AuthorizationOutcome.Unauthenticated,
            await AuthorizeAsync(null, Message<UpdateEstablishmentBranchCommand>(_b1.Value)));
    }
}
