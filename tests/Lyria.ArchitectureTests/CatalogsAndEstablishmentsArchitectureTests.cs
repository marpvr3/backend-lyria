using System.Reflection;
using Lyria.Api.Authorization;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.Permissions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Xunit;

namespace Lyria.ArchitectureTests;

/// <summary>
/// Protege la entrega 7: los 49 endpoints de catálogos, establecimientos, sedes y contenido de sedes
/// declaran la política correcta, su mensaje exige el mismo permiso con el alcance del recurso de la
/// ruta, las lecturas sin política aprobada están contenidas y solo las lecturas públicas documentadas
/// permanecen sin protección.
/// </summary>
public class CatalogsAndEstablishmentsArchitectureTests
{
    private const string Public = "(público)";
    private const string Contained = PermissionPolicies.ContainedPolicyName;

    private enum Target
    {
        None,
        Global,
        Establishment,
        Branch
    }

    private sealed record Expectation(
        string Controller,
        string Action,
        string Policy,
        string[] Messages,
        bool ReturnsResult,
        string? Code,
        Target Target);

    private static Expectation Write(string controller, string action, string message, string code, Target target) =>
        new(controller, action, code, [message], true, code, target);

    private static Expectation ContainedRead(string controller, string action, string message, bool returnsResult) =>
        new(controller, action, Contained, [message], returnsResult, null, Target.None);

    /// <summary>
    /// Escritura abierta a cualquier persona autenticada con cuenta activa: la política es el permiso base de carga de
    /// imágenes y la decide únicamente el Gate (no hay recurso con dueño que comprobar), por lo que el mensaje no
    /// declara requisitos de acceso. Los manejadores vuelven a comprobar el permiso base por su cuenta.
    /// </summary>
    private static Expectation GateOnlyBase(string controller, string action, string message) =>
        new(controller, action, PermissionCodes.MediaUploadImages, [message], true, null, Target.None);

    private static Expectation PublicRead(string controller, string action, string message) =>
        new(controller, action, Public, [message], false, null, Target.None);

