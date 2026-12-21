using System.Reflection;
using Lyria.Api.Authorization;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Common.Results;
using Lyria.Domain.Permissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace Lyria.ArchitectureTests;

/// <summary>
/// Protege la entrega 6: los 21 endpoints de usuarios, restricciones personales, asignaciones y
/// roles declaran la política correcta, su mensaje declara la autorización requerida (incluida la
/// propiedad del recurso concreto), los handlers administrativos solo escriben mediante el
/// escritor transaccional y nada de otros niveles quedó protegido por accidente.
/// </summary>
public class ProtectedEndpointsArchitectureTests
{
    private const string Own = "[Authorize]";
    private const string Contained = PermissionPolicies.ContainedPolicyName;

    private static readonly Assembly ApiAssembly = typeof(Api.Program).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(PermissionEvaluator).Assembly;

    private sealed record Expectation(
        string Controller,
        string Action,
        string Policy,
        string Message,
        bool MessageReturnsResult,
        (string Code, AuthorizationTargetKind Kind)[] Requirements);

    private static readonly (string Code, AuthorizationTargetKind Kind) ManageUsers =
        (PermissionCodes.AdminManageUsers, AuthorizationTargetKind.Global);

    private static readonly (string Code, AuthorizationTargetKind Kind) ManageRoles =
        (PermissionCodes.AdminManageRoles, AuthorizationTargetKind.Global);

    private static readonly (string Code, AuthorizationTargetKind Kind) AssignRoles =
        (PermissionCodes.AdminAssignRoles, AuthorizationTargetKind.Global);

    private static readonly (string Code, AuthorizationTargetKind Kind) ReadOwn =
        (PermissionCodes.ProfilesReadOwn, AuthorizationTargetKind.Owner);

    private static readonly (string Code, AuthorizationTargetKind Kind) UpdateOwn =
        (PermissionCodes.ProfilesUpdateOwn, AuthorizationTargetKind.Owner);

    private static readonly (string Code, AuthorizationTargetKind Kind) ManageDietary =
        (PermissionCodes.ProfilesManageDietaryNeeds, AuthorizationTargetKind.Owner);

    private static readonly Expectation[] Matrix =
    [
        new("UsersController", "Create", Contained, "CreateUserCommand", true, []),
        new("UsersController", "List", PermissionCodes.AdminManageUsers, "GetUsersQuery", false, [ManageUsers]),
        new("UsersController", "GetById", Own, "GetUserByIdQuery", true, [ReadOwn, ManageUsers]),
        new("UsersController", "Update", Own, "UpdateUserCommand", true, [UpdateOwn]),
        new("UsersController", "ChangeEmail", Contained, "ChangeUserEmailCommand", true, []),
        new("UsersController", "ChangePassword", Contained, "ChangeUserPasswordCommand", true, []),
        new("UsersController", "ChangeStatus", PermissionCodes.AdminManageUsers, "ChangeUserStatusCommand", true, [ManageUsers]),
        new("UserRestrictionsController", "GetByUserId", Own, "GetUserRestrictionsQuery", true, [ReadOwn]),
        new("UserRestrictionsController", "GetById", Own, "GetUserRestrictionByIdQuery", true, [ReadOwn]),
        new("UserRestrictionsController", "Assign", Own, "AssignRestrictionToUserCommand", true, [ManageDietary]),
        new("UserRestrictionsController", "Update", Own, "UpdateUserRestrictionCommand", true, [ManageDietary]),
        new("UserRestrictionsController", "Remove", Own, "RemoveRestrictionFromUserCommand", true, [ManageDietary]),
        new("UserRolesController", "GetByUserId", PermissionCodes.AdminAssignRoles, "GetUserRolesQuery", true, [AssignRoles]),
        new("UserRolesController", "Assign", PermissionCodes.AdminAssignRoles, "AssignRoleToUserCommand", true, [AssignRoles]),
        new("UserRolesController", "SetActiveStatus", PermissionCodes.AdminAssignRoles, "SetUserRoleActiveStatusCommand", true, [AssignRoles]),
        new("UserRolesController", "Finalize", PermissionCodes.AdminAssignRoles, "FinalizeUserRoleCommand", true, [AssignRoles]),
        new("RolesController", "Create", PermissionCodes.AdminManageRoles, "CreateRoleCommand", true, [ManageRoles]),
        new("RolesController", "List", PermissionCodes.AdminManageRoles, "GetRolesQuery", false, [ManageRoles]),
        new("RolesController", "GetById", PermissionCodes.AdminManageRoles, "GetRoleByIdQuery", true, [ManageRoles]),
        new("RolesController", "Update", PermissionCodes.AdminManageRoles, "UpdateRoleCommand", true, [ManageRoles]),
        new("RolesController", "SetActiveStatus", PermissionCodes.AdminManageRoles, "SetRoleActiveStatusCommand", true, [ManageRoles])
    ];

