using System.Reflection;
using System.Text.RegularExpressions;
using Lyria.Api.Controllers.V1;
using Lyria.Api.Extensions;
using Lyria.Application.Abstractions.Services;
using Lyria.Application.Abstractions.Storage;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Permissions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace Lyria.ArchitectureTests;

/// <summary>
/// Protege las decisiones de seguridad de la carga de imágenes: el contenido se analiza sin bibliotecas de
/// imagen, el almacenamiento físico vive detrás de un puerto, solo se publican archivos de imagen y los
/// endpoints de carga son multipart, con permiso y con límite de cuerpo.
/// </summary>
public class ImageUploadArchitectureTests
{
    private static readonly Assembly ApiAssembly = typeof(Api.Program).Assembly;
    private static readonly Assembly ApplicationAssembly = typeof(IImageStorage).Assembly;
    private static readonly Assembly InfrastructureAssembly = typeof(Infrastructure.DependencyInjection).Assembly;

    private static string Root => FindRoot();

    private static string Source(params string[] parts) => File.ReadAllText(Path.Combine([Root, .. parts]));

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

    // ------------------------------------------------------------ capas

    [Fact]
    public void ThePorts_LiveInApplication_AndTheirImplementationsInInfrastructure()
    {
        Assert.True(typeof(IImageStorage).IsInterface);
        Assert.True(typeof(IImageInspector).IsInterface);
        Assert.True(typeof(IImageUploadPolicy).IsInterface);

        Type storage = Assert.Single(InfrastructureAssembly.GetTypes(), t => t.Name == "LocalImageStorage");
        Assert.True(typeof(IImageStorage).IsAssignableFrom(storage));
        Assert.Equal("Lyria.Infrastructure.Storage", storage.Namespace);

        Type inspector = Assert.Single(InfrastructureAssembly.GetTypes(), t => t.Name == "ImageInspector");
        Assert.True(typeof(IImageInspector).IsAssignableFrom(inspector));
        Assert.Equal("Lyria.Infrastructure.Storage", inspector.Namespace);
    }

    [Fact]
    public void TheApplicationUploadCode_NeverTouchesThePhysicalDisk()
    {
        string[] files =
        [
            Path.Combine("Features", "BranchImages", "Upload", "UploadBranchImageCommandHandler.cs"),
            Path.Combine("Features", "BranchImages", "BranchImageRegistration.cs"),
            Path.Combine("Features", "Establishments", "UploadLogo", "UploadEstablishmentLogoCommandHandler.cs"),
            Path.Combine("Features", "Media", "ImageUploadValidator.cs")
        ];

        foreach (string file in files)
        {
            string source = Source("src", "Lyria.Application", file);

            foreach (string forbidden in new[] { "File.", "Directory.", "FileStream", "StreamWriter", "WebRootPath", "ContentRootPath" })
            {
                Assert.False(
                    source.Contains(forbidden, StringComparison.Ordinal),
                    $"{file} usa '{forbidden}': el disco solo se toca a través de IImageStorage.");
            }
        }
    }

    [Fact]
    public void TheControllers_NeverWriteFilesThemselves()
    {
        string[] controllers = [.. Directory.EnumerateFiles(
            Path.Combine(Root, "src", "Lyria.Api", "Controllers"), "*.cs", SearchOption.AllDirectories)];

        foreach (string file in controllers)
        {
            string source = File.ReadAllText(file);

            foreach (string forbidden in new[] { ".SaveAs(", ".CopyTo(", "FileStream", "System.IO.File", "File.Write", "IWebHostEnvironment" })
            {
                Assert.False(
                    source.Contains(forbidden, StringComparison.Ordinal),
                    $"{Path.GetFileName(file)} usa '{forbidden}'.");
            }
        }
    }

    // ------------------------------------------------------ dependencias