    private static readonly Expectation[] Matrix =
    [
        Write("RestrictionsController", "Create", "CreateRestrictionCommand", PermissionCodes.AdminManageCatalogs, Target.Global),
        Write("RestrictionsController", "Update", "UpdateRestrictionCommand", PermissionCodes.AdminManageCatalogs, Target.Global),
        Write("RestrictionsController", "UpdateStatus", "UpdateRestrictionStatusCommand", PermissionCodes.AdminManageCatalogs, Target.Global),
        PublicRead("RestrictionsController", "List", "ListRestrictionsQuery"),
        ContainedRead("RestrictionsController", "GetById", "GetRestrictionByIdQuery", true),

        Write("ServicesController", "Create", "CreateServiceCommand", PermissionCodes.AdminManageCatalogs, Target.Global),
        Write("ServicesController", "Update", "UpdateServiceCommand", PermissionCodes.AdminManageCatalogs, Target.Global),
        Write("ServicesController", "UpdateStatus", "UpdateServiceStatusCommand", PermissionCodes.AdminManageCatalogs, Target.Global),
        ContainedRead("ServicesController", "List", "ListServicesQuery", false),
        ContainedRead("ServicesController", "GetById", "GetServiceByIdQuery", true),

        Write("EstablishmentCategoriesController", "Create", "CreateEstablishmentCategoryCommand", PermissionCodes.AdminManageCatalogs, Target.Global),
        Write("EstablishmentCategoriesController", "Update", "UpdateEstablishmentCategoryCommand", PermissionCodes.AdminManageCatalogs, Target.Global),
        new("EstablishmentCategoriesController", "UpdateStatus", PermissionCodes.AdminManageCatalogs,
            ["ReactivateEstablishmentCategoryCommand", "DeactivateEstablishmentCategoryCommand"], true,
            PermissionCodes.AdminManageCatalogs, Target.Global),
        PublicRead("EstablishmentCategoriesController", "ListActive", "ListActiveEstablishmentCategoriesQuery"),
        PublicRead("EstablishmentCategoriesController", "GetById", "GetEstablishmentCategoryByIdQuery"),

        Write("EstablishmentsController", "Create", "CreateEstablishmentCommand", PermissionCodes.EstablishmentsCreate, Target.Global),
        Write("EstablishmentsController", "Update", "UpdateEstablishmentCommand", PermissionCodes.EstablishmentsUpdate, Target.Establishment),
        Write("EstablishmentsController", "UpdateStatus", "UpdateEstablishmentStatusCommand", PermissionCodes.EstablishmentsChangeStatus, Target.Global),
        GateOnlyBase("EstablishmentsController", "UploadLogo", "UploadEstablishmentLogoCommand"),
        ContainedRead("EstablishmentsController", "List", "ListEstablishmentsQuery", false),
        ContainedRead("EstablishmentsController", "GetById", "GetEstablishmentByIdQuery", true),

        Write("EstablishmentBranchesController", "Create", "CreateEstablishmentBranchCommand", PermissionCodes.BranchesCreate, Target.Establishment),
        Write("EstablishmentBranchesController", "Update", "UpdateEstablishmentBranchCommand", PermissionCodes.BranchesUpdate, Target.Branch),
        Write("EstablishmentBranchesController", "UpdateStatus", "UpdateEstablishmentBranchStatusCommand", PermissionCodes.BranchesChangeStatus, Target.Global),
        ContainedRead("EstablishmentBranchesController", "ListByEstablishment", "ListEstablishmentBranchesQuery", false),
        ContainedRead("EstablishmentBranchesController", "GetById", "GetEstablishmentBranchByIdQuery", true),

        Write("BranchImagesController", "GetByBranch", "GetBranchImagesQuery", PermissionCodes.BranchesManageImages, Target.Branch),
        GateOnlyBase("BranchImagesController", "Upload", "UploadBranchImageCommand"),
        Write("BranchImagesController", "Create", "CreateBranchImageCommand", PermissionCodes.BranchesManageImages, Target.Branch),
        Write("BranchImagesController", "UpdateMetadata", "UpdateBranchImageMetadataCommand", PermissionCodes.BranchesManageImages, Target.Branch),
        Write("BranchImagesController", "SetPrimary", "SetBranchImagePrimaryCommand", PermissionCodes.BranchesManageImages, Target.Branch),
        Write("BranchImagesController", "UpdateStatus", "UpdateBranchImageStatusCommand", PermissionCodes.BranchesManageImages, Target.Branch),
        Write("BranchImagesController", "Reorder", "ReorderBranchImagesCommand", PermissionCodes.BranchesManageImages, Target.Branch),

        Write("BranchRestrictionsController", "Assign", "AssignRestrictionToBranchCommand", PermissionCodes.BranchesManageDietary, Target.Branch),
        ContainedRead("BranchRestrictionsController", "List", "ListBranchRestrictionsQuery", false),
        ContainedRead("BranchRestrictionsController", "GetByIds", "GetBranchRestrictionByIdsQuery", true),
        Write("BranchRestrictionsController", "Update", "UpdateBranchRestrictionCommand", PermissionCodes.BranchesManageDietary, Target.Branch),
        Write("BranchRestrictionsController", "UpdateStatus", "UpdateBranchRestrictionStatusCommand", PermissionCodes.BranchesManageDietary, Target.Branch),

        ContainedRead("BranchSchedulesController", "GetWeekly", "GetBranchWeeklyScheduleQuery", true),
        ContainedRead("BranchSchedulesController", "GetToday", "GetBranchTodayScheduleQuery", true),
        Write("BranchSchedulesController", "Replace", "ReplaceBranchSchedulesCommand", PermissionCodes.BranchesManageHours, Target.Branch),

        Write("BranchServicesController", "Assign", "AssignServiceToBranchCommand", PermissionCodes.BranchesManageServices, Target.Branch),
        ContainedRead("BranchServicesController", "List", "ListBranchServicesQuery", false),
        ContainedRead("BranchServicesController", "GetByIds", "GetBranchServiceByIdsQuery", true),
        Write("BranchServicesController", "Update", "UpdateBranchServiceCommand", PermissionCodes.BranchesManageServices, Target.Branch),
        Write("BranchServicesController", "UpdateStatus", "UpdateBranchServiceStatusCommand", PermissionCodes.BranchesManageServices, Target.Branch),

        ContainedRead("BranchSpecialSchedulesController", "GetByRange", "GetBranchSpecialSchedulesQuery", true),
        Write("BranchSpecialSchedulesController", "Replace", "ReplaceBranchSpecialSchedulesCommand", PermissionCodes.BranchesManageHours, Target.Branch),
        Write("BranchSpecialSchedulesController", "UpdateTimeZone", "UpdateBranchTimeZoneCommand", PermissionCodes.BranchesUpdate, Target.Branch)
    ];

    private static readonly Assembly ApiAssembly = typeof(Api.Program).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(PermissionEvaluator).Assembly;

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

    private static MethodInfo Action(string controller, string action) =>
        Assert.Single(
            Assert.Single(ApiAssembly.GetTypes(), t => t.Name == controller)
                .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
            m => m.Name == action);

    private static Type Message(string name) =>
        Assert.Single(ApplicationAssembly.GetTypes(), t => t.Name == name && !t.IsAbstract);