    public static TheoryData<string, string> Endpoints()
    {
        var data = new TheoryData<string, string>();

        foreach (Expectation e in Matrix)
        {
            data.Add(e.Controller, e.Action);
        }

        return data;
    }

    private static Expectation Find(string controller, string action) =>
        Matrix.Single(e => e.Controller == controller && e.Action == action);

    private static Type Controller(string name) =>
        Assert.Single(ApiAssembly.GetTypes(), t => t.Name == name);

    private static MethodInfo Action(string controller, string action) =>
        Assert.Single(
            Controller(controller).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
            m => m.Name == action);

    private static string EffectivePolicy(MethodInfo action)
    {
        AuthorizeAttribute[] attributes =
        [
            .. action.GetCustomAttributes<AuthorizeAttribute>(inherit: true),
            .. action.DeclaringType!.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
        ];

        Assert.NotEmpty(attributes);

        string[] policies = [.. attributes.Select(a => a.Policy ?? Own).Distinct()];

        return Assert.Single(policies);
    }

    private static Type Message(string name) =>
        Assert.Single(ApplicationAssembly.GetTypes(), t => t.Name == name && !t.IsAbstract);

    private static object Instantiate(Type type, out Guid userId)
    {
        userId = Guid.NewGuid();
        Guid captured = userId;
        ConstructorInfo constructor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();

        object?[] arguments = [.. constructor.GetParameters().Select(p =>
        {
            Type t = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;

            if (t == typeof(Guid))
            {
                return p.Name is "UserId" or "Id" ? (object)captured : Guid.NewGuid();
            }

            if (t == typeof(string))
            {
                return "valor";
            }

            if (t == typeof(bool))
            {
                return true;
            }

            if (t == typeof(int))
            {
                return 1;
            }

            return p.HasDefaultValue ? p.DefaultValue : null;
        })];

        return constructor.Invoke(arguments);
    }

    // --- Políticas por endpoint ---

    [Fact]
    public void TheFourControllers_ExposeExactlyTheTwentyOneEndpointsOfTheMatrix()
    {
        string[] controllers = ["UsersController", "UserRestrictionsController", "UserRolesController", "RolesController"];

        int actions = controllers.Sum(name => Controller(name)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Count(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()));

        // 21 de la matriz + los cinco endpoints propios (/me, /me/restrictions, desde la entrega 8.2.2 PATCH /me/password y,
        // desde la 8.2.3, POST /me/email-change/request y /me/email-change/confirm).
        Assert.Equal(Matrix.Length + 5, actions);
        Assert.Equal(21, Matrix.Length);
    }

    [Theory]
    [MemberData(nameof(Endpoints))]
    public void EveryEndpoint_DeclaresTheExpectedPolicy(string controller, string action)
    {
        Expectation expected = Find(controller, action);

        Assert.Equal(expected.Policy, EffectivePolicy(Action(controller, action)));
    }

    [Fact]
    public void EveryDeclaredPolicy_IsAPermissionOfTheCatalog_OrTheContainmentPolicy()
    {
        string[] policies = [.. ApiAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods().Cast<MemberInfo>().Append(t))
            .SelectMany(member => member.GetCustomAttributes<AuthorizeAttribute>())
            .Select(a => a.Policy)
            .Where(policy => policy is not null)
            .Select(policy => policy!)
            .Distinct()];