    [Fact]
    public void NoImageProcessingLibrary_IsReferenced_AnywhereInTheSolution()
    {
        string[] forbidden =
        [
            "ImageSharp", "SkiaSharp", "Magick", "System.Drawing", "ImageProcessor", "Pillow", "FreeImage", "Emgu"
        ];

        string[] projectFiles = [.. Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories)];
        string packages = Source("Directory.Packages.props");

        foreach (string name in forbidden)
        {
            Assert.DoesNotContain(name, packages, StringComparison.OrdinalIgnoreCase);

            foreach (string project in projectFiles)
            {
                Assert.DoesNotContain(name, File.ReadAllText(project), StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    // ------------------------------------------------------------ datos

    [Fact]
    public void NoBinaryContent_IsStoredInTheRelationalModel()
    {
        foreach (Type entity in new[] { typeof(BranchImage), typeof(Establishment) })
        {
            Assert.DoesNotContain(
                entity.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance),
                p => p.PropertyType == typeof(byte[]) || p.PropertyType == typeof(Stream));
        }
    }

    // ----------------------------------------------- publicación de archivos

    [Fact]
    public void StaticFiles_AreConfiguredOnlyInTheImageStorageExtension_AndOnlyServeImages()
    {
        string[] users = [.. Directory.EnumerateFiles(Path.Combine(Root, "src", "Lyria.Api"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"\bUse(StaticFiles|FileServer|DefaultFiles|DirectoryBrowser)\s*\("))
            .Select(Path.GetFileName)!];

        Assert.Equal(["ImageStorageExtensions.cs"], users);

        string source = Source("src", "Lyria.Api", "Extensions", "ImageStorageExtensions.cs");

        Assert.Contains("ServeUnknownFileTypes = false", source, StringComparison.Ordinal);
        Assert.Contains("contentTypes.Mappings.Clear()", source, StringComparison.Ordinal);
        Assert.Contains("\"X-Content-Type-Options\"] = \"nosniff\"", source, StringComparison.Ordinal);
        Assert.Contains("Content-Security-Policy", source, StringComparison.Ordinal);
        Assert.Contains("settings.PublicDirectory", source, StringComparison.Ordinal);
        Assert.DoesNotContain("TemporaryDirectory)", source.Replace("Directory.CreateDirectory(settings.TemporaryDirectory)", string.Empty), StringComparison.Ordinal);
        Assert.DoesNotContain("UseDirectoryBrowser", source, StringComparison.Ordinal);
        Assert.DoesNotContain("EnableDirectoryBrowsing", source, StringComparison.Ordinal);

        // Solo tres extensiones de imagen.
        Assert.Equal(3, Regex.Count(source, @"contentTypes\.Mappings\["));
    }

    [Fact]
    public void TheImageStorage_IsPublishedBeforeRouting_SoItNeverGoesThroughAuthorization()
    {
        string pipeline = Source("src", "Lyria.Api", "Extensions", "WebApplicationExtensions.cs");

        int storage = pipeline.IndexOf("app.UseLyriaImageStorage()", StringComparison.Ordinal);
        int routing = pipeline.IndexOf("app.UseRouting()", StringComparison.Ordinal);
        int authorization = pipeline.IndexOf("app.UseAuthorization()", StringComparison.Ordinal);

        Assert.True(storage > 0 && storage < routing && routing < authorization);
    }

    [Fact]
    public void TheTemporaryFolder_IsNeverUnderThePublishedOne()
    {
        string source = Source("src", "Lyria.Application", "Features", "Media", "ImageStorageSettings.cs");

        Assert.Contains("Path.Combine(root, PublicFolderName)", source, StringComparison.Ordinal);
        Assert.Contains("Path.Combine(root, TemporaryFolderName)", source, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------- endpoints

    private static MethodInfo Action(Type controller, string name) =>
        Assert.Single(
            controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
            m => m.Name == name);

    [Theory]
    [InlineData(typeof(BranchImagesController), "Upload")]
    [InlineData(typeof(EstablishmentsController), "UploadLogo")]
    public void TheUploadEndpoints_AreMultipart_OpenToActiveUsers_RateLimitedPerPerson_AndBodyLimited(Type controller, string name)
    {
        MethodInfo action = Action(controller, name);

        ConsumesAttribute consumes = Assert.Single(action.GetCustomAttributes<ConsumesAttribute>());
        Assert.Equal(["multipart/form-data"], consumes.ContentTypes);

        // Cualquier cuenta activa: el permiso base de carga, no uno administrativo.
        AuthorizeAttribute authorize = Assert.Single(action.GetCustomAttributes<AuthorizeAttribute>());
        Assert.Equal(PermissionCodes.MediaUploadImages, authorize.Policy);

        Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute limit =
            Assert.Single(action.GetCustomAttributes<Microsoft.AspNetCore.RateLimiting.EnableRateLimitingAttribute>());
        Assert.Equal("LyriaImageUploadRateLimit", limit.PolicyName);

        Assert.Single(action.GetCustomAttributes<ImageUploadRequestLimitAttribute>());

        ParameterInfo form = Assert.Single(action.GetParameters(), p => p.GetCustomAttribute<FromFormAttribute>() is not null);
        Assert.Equal(typeof(IFormFile), form.ParameterType.GetProperty("File")!.PropertyType);
    }

    [Fact]
    public void TheExistingJsonEndpoints_KeepTheirContract()
    {
        foreach (string name in new[] { "Create", "UpdateMetadata", "UpdateStatus", "Reorder" })
        {
            ConsumesAttribute consumes = Assert.Single(Action(typeof(BranchImagesController), name).GetCustomAttributes<ConsumesAttribute>());
            Assert.Equal(["application/json"], consumes.ContentTypes);
        }

        ConsumesAttribute update = Assert.Single(Action(typeof(EstablishmentsController), "Update").GetCustomAttributes<ConsumesAttribute>());
        Assert.Equal(["application/json"], update.ContentTypes);

        // El registro por URL sigue sin límite de galería ni de almacenamiento.
        Assert.Equal(
            ["Url", "FileName", "AlternativeText", "IsPrimary", "SortOrder"],
            typeof(CreateBranchImageRequest).GetConstructors().Single().GetParameters().Select(p => p.Name));
    }

    [Fact]
    public void TheClientFileName_NeverReachesTheStorage()
    {
        string branch = Source("src", "Lyria.Application", "Features", "BranchImages", "Upload", "UploadBranchImageCommandHandler.cs");
        string logo = Source("src", "Lyria.Application", "Features", "Establishments", "UploadLogo", "UploadEstablishmentLogoCommandHandler.cs");

        // El nombre original solo se entrega al validador; el almacenamiento recibe carpeta, id y extensión.
        Assert.Single(Regex.Matches(branch, "OriginalFileName"));
        Assert.Single(Regex.Matches(logo, "OriginalFileName"));
        Assert.DoesNotContain("storage.SaveAsync(command", branch, StringComparison.Ordinal);
        Assert.DoesNotContain("FileName,", logo[logo.IndexOf("storage.SaveAsync", StringComparison.Ordinal)..logo.IndexOf("catch (ImageStorageException", StringComparison.Ordinal)], StringComparison.Ordinal);
    }

    // ----------------------------------- carga abierta, gestión administrativa

    [Fact]
    public void TheOpenUploadPermission_IsUsedByExactlyTheTwoUploadEndpoints_AndByNothingElse()
    {
        string[] users = [.. ApiAssembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttributes<AuthorizeAttribute>().Any(a => a.Policy == PermissionCodes.MediaUploadImages))
                .Select(m => $"{t.Name}.{m.Name}"))
            .Order(StringComparer.Ordinal)];

        Assert.Equal(["BranchImagesController.Upload", "EstablishmentsController.UploadLogo"], users);
    }

    [Fact]
    public void EveryOtherEndpointOfTheGalleryAndTheEstablishment_KeepsItsAdministrativeProtection()
    {
        (string Controller, string Action, string Policy)[] expected =
        [
            ("BranchImagesController", "GetByBranch", PermissionCodes.BranchesManageImages),
            ("BranchImagesController", "Create", PermissionCodes.BranchesManageImages),
            ("BranchImagesController", "UpdateMetadata", PermissionCodes.BranchesManageImages),
            ("BranchImagesController", "SetPrimary", PermissionCodes.BranchesManageImages),
            ("BranchImagesController", "UpdateStatus", PermissionCodes.BranchesManageImages),
            ("BranchImagesController", "Reorder", PermissionCodes.BranchesManageImages),
            ("EstablishmentsController", "Create", PermissionCodes.EstablishmentsCreate),
            ("EstablishmentsController", "Update", PermissionCodes.EstablishmentsUpdate),
            ("EstablishmentsController", "UpdateStatus", PermissionCodes.EstablishmentsChangeStatus)
        ];

        foreach ((string controller, string name, string policy) in expected)
        {
            Type type = Assert.Single(ApiAssembly.GetTypes(), t => t.Name == controller);
            AuthorizeAttribute authorize = Assert.Single(Action(type, name).GetCustomAttributes<AuthorizeAttribute>());

            Assert.Equal(policy, authorize.Policy);
        }

        // Y el controlador de imágenes no ofrece eliminar: ningún DELETE.
        Type images = typeof(BranchImagesController);
        Assert.DoesNotContain(
            images.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
            m => m.GetCustomAttributes<HttpDeleteAttribute>().Any());
    }

    [Fact]
    public void TheUploadMessages_DeclareNoAccessRequirements_BecauseTheGateDecides_AndTheHandlersRecheckTheBasePermission()
    {
        Assert.False(typeof(Application.Abstractions.Security.IAuthorizedRequest)
            .IsAssignableFrom(typeof(Application.Features.BranchImages.Upload.UploadBranchImageCommand)));
        Assert.False(typeof(Application.Abstractions.Security.IAuthorizedRequest)
            .IsAssignableFrom(typeof(Application.Features.Establishments.UploadLogo.UploadEstablishmentLogoCommand)));

        // Los dos manejadores no confían solo en el Gate: comprueban ellos mismos el permiso base y fallan cerrados.
        foreach (string handler in new[]
                 {
                     Source("src", "Lyria.Application", "Features", "BranchImages", "Upload", "UploadBranchImageCommandHandler.cs"),
                     Source("src", "Lyria.Application", "Features", "Establishments", "UploadLogo", "UploadEstablishmentLogoCommandHandler.cs")
                 })
        {
            Assert.Contains("EvaluateAccessAsync(", handler, StringComparison.Ordinal);
            Assert.Contains("PermissionCodes.MediaUploadImages", handler, StringComparison.Ordinal);
            Assert.Contains("access != AuthorizationOutcome.Allowed", handler, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void OnlyTheGalleryManagersChoosePrimaryAndOrder_AndTheCheckIsPerBranchWithItsOwnScope()
    {
        string handler = Source("src", "Lyria.Application", "Features", "BranchImages", "Upload", "UploadBranchImageCommandHandler.cs");

        Assert.Contains("PermissionCodes.BranchesManageImages", handler, StringComparison.Ordinal);
        Assert.Contains("AuthorizationTarget.ForBranch(branchId)", handler, StringComparison.Ordinal);
        Assert.Contains("isPrimary: canManage && command.IsPrimary", handler, StringComparison.Ordinal);
        Assert.Contains("sortOrder: canManage ? command.SortOrder : null", handler, StringComparison.Ordinal);
        Assert.Contains("promoteWhenNoPrimary: canManage", handler, StringComparison.Ordinal);
    }

    // ------------------------------------------------ auditoría de las cargas

    [Fact]
    public void EveryUpload_IsAuditedWithTheActingUser_InTheSameTransactionAsTheChange_WithoutAMigration()
    {
        string image = Source("src", "Lyria.Application", "Features", "BranchImages", "Upload", "UploadBranchImageCommandHandler.cs");
        string logo = Source("src", "Lyria.Application", "Features", "Establishments", "UploadLogo", "UploadEstablishmentLogoCommandHandler.cs");

        Assert.Contains("SecurityEventTypes.ImageUploaded", image, StringComparison.Ordinal);
        Assert.Contains("SecurityEventTypes.LogoUploaded", logo, StringComparison.Ordinal);

        foreach (string handler in new[] { image, logo })
        {
            Assert.Contains("events.Stage(", handler, StringComparison.Ordinal);
            Assert.Contains("actor,", handler, StringComparison.Ordinal);
            Assert.DoesNotContain("ISecurityEventRecorder", handler, StringComparison.Ordinal);
        }

        // El evento se agrega al MISMO DbContext del caso de uso: se guarda o se revierte con él. No abre una
        // conexión propia ni escribe por sí mismo.
        string stager = Source("src", "Lyria.Infrastructure", "Persistence", "Administration", "SecurityEventStager.cs");

        Assert.Contains("LyriaDbContext dbContext", stager, StringComparison.Ordinal);
        Assert.Contains("dbContext.Set<SecurityEvent>().Add(", stager, StringComparison.Ordinal);
        Assert.DoesNotContain("new LyriaDbContext", stager, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveChanges(", stager, StringComparison.Ordinal);
        Assert.DoesNotContain("SaveChangesAsync(", stager, StringComparison.Ordinal);

        // El tipo de evento es texto en la tabla existente: ninguna migración nueva.
        Assert.Contains(Domain.SecurityEvents.SecurityEventTypes.ImageUploaded, Domain.SecurityEvents.SecurityEventTypes.All);
        Assert.Contains(Domain.SecurityEvents.SecurityEventTypes.LogoUploaded, Domain.SecurityEvents.SecurityEventTypes.All);
    }

    [Fact]
    public void TheAuditRecord_NeverCarriesTheFileNameTheContentOrAPath()
    {
        foreach (string handler in new[]
                 {
                     Source("src", "Lyria.Application", "Features", "BranchImages", "Upload", "UploadBranchImageCommandHandler.cs"),
                     Source("src", "Lyria.Application", "Features", "Establishments", "UploadLogo", "UploadEstablishmentLogoCommandHandler.cs")
                 })
        {
            // Desde el inicio del borrador hasta el final de su detalle (el último dato que se incluye).
            int start = handler.IndexOf("SecurityEventDraft.Create(", StringComparison.Ordinal);
            int end = handler.IndexOf("bytes={image.Content.Length}", start, StringComparison.Ordinal);
            string draft = handler[start..end];

            Assert.Contains("detail:", draft, StringComparison.Ordinal);

            Assert.DoesNotContain("OriginalFileName", draft, StringComparison.Ordinal);
            Assert.DoesNotContain("FileName", draft, StringComparison.Ordinal);
            Assert.DoesNotContain("StorageKey", draft, StringComparison.Ordinal);
            Assert.DoesNotContain("PublicUrl", draft, StringComparison.Ordinal);
            Assert.DoesNotContain("Content,", draft, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ThePrimaryImageRule_ExistsOnce_AndBothCreationPathsUseIt()
    {
        string registration = Source("src", "Lyria.Application", "Features", "BranchImages", "BranchImageRegistration.cs");
        string create = Source("src", "Lyria.Application", "Features", "BranchImages", "Create", "CreateBranchImageCommandHandler.cs");
        string upload = Source("src", "Lyria.Application", "Features", "BranchImages", "Upload", "UploadBranchImageCommandHandler.cs");

        Assert.Contains("UnsetPrimary()", registration, StringComparison.Ordinal);
        Assert.DoesNotContain("UnsetPrimary", create, StringComparison.Ordinal);
        Assert.DoesNotContain("UnsetPrimary", upload, StringComparison.Ordinal);
        Assert.Contains("BranchImageRegistration.RegisterAsync", create, StringComparison.Ordinal);
        Assert.Contains("BranchImageRegistration.RegisterAsync", upload, StringComparison.Ordinal);
    }
}