    private static string[] Policies(MethodInfo action) =>
    [
        .. action.GetCustomAttributes<AuthorizeAttribute>(inherit: true)
            .Concat(action.DeclaringType!.GetCustomAttributes<AuthorizeAttribute>(inherit: true))
            .Select(a => a.Policy ?? "[Authorize]")
            .Distinct()
    ];

    private static object Instantiate(Type type, Guid id)
    {
        ConstructorInfo constructor = type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First();

        object?[] arguments = [.. constructor.GetParameters().Select(p =>
        {
            Type t = Nullable.GetUnderlyingType(p.ParameterType) ?? p.ParameterType;

            return t == typeof(Guid) ? id : t == typeof(string) ? "valor" : p.HasDefaultValue ? p.DefaultValue : null;
        })];

        return constructor.Invoke(arguments);
    }

    // --- Cobertura ---

    [Fact]
    public void TheMatrix_CoversExactlyTheFortyNineEndpointsOfTheTenControllers()
    {
        string[] controllers = [.. Matrix.Select(e => e.Controller).Distinct()];

        int endpoints = controllers.Sum(name => Assert.Single(ApiAssembly.GetTypes(), t => t.Name == name)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Count(m => m.GetCustomAttributes<HttpMethodAttribute>().Any()));

        Assert.Equal(10, controllers.Length);
        Assert.Equal(49, endpoints);
        Assert.Equal(49, Matrix.Length);
    }

    // --- Políticas por endpoint ---

    [Theory]
    [MemberData(nameof(Endpoints))]
    public void EveryEndpoint_DeclaresTheExpectedPolicy(string controller, string action)
    {
        Expectation e = Find(controller, action);
        string[] policies = Policies(Action(controller, action));

        if (e.Policy == Public)
        {
            Assert.Empty(policies);
        }
        else
        {
            Assert.Equal([e.Policy], policies);
        }
    }

    [Fact]
    public void ThePublicEndpoints_AreExactlyTheDocumentedOnes()
    {
        Assert.Equal(
            [
                "EstablishmentCategoriesController.GetById", "EstablishmentCategoriesController.ListActive",
                "RestrictionsController.List"
            ],
            Matrix.Where(e => e.Policy == Public)
                .Select(e => $"{e.Controller}.{e.Action}")
                .Order(StringComparer.Ordinal));
    }

    // --- Correspondencia política ↔ mensaje ↔ recurso ---

    [Theory]
    [MemberData(nameof(Endpoints))]
    public void TheMessage_RequiresTheSamePermissionAsThePolicy_OnTheResourceOfTheRoute(string controller, string action)
    {
        Expectation e = Find(controller, action);
        var routeId = Guid.NewGuid();

        foreach (string name in e.Messages)
        {
            Type message = Message(name);

            if (e.Code is null)
            {
                // Lectura contenida o pública: sin permiso exigido. Si el mensaje puede denegarse (devuelve
                // Result) y está contenida, no declara ningún requisito; si es pública, no se protege.
                if (e.Policy == Contained && e.ReturnsResult)
                {
                    var contained = (IAuthorizedRequest)Instantiate(message, routeId);

                    Assert.Empty(contained.AccessRequirements);
                }
                else
                {
                    Assert.False(typeof(IAuthorizedRequest).IsAssignableFrom(message));
                }

                continue;
            }

            Assert.True(typeof(IAuthorizedRequest).IsAssignableFrom(message), $"{name} no declara su autorización.");

            var request = (IAuthorizedRequest)Instantiate(message, routeId);
            AccessRequirement requirement = Assert.Single(request.AccessRequirements);

            // Política del controlador y requisito del mensaje: el mismo permiso.
            Assert.Equal(e.Policy, requirement.PermissionCode);
            Assert.Equal(e.Code, requirement.PermissionCode);

            switch (e.Target)
            {
                case Target.Global:
                    Assert.Equal(AuthorizationTargetKind.Global, requirement.Target.Kind);
                    break;

                case Target.Establishment:
                    Assert.Equal(AuthorizationTargetKind.Establishment, requirement.Target.Kind);
                    Assert.Equal(routeId, requirement.Target.EstablishmentId!.Value.Value);
                    break;

                case Target.Branch:
                    Assert.Equal(AuthorizationTargetKind.Branch, requirement.Target.Kind);
                    Assert.Equal(routeId, requirement.Target.BranchId!.Value.Value);
                    break;

                default:
                    Assert.Fail("Destino inesperado.");
                    break;
            }
        }
    }