        Assert.All(policies, policy =>
            Assert.True(
                PermissionCatalog.Contains(policy) || policy == PermissionPolicies.ContainedPolicyName,
                $"La política '{policy}' no existe."));
    }

    [Fact]
    public void ThePrivilegedPolicies_ThatProtectAdminEndpoints_AreGlobalOnly_SoTheGateIsAlreadyComplete()
    {
        foreach (string policy in Matrix.Select(e => e.Policy).Where(PermissionCatalog.Contains).Distinct())
        {
            Assert.Equal(PermissionKind.GlobalOnly, PermissionCatalog.Find(policy)!.Kind);
        }
    }

    // --- Mensajes: autorización requerida, propiedad y recurso concreto ---

    [Theory]
    [MemberData(nameof(Endpoints))]
    public void EveryMessage_DeclaresItsAuthorization_WhenItCanBeDenied(string controller, string action)
    {
        Expectation expected = Find(controller, action);
        Type message = Message(expected.Message);

        if (!expected.MessageReturnsResult)
        {
            // No devuelve Result: el Behavior no podría denegarlo con un error tipado, así que la
            // protección es el Gate con un permiso solo Global (comprobado arriba).
            Assert.False(typeof(IAuthorizedRequest).IsAssignableFrom(message));
            Assert.Equal(PermissionKind.GlobalOnly, PermissionCatalog.Find(expected.Policy)!.Kind);

            return;
        }

        Assert.True(typeof(IAuthorizedRequest).IsAssignableFrom(message), $"{message.Name} no declara su autorización.");

        var request = (IAuthorizedRequest)Instantiate(message, out Guid routeUserId);

        Assert.Equal(
            expected.Requirements.Select(r => (r.Code, r.Kind)),
            request.AccessRequirements.Select(r => (r.PermissionCode, r.Target.Kind)));

        // La propiedad se comprueba contra el recurso de la ruta, no contra un valor arbitrario.
        foreach (AccessRequirement requirement in request.AccessRequirements
                     .Where(r => r.Target.Kind == AuthorizationTargetKind.Owner))
        {
            Assert.Equal(routeUserId, requirement.Target.OwnerId!.Value.Value);
        }
    }

    [Fact]
    public void TheContainedMessages_HaveNoRequirement_SoTheyCanNeverRun()
    {
        foreach (Expectation e in Matrix.Where(e => e.Policy == Contained))
        {
            var request = (IAuthorizedRequest)Instantiate(Message(e.Message), out _);

            Assert.Empty(request.AccessRequirements);
        }
    }

    [Fact]
    public void ThePersonalRestrictions_AreOwnerOnly_NoAdministratorPermissionIsAccepted()
    {
        foreach (Expectation e in Matrix.Where(e => e.Controller == "UserRestrictionsController"))
        {
            var request = (IAuthorizedRequest)Instantiate(Message(e.Message), out _);

            Assert.All(request.AccessRequirements, r =>
            {
                Assert.StartsWith("profiles:", r.PermissionCode, StringComparison.Ordinal);
                Assert.Equal(AuthorizationTargetKind.Owner, r.Target.Kind);
            });
        }
    }

    [Fact]
    public void TheProfileUpdate_IsOwnerOnly_TheAdministratorVariantIsStillPending()
    {
        var request = (IAuthorizedRequest)Instantiate(Message("UpdateUserCommand"), out _);

        AccessRequirement only = Assert.Single(request.AccessRequirements);
        Assert.Equal(PermissionCodes.ProfilesUpdateOwn, only.PermissionCode);
    }

    // --- Un único camino de escritura ---

    private static readonly string[] WriterHandlers =
    [
        "AssignRoleToUserCommandHandler", "SetUserRoleActiveStatusCommandHandler", "FinalizeUserRoleCommandHandler",
        "SetRoleActiveStatusCommandHandler", "ChangeUserStatusCommandHandler"
    ];

    [Fact]
    public void TheFiveAdministrativeHandlers_WriteOnlyThroughTheTransactionalWriter()
    {
        foreach (string name in WriterHandlers)
        {
            Type handler = Message(name);
            ConstructorInfo constructor = Assert.Single(handler.GetConstructors());
            Type[] dependencies = [.. constructor.GetParameters().Select(p => p.ParameterType)];

            Assert.Contains(typeof(IAdministrativeWriter), dependencies);
            Assert.Contains(typeof(ICurrentUser), dependencies);
            Assert.DoesNotContain(typeof(IUserRoleRepository), dependencies);
            Assert.DoesNotContain(typeof(TimeProvider), dependencies);

            // Los repositorios de Roles y Usuarios no se escriben aquí: solo se leen para validar.
            string source = ReadHandlerSource(name);

            Assert.DoesNotContain("SaveChangesAsync", source, StringComparison.Ordinal);
            Assert.DoesNotContain("AddAsync", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NoHandlerOfUsersRolesOrAssignments_MutatesPrivilegesByOtherMeans()
    {
        string[] mutators = [".Activate(", ".Deactivate(", ".Finalize(", ".ChangeStatus(", "RolePermission.Create"];

        foreach (string folder in new[] { "Users", "Roles", "UserRoles" })
        {
            foreach (string file in Directory.EnumerateFiles(
                         Path.Combine(Root, "src", "Lyria.Application", "Features", folder), "*.cs", SearchOption.AllDirectories))
            {
                string source = File.ReadAllText(file);

                foreach (string mutator in mutators)
                {
                    Assert.False(
                        source.Contains(mutator, StringComparison.Ordinal),
                        $"{Path.GetFileName(file)} muta privilegios sin pasar por IAdministrativeWriter ({mutator}).");
                }
            }
        }
    }

    [Fact]
    public void OnlyTheFiveHandlers_UseTheAdministrativeWriter_AndNoControllerDoes()
    {
        string[] users = [.. Directory.EnumerateFiles(
                Path.Combine(Root, "src", "Lyria.Application", "Features"), "*.cs", SearchOption.AllDirectories)
            .Where(file => File.ReadAllText(file).Contains("IAdministrativeWriter", StringComparison.Ordinal))
            .Select(file => Path.GetFileNameWithoutExtension(file))
            .Order(StringComparer.Ordinal)];

        Assert.Equal([.. WriterHandlers.Order(StringComparer.Ordinal)], users);

        Assert.DoesNotContain(
            Directory.EnumerateFiles(Path.Combine(Root, "src", "Lyria.Api"), "*.cs", SearchOption.AllDirectories),
            file => File.ReadAllText(file).Contains("IAdministrativeWriter", StringComparison.Ordinal));
    }

    // --- Lo que no debe cambiar ---

    [Fact]
    public void TheControllersOutsideLevelsOneToThree_DeclareNoAuthorization_TheyArePublicByDesign()
    {
        // Sustituye a la garantía de la entrega 6 («los demás controladores siguen sin protección»): desde
        // la entrega 7 solo los públicos y los de autenticación, verificación y registro no se protegen.
        string[] publicControllers =
        [
            "AuthenticationController.cs", "EmailVerificationController.cs", "MobileRegistrationsController.cs",
            "PublicBranchesController.cs", "PublicEstablishmentsController.cs", "PublicFiltersController.cs"
        ];

        string[] files = [.. Directory.EnumerateFiles(
                Path.Combine(Root, "src", "Lyria.Api", "Controllers"), "*.cs", SearchOption.AllDirectories)
            .Where(file => publicControllers.Contains(Path.GetFileName(file)))];

        Assert.Equal(publicControllers.Length, files.Length);
        Assert.DoesNotContain(files, file => File.ReadAllText(file).Contains("[Authorize", StringComparison.Ordinal));
    }

    [Fact]
    public void TheOwnEndpoints_KeepTheirAuthorizeAndRoutes()
    {
        string source = File.ReadAllText(Path.Combine(
            Root, "src", "Lyria.Api", "Controllers", "V1", "UsersController.cs"));

        Assert.Contains("[HttpGet(\"me\")]", source, StringComparison.Ordinal);
        Assert.Contains("[HttpGet(\"me/restrictions\")]", source, StringComparison.Ordinal);
        Assert.Contains("[HttpPut(\"{userId:guid}\")]", source, StringComparison.Ordinal);
    }

    private static string ReadHandlerSource(string handlerName) =>
        File.ReadAllText(Directory.EnumerateFiles(
                Path.Combine(Root, "src", "Lyria.Application", "Features"), handlerName + ".cs", SearchOption.AllDirectories)
            .Single());

    private static string Root => FindRoot();

    private static string FindRoot()
    {
        string? directory = AppContext.BaseDirectory;

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory, "Lyria.slnx")))
            {
                return directory;
            }

            directory = Directory.GetParent(directory)?.FullName;
        }

        throw new InvalidOperationException("No se encontró la raíz del repositorio.");
    }

}