    [Fact]
    public void ThePermissionsOfTheScopedEndpoints_AdmitTheScopesThatTheMatrixPromises()
    {
        // Crear sedes y modificar establecimientos no admiten Branch: una asignación a una sede no los autoriza.
        Assert.DoesNotContain(
            Domain.Users.UserRoles.ScopeType.Branch,
            PermissionCatalog.Find(PermissionCodes.BranchesCreate)!.AllowedScopes);
        Assert.DoesNotContain(
            Domain.Users.UserRoles.ScopeType.Branch,
            PermissionCatalog.Find(PermissionCodes.EstablishmentsUpdate)!.AllowedScopes);

        // Un gestor de sede sí puede modificar su sede.
        Assert.Contains(
            Domain.Users.UserRoles.ScopeType.Branch,
            PermissionCatalog.Find(PermissionCodes.BranchesUpdate)!.AllowedScopes);

        // Estados, catálogos y creación de establecimientos: solo Global.
        foreach (string code in new[]
                 {
                     PermissionCodes.AdminManageCatalogs, PermissionCodes.EstablishmentsCreate,
                     PermissionCodes.EstablishmentsChangeStatus, PermissionCodes.BranchesChangeStatus
                 })
        {
            Assert.Equal(PermissionKind.GlobalOnly, PermissionCatalog.Find(code)!.Kind);
        }
    }

    [Fact]
    public void OnlyTheBaseUploadPermissionWasAddedToTheCatalog_AndNoReadPermissionExistsYet()
    {
        // 17 permisos anteriores + media:upload-images, que es un permiso BASE: no se almacena en la base de datos,
        // no se asigna a ningún rol ni exige una migración, y solo pide identidad válida y cuenta activa.
        Assert.Equal(18, PermissionCatalog.All.Count);
        Assert.Equal(14, PermissionCatalog.Stored.Count);

        PermissionDefinition upload = Assert.IsType<PermissionDefinition>(PermissionCatalog.Find(PermissionCodes.MediaUploadImages));
        Assert.Equal(PermissionKind.Base, upload.Kind);
        Assert.False(upload.IsPrivileged);
        Assert.False(upload.IsStored);
        Assert.Empty(upload.AllowedScopes);

        Assert.DoesNotContain(PermissionCatalog.All, d => d.Code is "establishments:read" or "branches:read");
    }

    // --- Lo que no debe pasar ---

    [Fact]
    public void NoWriteEndpoint_IsPublic_AndNoPublicOneWrites()
    {
        foreach (Expectation e in Matrix)
        {
            MethodInfo action = Action(e.Controller, e.Action);
            bool writes = action.GetCustomAttributes<HttpMethodAttribute>().Any(a => a.HttpMethods.Any(m => m != "GET"));

            // Única lectura protegida por un permiso de gestión: la galería administrativa de una sede, que exige
            // branches:manage-images con cobertura de la sede. No existe un permiso de lectura (otra guarda lo
            // verifica) y las imágenes inactivas solo las ve quien las administra.
            bool documentedPermissionedRead =
                e.Controller == "BranchImagesController" && e.Action == "GetByBranch";

            // Las dos cargas de imagen son escrituras abiertas a cualquier cuenta activa: su política es el permiso
            // base y no declaran un permiso privilegiado.
            bool openUpload = e.Policy == PermissionCodes.MediaUploadImages;

            Assert.Equal(e.Code is not null || openUpload, writes || documentedPermissionedRead);

            if (writes)
            {
                Assert.NotEmpty(Policies(action));
            }
        }
    }

    [Fact]
    public void ThePublicAuthenticationAndRegistrationEndpoints_ConserveTheirAnonymousAccess()
    {
        foreach (string name in new[]
                 {
                     "PublicEstablishmentsController", "PublicBranchesController", "PublicFiltersController",
                     "MobileRegistrationsController", "AuthenticationController", "EmailVerificationController",
                     "HealthController"
                 })
        {
            Type? controller = ApiAssembly.GetTypes().FirstOrDefault(t => t.Name == name);

            if (controller is null)
            {
                continue;
            }

            Assert.Empty(controller.GetCustomAttributes<AuthorizeAttribute>(inherit: true));
            Assert.All(
                controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
                method => Assert.Empty(method.GetCustomAttributes<AuthorizeAttribute>(inherit: true)));
        }
    }

    [Fact]
    public void TheRestrictionsList_IsPublic_ButItsHandlerLimitsThePublicView()
    {
        Type handler = Message("ListRestrictionsQueryHandler");
        Type[] dependencies = [.. Assert.Single(handler.GetConstructors()).GetParameters().Select(p => p.ParameterType)];

        Assert.Contains(typeof(IPermissionEvaluator), dependencies);
        Assert.Contains(typeof(IRestrictionReadService), dependencies);
    }
}
