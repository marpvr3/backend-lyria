using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Lyria.Api.Extensions;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Application.Features.BranchImages;
using Lyria.Application.Features.Media;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Establishments.Categories;
using Lyria.Domain.Permissions;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRoles;
using Lyria.Infrastructure.IntegrationTests.Storage;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// Recorrido completo de la carga de imágenes: el analizador y el almacenamiento locales son los
/// reales (sobre un directorio temporal); solo la persistencia está en memoria.
/// </summary>
[Collection(LyriaApiTestGroup.Name)]
public sealed class ImageUploadEndpointsTests(WebApplicationFactory<Program> factory)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ----------------------------------------------------------- carga válida

    [Fact]
    public async Task Upload_ValidPng_Returns201_WithAPublicUrl_AndTheFileIsStoredAndServed()
    {
        using Harness h = Harness.Create(factory);
        byte[] png = TestImages.Png(6, 4);

        HttpResponseMessage response = await h.UploadImageAsync(png, "fachada.png", "image/png");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);

        JsonElement body = await ReadJsonAsync(response);
        string url = body.GetProperty("url").GetString()!;

        Assert.Equal(h.BranchId.Value.ToString(), ExtractSegment(url, "branches"));
        Assert.StartsWith($"http://localhost/media/branches/{h.BranchId.Value:D}/", url, StringComparison.Ordinal);
        Assert.EndsWith(".png", url, StringComparison.Ordinal);
        Assert.Equal("fachada.png", body.GetProperty("fileName").GetString());
        Assert.True(body.GetProperty("isPrimary").GetBoolean());
        Assert.True(body.GetProperty("isActive").GetBoolean());

        // El archivo está en el disco, dentro de la carpeta publicada, y la URL no revela rutas físicas.
        string stored = h.PublicPath(new Uri(url).AbsolutePath["/media/".Length..]);
        Assert.Equal(png, await File.ReadAllBytesAsync(stored, Token));
        Assert.DoesNotContain(h.Root, url, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(Directory.GetFiles(Path.Combine(h.Root, "tmp")));

        // Se sirve de forma anónima, con tipo de imagen y sin permitir que se interprete como otra cosa.
        HttpResponseMessage served = await h.Anonymous.GetAsync(new Uri(url).AbsolutePath, Token);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal("image/png", served.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", served.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("default-src 'none'", served.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal(png, await served.Content.ReadAsByteArrayAsync(Token));
    }

    [Theory]
    [MemberData(nameof(AllowedImages))]
    public async Task Upload_EachAllowedFormat_Returns201_AndKeepsTheCanonicalExtension(
        byte[] content, string clientName, string extension, string mime)
    {
        using Harness h = Harness.Create(factory);

        HttpResponseMessage response = await h.UploadImageAsync(content, clientName, mime);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        string url = (await ReadJsonAsync(response)).GetProperty("url").GetString()!;
        Assert.EndsWith(extension, url, StringComparison.Ordinal);
        Assert.Equal(mime, (await h.Anonymous.GetAsync(new Uri(url).AbsolutePath, Token)).Content.Headers.ContentType!.MediaType);
    }

    public static TheoryData<byte[], string, string, string> AllowedImages() => new()
    {
        { TestImages.Jpeg(), "plato.jpg", ".jpg", "image/jpeg" },
        { TestImages.Jpeg(), "plato.JPEG", ".jpg", "image/jpeg" },
        { TestImages.Png(), "plato.PNG", ".png", "image/png" },
        { TestImages.WebPLossless(), "plato.webp", ".webp", "image/webp" },
        { TestImages.WebPLossy(), "plato.webp", ".webp", "image/webp" }
    };

    [Fact]
    public async Task Upload_StoresTheMetadata_ThatTheAdminListReturns()
    {
        using Harness h = Harness.Create(factory);

        await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png", ("alternativeText", "Salón principal"), ("sortOrder", "4"));

        JsonElement list = await ReadJsonAsync(await h.Client.GetAsync($"/api/v1/branches/{h.BranchId.Value}/images", Token));
        JsonElement image = list.GetProperty("images")[0];

        Assert.Equal("Salón principal", image.GetProperty("alternativeText").GetString());
        Assert.Equal(4, image.GetProperty("sortOrder").GetInt32());
        BranchImage stored = Assert.Single(h.Images.All);
        Assert.Equal("image/png", stored.MimeType);
        Assert.StartsWith("branches/", stored.StorageKey, StringComparison.Ordinal);
    }

    // -------------------------------------------------- formatos no permitidos

    [Theory]
    [MemberData(nameof(RejectedFiles))]
    public async Task Upload_NotAllowedContent_Returns415_AndStoresNothing(
        byte[] content, string clientName, string clientContentType, string expectedCode)
    {
        using Harness h = Harness.Create(factory);

        HttpResponseMessage response = await h.UploadImageAsync(content, clientName, clientContentType);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal(expectedCode, (await ReadJsonAsync(response)).GetProperty("code").GetString());
        Assert.Empty(h.Images.All);
        Assert.Empty(h.StoredFiles());
    }

    public static TheoryData<byte[], string, string, string> RejectedFiles() => new()
    {
        { "GIF89a\u0001\u0000\u0001\u0000"u8.ToArray(), "animacion.gif", "image/gif", "Image.UnsupportedFormat" },
        { "<?php system($_GET['c']); ?>"u8.ToArray(), "shell.php", "image/png", "Image.UnsupportedFormat" },
        { "<?php system($_GET['c']); ?>"u8.ToArray(), "shell.png", "image/png", "Image.UnsupportedFormat" },
        { "MZ\u0090\u0000\u0003\u0000"u8.ToArray(), "programa.exe", "application/octet-stream", "Image.UnsupportedFormat" },
        { "<svg xmlns='http://www.w3.org/2000/svg' onload='alert(1)'/>"u8.ToArray(), "dibujo.svg", "image/svg+xml", "Image.UnsupportedFormat" },
        { "<html><script>alert(1)</script></html>"u8.ToArray(), "pagina.html", "text/html", "Image.UnsupportedFormat" },
        { "<html><script>alert(1)</script></html>"u8.ToArray(), "pagina.png", "image/png", "Image.UnsupportedFormat" },
        { TestImages.Png(), "es-png.jpg", "image/jpeg", "Image.ExtensionMismatch" },
        { TestImages.Jpeg(), "es-jpeg.webp", "image/webp", "Image.ExtensionMismatch" },
        { TestImages.Png(), "sin-extension", "image/png", "Image.UnsupportedFormat" },
        { TestImages.Png(), "doble.png.php", "image/png", "Image.UnsupportedFormat" },
        { TestImages.WebPExtended(animated: true), "animada.webp", "image/webp", "Image.UnsupportedFormat" }
    };

    [Fact]
    public async Task Upload_ADeclaredContentTypeNeverMakesAnInvalidFileValid()
    {
        using Harness h = Harness.Create(factory);

        HttpResponseMessage response = await h.UploadImageAsync(
            "no soy una imagen"u8.ToArray(), "foto.jpg", "image/jpeg");

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task Upload_ADeclaredContentTypeNeverMakesAValidFileInvalid()
    {
        using Harness h = Harness.Create(factory);

        HttpResponseMessage response = await h.UploadImageAsync(
            TestImages.Png(), "foto.png", "application/octet-stream");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    // ------------------------------------------------------------- corruptos

    [Theory]
    [MemberData(nameof(CorruptFiles))]
    public async Task Upload_ACorruptFile_Returns400_AndStoresNothing(byte[] content, string name, string mime)
    {
        using Harness h = Harness.Create(factory);

        HttpResponseMessage response = await h.UploadImageAsync(content, name, mime);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Image.Corrupted", (await ReadJsonAsync(response)).GetProperty("code").GetString());
        Assert.Empty(h.Images.All);
        Assert.Empty(h.StoredFiles());
    }

    public static TheoryData<byte[], string, string> CorruptFiles()
    {
        byte[] png = TestImages.Png(20, 20);
        byte[] flipped = [.. png];
        flipped[flipped.Length / 2] ^= 0xFF;

        return new TheoryData<byte[], string, string>
        {
            { png[..(png.Length / 2)], "truncada.png", "image/png" },
            { flipped, "alterada.png", "image/png" },
            { TestImages.Jpeg(withEndOfImage: false), "sin-fin.jpg", "image/jpeg" },
            { TestImages.Jpeg()[..30], "cortada.jpg", "image/jpeg" },
            { TestImages.WebPLossless()[..^4], "cortada.webp", "image/webp" },
            { [.. TestImages.Png(), .. "<?php ?>"u8.ToArray()], "polyglot.png", "image/png" }
        };
    }

    [Fact]
    public async Task Upload_AnImageWithTooManyPixels_Returns400()
    {
        using Harness h = Harness.Create(factory, o => o.MaxImagePixels = 50);

        HttpResponseMessage response = await h.UploadImageAsync(TestImages.Png(10, 10), "grande.png", "image/png");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Image.DimensionsNotAllowed", (await ReadJsonAsync(response)).GetProperty("code").GetString());
    }

    // ------------------------------------------------------------- tamaño

    [Fact]
    public async Task Upload_AFileAboveTheLimit_Returns413_AndStoresNothing()
    {
        using Harness h = Harness.Create(factory, o => o.MaxFileSizeBytes = 2_000);
        byte[] content = [.. TestImages.Png(), .. new byte[5_000]];

        HttpResponseMessage response = await h.UploadImageAsync(content, "pesada.png", "image/png");

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("Image.TooLarge", (await ReadJsonAsync(response)).GetProperty("code").GetString());
        Assert.Empty(h.StoredFiles());
    }

    [Fact]
    public async Task Upload_AHugeBody_IsRejectedBeforeReadingIt()
    {
        using Harness h = Harness.Create(factory, o => o.MaxFileSizeBytes = 2_000);

        HttpResponseMessage response = await h.UploadImageAsync(new byte[2_000_000], "enorme.png", "image/png");

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal("Image.TooLarge", (await ReadJsonAsync(response)).GetProperty("code").GetString());
        Assert.Empty(h.StoredFiles());
    }

    [Fact]
    public async Task Upload_AFileExactlyAtTheLimit_IsAccepted()
    {
        byte[] png = TestImages.Png(6, 4);
        using Harness h = Harness.Create(factory, o => o.MaxFileSizeBytes = png.Length);

        Assert.Equal(HttpStatusCode.Created, (await h.UploadImageAsync(png, "justo.png", "image/png")).StatusCode);
    }

    // ----------------------------------------------------- permisos y alcance

    [Fact]
    public async Task Upload_WithoutAToken_Returns401()
    {
        using Harness h = Harness.Create(factory);

        HttpResponseMessage response = await h.Upload(h.Anonymous, TestImages.Png(), "a.png", "image/png");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(h.StoredFiles());
    }

    [Fact]
    public async Task Upload_AnActiveUserWithoutAnyGrant_Returns201_AndTheUploadIsRecordedWithTheirIdentity()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(Harness.NoGrants));

        HttpResponseMessage response = await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Single(h.Images.All);
        Assert.Single(h.StoredFiles());

        JsonElement body = await ReadJsonAsync(response);
        SecurityEventDraft recorded = Assert.Single(h.Events.Committed);
        Assert.Equal(SecurityEventTypes.ImageUploaded, recorded.EventType);
        Assert.Equal(h.TestUsers.MainUser, recorded.ActorUserId);
        Assert.Equal(Guid.Parse(body.GetProperty("id").GetString()!), recorded.ResourceId);
        Assert.Equal("BranchImage", recorded.ResourceType);
    }

    [Theory]
    [InlineData(PermissionCodes.BranchesManageHours)]
    [InlineData(PermissionCodes.EstablishmentsUpdate)]
    [InlineData(PermissionCodes.AdminManageUsers)]
    public async Task Upload_AnUnrelatedPermissionNeitherHelpsNorHurts_Returns201(string unrelatedPermission)
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(
            new PermissionGrant(unrelatedPermission, ScopeType.Global, null, null)));

        Assert.Equal(
            HttpStatusCode.Created,
            (await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png")).StatusCode);
    }

    [Fact]
    public async Task Upload_ARegularUser_CannotChooseThePrimaryImageNorTheOrder()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(Harness.NoGrants));
        HttpClient manager = h.ClientFor(h.AddUser(
            new PermissionGrant(PermissionCodes.BranchesManageImages, ScopeType.Branch, null, Harness.TheBranch)));

        HttpResponseMessage first = await h.Upload(manager, TestImages.Png(), "gestor.png", "image/png");
        string primaryId = (await ReadJsonAsync(first)).GetProperty("id").GetString()!;

        HttpResponseMessage regular = await h.UploadImageAsync(
            TestImages.Png(), "visita.png", "image/png", ("isPrimary", "true"), ("sortOrder", "0"));
        JsonElement body = await ReadJsonAsync(regular);

        Assert.Equal(HttpStatusCode.Created, regular.StatusCode);
        Assert.False(body.GetProperty("isPrimary").GetBoolean());
        Assert.Equal(1, body.GetProperty("sortOrder").GetInt32());
        BranchImage primary = Assert.Single(h.Images.All, i => i.IsPrimary);
        Assert.Equal(primaryId, primary.Id.Value.ToString());
    }

    [Fact]
    public async Task Upload_ARegularUser_DoesNotBecomeThePrimaryEvenOnAnEmptyGallery()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(Harness.NoGrants));

        JsonElement body = await ReadJsonAsync(await h.UploadImageAsync(
            TestImages.Png(), "a.png", "image/png", ("isPrimary", "true")));

        Assert.False(body.GetProperty("isPrimary").GetBoolean());
        Assert.DoesNotContain(h.Images.All, i => i.IsPrimary);
    }

    [Fact]
    public async Task Upload_TheManagerOfThatBranch_KeepsTheirPrivileges()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(
            new PermissionGrant(PermissionCodes.BranchesManageImages, ScopeType.Branch, null, Harness.TheBranch)));

        JsonElement body = await ReadJsonAsync(await h.UploadImageAsync(
            TestImages.Png(), "a.png", "image/png", ("isPrimary", "true"), ("sortOrder", "3")));

        Assert.True(body.GetProperty("isPrimary").GetBoolean());
        Assert.Equal(3, body.GetProperty("sortOrder").GetInt32());
    }

    [Fact]
    public async Task Upload_TheEstablishmentManager_KeepsTheirPrivilegesOnItsBranches()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(
            new PermissionGrant(PermissionCodes.BranchesManageImages, ScopeType.Establishment, Harness.TheEstablishment, null)));

        JsonElement body = await ReadJsonAsync(await h.UploadImageAsync(
            TestImages.Png(), "a.png", "image/png", ("isPrimary", "true")));

        Assert.True(body.GetProperty("isPrimary").GetBoolean());
    }

    [Theory]
    [InlineData(ScopeType.Branch)]
    [InlineData(ScopeType.Establishment)]
    public async Task Upload_AManagerOfAnotherBranchOrEstablishment_IsARegularUserHere(ScopeType scope)
    {
        PermissionGrant other = scope == ScopeType.Branch
            ? new PermissionGrant(PermissionCodes.BranchesManageImages, scope, null, Harness.OtherBranch)
            : new PermissionGrant(PermissionCodes.BranchesManageImages, scope, Harness.OtherEstablishment, null);
        using Harness h = Harness.Create(factory, access: Harness.Access(other));

        HttpResponseMessage response = await h.UploadImageAsync(
            TestImages.Png(), "a.png", "image/png", ("isPrimary", "true"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.False((await ReadJsonAsync(response)).GetProperty("isPrimary").GetBoolean());
    }

    [Fact]
    public async Task Upload_AnAccountThatIsNotActive_Returns401_AndNothingIsStoredOrRecorded()
    {
        // «Activa» es la única condición con la que un token es válido: una cuenta sin verificar, suspendida o
        // eliminada no es «activa» y su token deja de servir.
        TestAccess access = Harness.Access(Harness.NoGrants);
        access.SetUser(access.MainUser, isActive: false);
        using Harness h = Harness.Create(factory, access: access);

        HttpResponseMessage response = await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(h.Images.All);
        Assert.Empty(h.StoredFiles());
        Assert.Empty(h.Events.Committed);
    }

    [Fact]
    public async Task Upload_AnUnknownAccount_Returns401()
    {
        // Token válido de una persona que ya no existe en la base de datos.
        TestAccess access = Harness.Access(Harness.NoGrants);
        using Harness h = Harness.Create(factory, access: access);
        HttpClient ghost = h.ClientFor(UserId.New(), registered: false);

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await h.Upload(ghost, TestImages.Png(), "a.png", "image/png")).StatusCode);
    }

    [Fact]
    public async Task Upload_ATokenWithAStaleSecurityVersion_Returns401()
    {
        TestAccess access = Harness.Access(Harness.NoGrants);
        access.SetSecurityVersion(access.MainUser, 5);
        using Harness h = Harness.Create(factory, access: access);

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png")).StatusCode);
    }

    [Fact]
    public async Task Upload_AnExpiredToken_Returns401()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(Harness.NoGrants));
        HttpClient expired = h.ClientWithToken(
            TestAccess.CreateToken(h.Configuration, h.TestUsers.MainUser, expiresAtUtc: DateTime.UtcNow.AddMinutes(-5)));

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await h.Upload(expired, TestImages.Png(), "a.png", "image/png")).StatusCode);
    }

    [Fact]
    public async Task Upload_ATokenSignedWithAnotherKey_Returns401()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(Harness.NoGrants));
        HttpClient forged = h.ClientWithToken(
            TestAccess.CreateToken(h.Configuration, h.TestUsers.MainUser, signingKey: new string('x', 64)));

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await h.Upload(forged, TestImages.Png(), "a.png", "image/png")).StatusCode);
    }

    // ----------------------- la gestión de la galería sigue siendo administrativa

    [Fact]
    public async Task ARegularUser_CannotManageTheGallery_NorTheEstablishment_NorReadTheAdminList()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(Harness.NoGrants));
        HttpClient manager = h.ClientFor(h.AddUser(
            new PermissionGrant(PermissionCodes.BranchesManageImages, ScopeType.Global, null, null)));
        string imageId = (await ReadJsonAsync(
            await h.Upload(manager, TestImages.Png(), "a.png", "image/png"))).GetProperty("id").GetString()!;

        string images = $"/api/v1/branches/{h.BranchId.Value}/images";
        HttpClient user = h.Client;
        var edit = new { url = "https://x.example/a.jpg", fileName = "a.jpg", alternativeText = (string?)null, sortOrder = 0 };

        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync(images, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsJsonAsync(
            images, new { url = "https://x.example/a.jpg", fileName = "a.jpg", isPrimary = true, sortOrder = 0 }, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PutAsJsonAsync($"{images}/{imageId}", edit, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PatchAsync($"{images}/{imageId}/primary", null, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PatchAsJsonAsync($"{images}/{imageId}/status", new { isActive = false }, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PutAsJsonAsync(
            $"{images}/order", new { images = new[] { new { imageId, sortOrder = 5 } } }, Token)).StatusCode);

        // Establecimiento: ni edición completa ni cambio de estado.
        string establishment = $"/api/v1/establishments/{h.EstablishmentId.Value}";
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PutAsJsonAsync(
            establishment,
            new { categoryId = Guid.NewGuid(), name = "X", slug = "x", isVerified = false }, Token)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PatchAsJsonAsync(
            $"{establishment}/status", new { isActive = false }, Token)).StatusCode);

        // No existe ninguna forma de eliminar.
        HttpStatusCode delete = (await user.DeleteAsync($"{images}/{imageId}", Token)).StatusCode;
        Assert.True(delete is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.Forbidden);

        // Nada cambió.
        BranchImage image = Assert.Single(h.Images.All);
        Assert.True(image.IsActive);
        Assert.True(image.IsPrimary);
        Assert.Equal(0, image.SortOrder);
        Assert.StartsWith("http://localhost/media/", image.Url, StringComparison.Ordinal);
    }

    // ------------------------------------------- límite de frecuencia por persona

    [Fact]
    public async Task Upload_BeyondTheLimit_Returns429_WithRetryAfter_AndNoBody()
    {
        using Harness h = Harness.Create(factory, uploadLimit: 3);

        for (int i = 0; i < 3; i++)
        {
            Assert.Equal(
                HttpStatusCode.Created,
                (await h.UploadImageAsync(TestImages.Png(), $"a{i}.png", "image/png")).StatusCode);
        }

        HttpResponseMessage limited = await h.UploadImageAsync(TestImages.Png(), "a3.png", "image/png");

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        Assert.Equal(string.Empty, await limited.Content.ReadAsStringAsync(Token));
        Assert.Equal(3, h.StoredFiles().Count);
        Assert.Equal(3, h.Events.Committed.Count);
    }

    [Fact]
    public async Task Upload_TheLimitIsPerPerson_AnotherUserIsNotAffected()
    {
        using Harness h = Harness.Create(factory, uploadLimit: 2);
        HttpClient other = h.ClientFor(h.AddUser());

        await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");
        await h.UploadImageAsync(TestImages.Png(), "b.png", "image/png");

        Assert.Equal(HttpStatusCode.TooManyRequests, (await h.UploadImageAsync(TestImages.Png(), "c.png", "image/png")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await h.Upload(other, TestImages.Png(), "d.png", "image/png")).StatusCode);
    }

    [Fact]
    public async Task Upload_RejectedAttempts_CountToo_SoProbingInvalidFilesIsNotAWayAround()
    {
        using Harness h = Harness.Create(factory, uploadLimit: 2);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await h.UploadImageAsync("GIF89a"u8.ToArray(), "a.gif", "image/gif")).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await h.UploadImageAsync("GIF89a"u8.ToArray(), "b.gif", "image/gif")).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await h.UploadImageAsync(TestImages.Png(), "c.png", "image/png")).StatusCode);
    }

    [Fact]
    public async Task Upload_TheGalleryAndTheLogoShareTheSameBudget()
    {
        using Harness h = Harness.Create(factory, uploadLimit: 2);

        Assert.Equal(HttpStatusCode.Created, (await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.UploadLogoAsync(TestImages.Png(), "logo.png", "image/png")).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await h.UploadImageAsync(TestImages.Png(), "b.png", "image/png")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await h.UploadLogoAsync(TestImages.Png(), "logo2.png", "image/png")).StatusCode);
    }

    [Fact]
    public async Task Upload_TheLimitIsEnforcedBeforeTheBodyIsRead_AndBeforeStoringAnything()
    {
        using Harness h = Harness.Create(factory, uploadLimit: 1);
        await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");
        int storedBefore = h.StoredFiles().Count;

        HttpResponseMessage limited = await h.UploadImageAsync(new byte[1_000_000], "enorme.png", "image/png");

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(storedBefore, h.StoredFiles().Count);
    }

    // --------------------------------------------- auditoría: quién cargó qué

    [Fact]
    public async Task Upload_EachSuccessfulUpload_IsRecordedWithItsOwnUser()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(Harness.NoGrants));
        UserId second = h.AddUser();

        await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");
        await h.Upload(h.ClientFor(second), TestImages.Png(), "b.png", "image/png");

        Assert.Equal(
            [h.TestUsers.MainUser.Value, second.Value],
            h.Events.Committed.Select(e => e.ActorUserId!.Value.Value));
        Assert.All(h.Events.Committed, e => Assert.Equal(SecurityEventTypes.ImageUploaded, e.EventType));
    }

    [Fact]
    public async Task Upload_AFailedPersistence_LeavesNoRecord_BecauseTheRecordIsPartOfTheSameTransaction()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(Harness.NoGrants));
        h.Images.SaveFailure = new InvalidOperationException("base de datos caída");

        HttpResponseMessage response = await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(h.Events.Committed);
        Assert.Empty(h.StoredFiles());
    }

    [Fact]
    public async Task Upload_ARejectedUpload_LeavesNoRecord()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(Harness.NoGrants));

        await h.UploadImageAsync("GIF89a"u8.ToArray(), "a.gif", "image/gif");
        await h.UploadImageAsync(TestImages.Png(20, 20)[..40], "b.png", "image/png");
        await h.UploadImageAsync(TestImages.Png(), "c.png", "image/png", ("sortOrder", "-1"));

        Assert.Empty(h.Events.Committed);
    }

    [Fact]
    public async Task Upload_ToAnUnknownBranch_Returns404_AndStoresNothing()
    {
        using Harness h = Harness.Create(factory);

        HttpResponseMessage response = await h.Upload(
            h.Client, TestImages.Png(), "a.png", "image/png", branchId: Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(h.StoredFiles());
    }

    [Fact]
    public async Task Upload_WithoutAFilePart_Returns400()
    {
        using Harness h = Harness.Create(factory);
        using var content = new MultipartFormDataContent { { new StringContent("sin archivo"), "alternativeText" } };

        HttpResponseMessage response = await h.Client.PostAsync(
            $"/api/v1/branches/{h.BranchId.Value}/images/upload", content, Token);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Image.FileRequired", (await ReadJsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Upload_AsJson_Returns415_BecauseTheEndpointOnlyTakesMultipart()
    {
        using Harness h = Harness.Create(factory);

        HttpResponseMessage response = await h.Client.PostAsJsonAsync(
            $"/api/v1/branches/{h.BranchId.Value}/images/upload", new { url = "https://x.test/a.png" }, Token);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task Upload_WithAnInvalidSortOrder_Returns400()
    {
        using Harness h = Harness.Create(factory);

        HttpResponseMessage response = await h.UploadImageAsync(
            TestImages.Png(), "a.png", "image/png", ("sortOrder", "-3"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(h.StoredFiles());
    }

    // ----------------------------------------------------- imagen principal

    [Fact]
    public async Task Upload_TheFirstImageBecomesPrimary_AndAnExplicitPrimaryReplacesIt()
    {
        using Harness h = Harness.Create(factory);

        await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");
        await h.UploadImageAsync(TestImages.Png(), "b.png", "image/png");
        HttpResponseMessage third = await h.UploadImageAsync(TestImages.Png(), "c.png", "image/png", ("isPrimary", "true"));

        string thirdId = (await ReadJsonAsync(third)).GetProperty("id").GetString()!;
        JsonElement list = await ReadJsonAsync(await h.Client.GetAsync($"/api/v1/branches/{h.BranchId.Value}/images", Token));

        JsonElement[] primaries = [.. list.GetProperty("images").EnumerateArray().Where(i => i.GetProperty("isPrimary").GetBoolean())];
        Assert.Single(primaries);
        Assert.Equal(thirdId, primaries[0].GetProperty("id").GetString());
        Assert.Equal(3, list.GetProperty("images").GetArrayLength());
    }

    [Fact]
    public async Task Upload_ParallelRequests_ForThePrimaryImage_LeaveExactlyOne()
    {
        using Harness h = Harness.Create(factory, o => o.MaxActiveImagesPerBranch = 50);

        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(i =>
            h.UploadImageAsync(TestImages.Png(), $"p{i}.png", "image/png", ("isPrimary", "true"))));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(12, h.Images.All.Count);
        Assert.Equal(1, h.Images.All.Count(i => i.IsPrimary));
        Assert.Equal(12, h.StoredFiles().Count);
        Assert.Equal(0, h.Images.LocksHeld);
    }

    [Fact]
    public async Task Upload_ParallelRequests_NeverExceedTheImageLimit()
    {
        using Harness h = Harness.Create(factory, o => o.MaxActiveImagesPerBranch = 3);

        HttpResponseMessage[] responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(i =>
            h.UploadImageAsync(TestImages.Png(), $"p{i}.png", "image/png")));

        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(3, h.Images.All.Count);
        Assert.Equal(3, h.StoredFiles().Count);
    }

    [Fact]
    public async Task Upload_WhenTheGalleryIsFull_Returns409_AndNoFileIsLeftBehind()
    {
        using Harness h = Harness.Create(factory, o => o.MaxActiveImagesPerBranch = 2);

        await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");
        await h.UploadImageAsync(TestImages.Png(), "b.png", "image/png");
        HttpResponseMessage third = await h.UploadImageAsync(TestImages.Png(), "c.png", "image/png");

        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);
        Assert.Equal("BranchImage.LimitReached", (await ReadJsonAsync(third)).GetProperty("code").GetString());
        Assert.Equal(2, h.StoredFiles().Count);
        Assert.Equal(2, h.Images.All.Count);
    }

    [Fact]
    public async Task Upload_WhenTheGalleryIsBusy_Returns503_AndNoFileIsLeftBehind()
    {
        using Harness h = Harness.Create(factory);
        h.Images.Busy = true;

        HttpResponseMessage response = await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("BranchImage.GalleryBusy", (await ReadJsonAsync(response)).GetProperty("code").GetString());
        Assert.Empty(h.StoredFiles());
    }

    // ----------------------------------------------------------- fallos

    [Fact]
    public async Task Upload_WhenTheStorageIsNotConfigured_Returns503_WithoutLeakingDetails()
    {
        using Harness h = Harness.Create(factory, configure: o =>
        {
            o.Directory = null;
            o.PublicBaseUrl = null;
        });

        HttpResponseMessage response = await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        string text = await response.Content.ReadAsStringAsync(Token);
        Assert.Contains("Image.StorageUnavailable", text, StringComparison.Ordinal);
        Assert.DoesNotContain("ImageStorage:Directory", text, StringComparison.Ordinal);
        Assert.Empty(h.Images.All);
    }

    [Fact]
    public async Task Upload_WhenTheDiskCannotBeWritten_Returns503_AndNothingIsPersisted()
    {
        using Harness h = Harness.Create(factory, configureAfterRootCreated: (o, root) =>
        {
            // Un archivo donde debería haber un directorio: ninguna escritura puede completarse.
            Directory.CreateDirectory(root);
            string blocker = Path.Combine(root, "bloqueo");
            File.WriteAllText(blocker, "no es un directorio");
            o.Directory = Path.Combine(blocker, "imagenes");
        });

        HttpResponseMessage response = await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        string text = await response.Content.ReadAsStringAsync(Token);
        Assert.DoesNotContain(h.Root, text, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(h.Images.All);
    }

    [Fact]
    public async Task Upload_WhenPersistenceFails_Returns500_AndTheStoredFileIsRemoved()
    {
        using Harness h = Harness.Create(factory);
        h.Images.SaveFailure = new InvalidOperationException("base de datos caída");

        HttpResponseMessage response = await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(h.StoredFiles());
        Assert.Empty(h.Images.All);
        Assert.Equal(0, h.Images.LocksHeld);
        Assert.DoesNotContain("base de datos", await response.Content.ReadAsStringAsync(Token), StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------- publicación de archivos

    [Fact]
    public async Task Static_OnlyImagesInThePublicFolderAreServed()
    {
        using Harness h = Harness.Create(factory);
        string branchFolder = h.PublicPath($"branches/{h.BranchId.Value:D}");
        Directory.CreateDirectory(branchFolder);

        foreach (string name in new[] { "nota.txt", "shell.php", "pagina.html", "app.config", "x.svg", "x.gif", ".oculto", "x.png.php" })
        {
            await File.WriteAllTextAsync(Path.Combine(branchFolder, name), "contenido", Token);
        }

        await File.WriteAllBytesAsync(Path.Combine(h.Root, "tmp", "a.part"), TestImages.Png(), Token);
        await File.WriteAllBytesAsync(Path.Combine(h.Root, "fuera.png"), TestImages.Png(), Token);

        foreach (string name in new[] { "nota.txt", "shell.php", "pagina.html", "app.config", "x.svg", "x.gif", ".oculto", "x.png.php" })
        {
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await h.Anonymous.GetAsync($"/media/branches/{h.BranchId.Value:D}/{name}", Token)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await h.Anonymous.GetAsync("/media/", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await h.Anonymous.GetAsync("/media/branches/", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await h.Anonymous.GetAsync($"/media/branches/{h.BranchId.Value:D}/", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await h.Anonymous.GetAsync("/media/../tmp/a.part", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await h.Anonymous.GetAsync("/media/%2e%2e/tmp/a.part", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await h.Anonymous.GetAsync("/media/%2e%2e%2ffuera.png", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await h.Anonymous.GetAsync("/media/tmp/a.part", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await h.Anonymous.GetAsync("/media/public/branches/x.png", Token)).StatusCode);
    }

    [Fact]
    public async Task Static_AnImageIsServed_OnlyFromItsKey_NotByGuessingTheFolder()
    {
        using Harness h = Harness.Create(factory);
        await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");
        BranchImage image = Assert.Single(h.Images.All);

        Assert.Equal(HttpStatusCode.OK, (await h.Anonymous.GetAsync($"/media/{image.StorageKey}", Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await h.Anonymous.GetAsync($"/media/{image.StorageKey}.bak", Token)).StatusCode);
    }

    [Fact]
    public async Task Static_WithoutConfiguration_PublishesNothing()
    {
        using Harness h = Harness.Create(factory, configure: o =>
        {
            o.Directory = null;
            o.PublicBaseUrl = null;
        });

        Assert.Equal(HttpStatusCode.NotFound, (await h.Anonymous.GetAsync("/media/branches/x.png", Token)).StatusCode);
    }

    // --------------------------------------- consulta administrativa de la galería

    [Fact]
    public async Task AdminList_WithThePermission_Returns200()
    {
        using Harness h = Harness.Create(factory);
        await h.UploadImageAsync(TestImages.Png(), "a.png", "image/png");

        HttpResponseMessage response = await h.Client.GetAsync($"/api/v1/branches/{h.BranchId.Value}/images", Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, (await ReadJsonAsync(response)).GetProperty("images").GetArrayLength());
    }

    [Fact]
    public async Task AdminList_WithoutAToken_Returns401()
    {
        using Harness h = Harness.Create(factory);

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await h.Anonymous.GetAsync($"/api/v1/branches/{h.BranchId.Value}/images", Token)).StatusCode);
    }

    [Fact]
    public async Task AdminList_WithoutThePermission_Returns403()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(Harness.NoGrants));

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await h.Client.GetAsync($"/api/v1/branches/{h.BranchId.Value}/images", Token)).StatusCode);
    }

    [Fact]
    public async Task AdminList_ForABranchOutsideTheScope_Returns403()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(
            new PermissionGrant(PermissionCodes.BranchesManageImages, ScopeType.Branch, null, Harness.OtherBranch)));

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await h.Client.GetAsync($"/api/v1/branches/{h.BranchId.Value}/images", Token)).StatusCode);
    }

    [Fact]
    public async Task AdminList_WithTheBranchGrant_OfThatBranch_Returns200()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(
            new PermissionGrant(PermissionCodes.BranchesManageImages, ScopeType.Branch, null, Harness.TheBranch)));

        Assert.Equal(
            HttpStatusCode.OK,
            (await h.Client.GetAsync($"/api/v1/branches/{h.BranchId.Value}/images", Token)).StatusCode);
    }

    // ----------------------------------------- los endpoints JSON no cambian

    [Fact]
    public async Task TheJsonEndpoint_StillRegistersAnExternalUrl_WithoutStorageData()
    {
        using Harness h = Harness.Create(factory);

        HttpResponseMessage response = await h.Client.PostAsJsonAsync(
            $"/api/v1/branches/{h.BranchId.Value}/images",
            new { url = "https://cdn.example.com/img.jpg", fileName = "img.jpg", alternativeText = (string?)null, isPrimary = false, sortOrder = 0 },
            Token);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull((await ReadJsonAsync(response)).GetProperty("id").GetString());
        BranchImage image = Assert.Single(h.Images.All);
        Assert.Null(image.StorageKey);
        Assert.Null(image.MimeType);
        Assert.False(image.IsPrimary);
    }

    [Fact]
    public async Task Swagger_DocumentsBothUploadEndpoints_AsMultipartFormData()
    {
        using Harness h = Harness.Create(factory);

        JsonElement swagger = await ReadJsonAsync(await h.Anonymous.GetAsync("/swagger/v1/swagger.json", Token));
        JsonElement paths = swagger.GetProperty("paths");

        JsonElement branchUpload = paths.GetProperty("/api/v1/branches/{branchId}/images/upload").GetProperty("post");
        JsonElement logoUpload = paths.GetProperty("/api/v1/establishments/{id}/logo").GetProperty("put");

        Assert.True(branchUpload.GetProperty("requestBody").GetProperty("content").TryGetProperty("multipart/form-data", out _));
        Assert.True(logoUpload.GetProperty("requestBody").GetProperty("content").TryGetProperty("multipart/form-data", out _));
        Assert.True(branchUpload.GetProperty("responses").TryGetProperty("413", out _));
        Assert.True(branchUpload.GetProperty("responses").TryGetProperty("415", out _));
    }

    // -------------------------------------------------------------------- logo

    [Fact]
    public async Task Logo_Valid_Returns200_ReplacesTheUrl_AndServesTheFile()
    {
        using Harness h = Harness.Create(factory);
        byte[] png = TestImages.Png(8, 8);

        HttpResponseMessage response = await h.UploadLogoAsync(png, "logo.png", "image/png");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string url = (await ReadJsonAsync(response)).GetProperty("logoUrl").GetString()!;

        Assert.StartsWith($"http://localhost/media/establishments/{h.EstablishmentId.Value:D}/logo/", url, StringComparison.Ordinal);
        Assert.Equal(url, h.Establishments.Single.LogoUrl);
        Assert.StartsWith($"establishments/{h.EstablishmentId.Value:D}/logo/", h.Establishments.Single.LogoStorageKey, StringComparison.Ordinal);

        HttpResponseMessage served = await h.Anonymous.GetAsync(new Uri(url).AbsolutePath, Token);
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal(png, await served.Content.ReadAsByteArrayAsync(Token));
    }

    [Fact]
    public async Task Logo_ReplacedTwice_GetsANewUrl_AndTheFirstFileIsKept()
    {
        using Harness h = Harness.Create(factory);

        string first = (await ReadJsonAsync(await h.UploadLogoAsync(TestImages.Png(), "a.png", "image/png"))).GetProperty("logoUrl").GetString()!;
        string second = (await ReadJsonAsync(await h.UploadLogoAsync(TestImages.Png(), "b.png", "image/png"))).GetProperty("logoUrl").GetString()!;

        Assert.NotEqual(first, second);
        Assert.Equal(HttpStatusCode.OK, (await h.Anonymous.GetAsync(new Uri(first).AbsolutePath, Token)).StatusCode);
        Assert.Equal(2, h.StoredFiles().Count);
    }

    [Fact]
    public async Task Logo_NotAllowedContent_Returns415_AndKeepsTheCurrentLogo()
    {
        using Harness h = Harness.Create(factory);

        HttpResponseMessage response = await h.UploadLogoAsync("GIF89a"u8.ToArray(), "logo.gif", "image/gif");

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        Assert.Equal("https://externo.example.com/logo-previo.png", h.Establishments.Single.LogoUrl);
        Assert.Empty(h.StoredFiles());
    }

    [Fact]
    public async Task Logo_ACorruptFile_Returns400_AndKeepsTheCurrentLogo()
    {
        using Harness h = Harness.Create(factory);
        byte[] png = TestImages.Png(20, 20);

        HttpResponseMessage response = await h.UploadLogoAsync(png[..(png.Length / 2)], "logo.png", "image/png");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("https://externo.example.com/logo-previo.png", h.Establishments.Single.LogoUrl);
    }

    [Fact]
    public async Task Logo_AFileAboveTheLimit_Returns413()
    {
        using Harness h = Harness.Create(factory, o => o.MaxFileSizeBytes = 1_000);

        HttpResponseMessage response = await h.UploadLogoAsync(new byte[3_000_000], "logo.png", "image/png");

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Logo_WithoutAToken_Returns401()
    {
        using Harness h = Harness.Create(factory);

        HttpResponseMessage response = await h.UploadLogo(h.Anonymous, TestImages.Png(), "logo.png", "image/png");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Logo_AnActiveUserWithoutAnyGrant_Returns200_AndTheReplacementIsRecordedWithTheirIdentity()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(Harness.NoGrants));

        HttpResponseMessage response = await h.UploadLogoAsync(TestImages.Png(), "logo.png", "image/png");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Single(h.StoredFiles());
        Assert.StartsWith("http://localhost/media/establishments/", h.Establishments.Single.LogoUrl, StringComparison.Ordinal);

        SecurityEventDraft recorded = Assert.Single(h.Events.Committed);
        Assert.Equal(SecurityEventTypes.LogoUploaded, recorded.EventType);
        Assert.Equal(h.TestUsers.MainUser, recorded.ActorUserId);
        Assert.Equal(h.EstablishmentId.Value, recorded.ResourceId);
        Assert.Equal("Establishment", recorded.ResourceType);
    }

    [Fact]
    public async Task Logo_AGrantOnAnotherEstablishmentOrAScopeThatDoesNotApply_DoesNotMatter_Returns200()
    {
        using Harness other = Harness.Create(factory, access: Harness.Access(
            new PermissionGrant(PermissionCodes.EstablishmentsUpdate, ScopeType.Establishment, Harness.OtherEstablishment, null)));
        using Harness branchOnly = Harness.Create(factory, access: Harness.Access(
            new PermissionGrant(PermissionCodes.BranchesManageImages, ScopeType.Branch, null, Harness.TheBranch)));

        Assert.Equal(HttpStatusCode.OK, (await other.UploadLogoAsync(TestImages.Png(), "logo.png", "image/png")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await branchOnly.UploadLogoAsync(TestImages.Png(), "logo.png", "image/png")).StatusCode);
    }

    [Fact]
    public async Task Logo_AnAccountThatIsNotActive_Returns401_AndNothingChanges()
    {
        TestAccess access = Harness.Access(Harness.NoGrants);
        access.SetUser(access.MainUser, isActive: false);
        using Harness h = Harness.Create(factory, access: access);

        HttpResponseMessage response = await h.UploadLogoAsync(TestImages.Png(), "logo.png", "image/png");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Empty(h.StoredFiles());
        Assert.Empty(h.Events.Committed);
        Assert.Equal("https://externo.example.com/logo-previo.png", h.Establishments.Single.LogoUrl);
    }

    [Fact]
    public async Task Logo_BeyondTheLimit_Returns429()
    {
        using Harness h = Harness.Create(factory, uploadLimit: 1);

        Assert.Equal(HttpStatusCode.OK, (await h.UploadLogoAsync(TestImages.Png(), "a.png", "image/png")).StatusCode);

        HttpResponseMessage limited = await h.UploadLogoAsync(TestImages.Png(), "b.png", "image/png");

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.NotNull(limited.Headers.RetryAfter);
    }

    [Fact]
    public async Task Logo_AFailedPersistence_LeavesNoRecordAndNoFile()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(Harness.NoGrants));
        h.Establishments.SaveFailure = new InvalidOperationException("base de datos caída");

        HttpResponseMessage response = await h.UploadLogoAsync(TestImages.Png(), "logo.png", "image/png");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(h.Events.Committed);
        Assert.Empty(h.StoredFiles());
    }

    [Fact]
    public async Task Logo_WithTheEstablishmentGrant_Returns200()
    {
        using Harness h = Harness.Create(factory, access: Harness.Access(
            new PermissionGrant(PermissionCodes.EstablishmentsUpdate, ScopeType.Establishment, Harness.TheEstablishment, null)));

        Assert.Equal(
            HttpStatusCode.OK,
            (await h.UploadLogoAsync(TestImages.Png(), "logo.png", "image/png")).StatusCode);
    }

    [Fact]
    public async Task Logo_ForAnUnknownEstablishment_Returns404()
    {
        using Harness h = Harness.Create(factory);

        HttpResponseMessage response = await h.UploadLogo(
            h.Client, TestImages.Png(), "logo.png", "image/png", establishmentId: Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Empty(h.StoredFiles());
    }

    [Fact]
    public async Task Logo_WhenTheStorageFails_Returns503_AndKeepsTheCurrentLogo()
    {
        using Harness h = Harness.Create(factory, configure: o => o.Directory = null);

        HttpResponseMessage response = await h.UploadLogoAsync(TestImages.Png(), "logo.png", "image/png");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("https://externo.example.com/logo-previo.png", h.Establishments.Single.LogoUrl);
    }

    [Fact]
    public async Task Logo_WhenPersistenceFails_Returns500_AndTheStoredFileIsRemoved()
    {
        using Harness h = Harness.Create(factory);
        h.Establishments.SaveFailure = new InvalidOperationException("base de datos caída");

        HttpResponseMessage response = await h.UploadLogoAsync(TestImages.Png(), "logo.png", "image/png");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(h.StoredFiles());
    }

    // ------------------------------------------------------------------ apoyo

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static string ExtractSegment(string url, string after)
    {
        string[] parts = new Uri(url).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts[Array.IndexOf(parts, after) + 1];
    }

    /// <summary>Un host de pruebas completo con su directorio de almacenamiento y sus repositorios en memoria.</summary>
    private sealed class Harness : IDisposable
    {
        public static readonly Guid TheBranchId = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc");
        public static readonly Guid OtherBranchId = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
        public static readonly Guid TheEstablishmentId = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");
        public static readonly Guid OtherEstablishmentId = Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff");

        public static readonly EstablishmentBranchId TheBranch = new(TheBranchId);
        public static readonly EstablishmentBranchId OtherBranch = new(OtherBranchId);
        public static readonly EstablishmentId TheEstablishment = new(TheEstablishmentId);
        public static readonly EstablishmentId OtherEstablishment = new(OtherEstablishmentId);

        public static readonly PermissionGrant[] NoGrants = [];

        private Harness(string root)
        {
            Root = root;
        }

        public string Root { get; }

        public EstablishmentBranchId BranchId { get; } = new(TheBranchId);

        public EstablishmentId EstablishmentId { get; } = new(TheEstablishmentId);

        private WebApplicationFactory<Program> _configured = null!;

        public MemoryImages Images { get; } = new();

        public MemoryEstablishments Establishments { get; } = new();

        /// <summary>Eventos de seguridad de operaciones exitosas, confirmados o descartados con cada guardado.</summary>
        public TransactionalEvents Events { get; } = new();

        public TestAccess TestUsers { get; private set; } = null!;

        public IConfiguration Configuration => _configured.Services.GetRequiredService<IConfiguration>();

        public HttpClient Client { get; private set; } = null!;

        public HttpClient Anonymous { get; private set; } = null!;

        public static TestAccess Access(params PermissionGrant[] grants) => new(UserId.New(), grants);

        /// <param name="uploadLimit">
        /// Cargas permitidas por persona y ventana. Alto por defecto para que las pruebas que cargan muchas imágenes
        /// no dependan del límite; las pruebas del límite lo fijan en un valor pequeño.
        /// </param>
        public static Harness Create(
            WebApplicationFactory<Program> baseFactory,
            Action<ImageStorageOptions>? configure = null,
            TestAccess? access = null,
            Action<ImageStorageOptions, string>? configureAfterRootCreated = null,
            int uploadLimit = 1000)
        {
            string root = Path.Combine(Path.GetTempPath(), "lyria-upload-tests-" + Guid.NewGuid().ToString("N"));
            var harness = new Harness(root);
            harness.Build(baseFactory, configure, access ?? TestAccess.Everything(), configureAfterRootCreated, uploadLimit);

            return harness;
        }

        /// <summary>Registra otra persona activa en el mismo host, con las concesiones indicadas.</summary>
        public UserId AddUser(params PermissionGrant[] grants)
        {
            var id = UserId.New();
            TestUsers.SetUser(id, isActive: true, grants);

            return id;
        }

        /// <summary>Cliente autenticado como otra persona del mismo host.</summary>
        public HttpClient ClientFor(UserId user, bool registered = true) => TestUsers.CreateClient(_configured, user);

        /// <summary>Cliente con un token arbitrario (vencido, falsificado…).</summary>
        public HttpClient ClientWithToken(string token)
        {
            HttpClient client = _configured.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

            return client;
        }

        private void Build(
            WebApplicationFactory<Program> baseFactory,
            Action<ImageStorageOptions>? configure,
            TestAccess access,
            Action<ImageStorageOptions, string>? configureAfterRootCreated,
            int uploadLimit)
        {
            TestUsers = access;
            Images.Events = Events;
            Establishments.Events = Events;

            var establishment = Establishment.Create(
                EstablishmentId, EstablishmentCategoryId.New(), "Let It V", "let-it-v",
                null, null, null, "https://externo.example.com/logo-previo.png", null, null);
            Establishments.Seed(establishment);

            var branches = new MemoryBranches();
            branches.Seed(EstablishmentBranch.Create(
                BranchId, EstablishmentId, "Sede Palermo", "Costa Rica 5865",
                null, null, null, null, null, null, null,
                null, null, null, null, null, "America/Argentina/Buenos_Aires"));

            Images.Branches = branches;

            access.Reader.AddBranch(BranchId, EstablishmentId);
            access.Reader.AddBranch(OtherBranch, OtherEstablishment);

            WebApplicationFactory<Program> configured = baseFactory.WithWebHostBuilder(builder =>
            {
                builder.ConfigureAppConfiguration((_, config) =>
                {
                    config.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Serilog:WriteTo:1:Args:path"] =
                            Path.Combine(Path.GetTempPath(), "lyria-test-logs", "lyria-.log")
                    });
                });

                builder.ConfigureServices(services =>
                {
                    access.Install(services);
                    services.AddSingleton<IEstablishmentBranchRepository>(branches);
                    services.AddSingleton<IBranchImageRepository>(Images);
                    services.AddSingleton<IBranchImageReadService>(Images);
                    services.AddSingleton<IEstablishmentRepository>(Establishments);
                    services.AddSingleton<ISecurityEventStager>(Events);

                    services.PostConfigure<ImageUploadRateLimitOptions>(options =>
                    {
                        options.PermitLimit = uploadLimit;
                        options.WindowSeconds = 600;
                    });

                    services.PostConfigure<ImageStorageOptions>(options =>
                    {
                        options.Directory = Root;
                        options.PublicBaseUrl = "http://localhost/media";
                        configureAfterRootCreated?.Invoke(options, Root);
                        configure?.Invoke(options);
                    });
                });
            });

            _configured = configured;
            Client = access.CreateClient(configured);
            Anonymous = configured.CreateClient();
        }

        public string PublicPath(string key) =>
            Path.Combine(Root, "public", key.Replace('/', Path.DirectorySeparatorChar));

        public List<string> StoredFiles()
        {
            string publicDirectory = Path.Combine(Root, "public");

            return Directory.Exists(publicDirectory)
                ? [.. Directory.EnumerateFiles(publicDirectory, "*", SearchOption.AllDirectories)]
                : [];
        }

        public Task<HttpResponseMessage> UploadImageAsync(
            byte[] content, string fileName, string contentType, params (string Name, string Value)[] fields) =>
            Upload(Client, content, fileName, contentType, fields: fields);

        public async Task<HttpResponseMessage> Upload(
            HttpClient client,
            byte[] content,
            string fileName,
            string contentType,
            Guid? branchId = null,
            params (string Name, string Value)[] fields)
        {
            using MultipartFormDataContent form = BuildForm(content, fileName, contentType, fields);

            return await client.PostAsync(
                $"/api/v1/branches/{branchId ?? BranchId.Value}/images/upload",
                form,
                TestContext.Current.CancellationToken);
        }

        public Task<HttpResponseMessage> UploadLogoAsync(byte[] content, string fileName, string contentType) =>
            UploadLogo(Client, content, fileName, contentType);

        public async Task<HttpResponseMessage> UploadLogo(
            HttpClient client, byte[] content, string fileName, string contentType, Guid? establishmentId = null)
        {
            using MultipartFormDataContent form = BuildForm(content, fileName, contentType, []);

            return await client.PutAsync(
                $"/api/v1/establishments/{establishmentId ?? EstablishmentId.Value}/logo",
                form,
                TestContext.Current.CancellationToken);
        }

        private static MultipartFormDataContent BuildForm(
            byte[] content, string fileName, string contentType, (string Name, string Value)[] fields)
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(content);
            file.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
            form.Add(file, "file", fileName);

            foreach ((string name, string value) in fields)
            {
                form.Add(new StringContent(value), name);
            }

            return form;
        }

        public void Dispose()
        {
            Client.Dispose();
            Anonymous.Dispose();
            Images.Dispose();

            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }

    private sealed class MemoryBranches : IEstablishmentBranchRepository
    {
        private readonly List<EstablishmentBranch> _items = [];

        public void Seed(EstablishmentBranch branch) => _items.Add(branch);

        public Task<EstablishmentBranch?> GetByIdAsync(EstablishmentBranchId id, CancellationToken cancellationToken) =>
            Task.FromResult(_items.FirstOrDefault(b => b.Id == id));

        public Task<bool> ExistsByIdAsync(EstablishmentBranchId id, CancellationToken cancellationToken) =>
            Task.FromResult(_items.Any(b => b.Id == id));

        public Task<bool> ExistsByNameWithinEstablishmentAsync(
            EstablishmentId establishmentId, string normalizedName,
            EstablishmentBranchId? excludingId, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public void Add(EstablishmentBranch branch) => _items.Add(branch);

        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class MemoryEstablishments : IEstablishmentRepository
    {
        private readonly List<Establishment> _items = [];

        public Exception? SaveFailure { get; set; }

        public TransactionalEvents Events { get; set; } = null!;

        public Establishment Single => _items.Single();

        public void Seed(Establishment establishment) => _items.Add(establishment);

        public Task<Establishment?> GetByIdAsync(EstablishmentId id, CancellationToken cancellationToken) =>
            Task.FromResult(_items.FirstOrDefault(e => e.Id == id));

        public Task<bool> ExistsBySlugAsync(
            string normalizedSlug, EstablishmentId? excludingId, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task AddAsync(Establishment establishment, CancellationToken cancellationToken)
        {
            _items.Add(establishment);
            return Task.CompletedTask;
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            if (SaveFailure is not null)
            {
                Events.Rollback();
                throw SaveFailure;
            }

            Events.Commit();

            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Registro de eventos con el comportamiento de la base de datos real: lo que se prepara se confirma solo si el
    /// guardado del caso de uso prospera, y se descarta si falla.
    /// </summary>
    private sealed class TransactionalEvents : ISecurityEventStager
    {
        private readonly Lock _gate = new();
        private readonly List<SecurityEventDraft> _pending = [];
        private readonly List<SecurityEventDraft> _committed = [];

        public IReadOnlyList<SecurityEventDraft> Committed
        {
            get
            {
                lock (_gate)
                {
                    return [.. _committed];
                }
            }
        }

        public void Stage(SecurityEventDraft draft)
        {
            lock (_gate)
            {
                _pending.Add(draft);
            }
        }

        public void Commit()
        {
            lock (_gate)
            {
                _committed.AddRange(_pending);
                _pending.Clear();
            }
        }

        public void Rollback()
        {
            lock (_gate)
            {
                _pending.Clear();
            }
        }
    }

    /// <summary>
    /// Galería en memoria. El bloqueo por sede reproduce el de SQL Server: quien lo toma excluye a los
    /// demás hasta liberarlo, y la lectura cede el hilo para dar oportunidad a que otro compita.
    /// </summary>
    private sealed class MemoryImages : IBranchImageRepository, IBranchImageReadService, IDisposable
    {
        private readonly List<BranchImage> _images = [];
        private readonly Lock _gate = new();
        private readonly SemaphoreSlim _lock = new(1, 1);
        public void Dispose() => _lock.Dispose();

        private int _held;

        public MemoryBranches Branches { get; set; } = null!;

        public TransactionalEvents Events { get; set; } = null!;

        public bool Busy { get; set; }

        public Exception? SaveFailure { get; set; }

        public int LocksHeld => Volatile.Read(ref _held);

        public IReadOnlyList<BranchImage> All
        {
            get
            {
                lock (_gate)
                {
                    return [.. _images];
                }
            }
        }

        public Task<BranchImage?> GetByIdAsync(BranchImageId id, CancellationToken cancellationToken) =>
            Task.FromResult(All.FirstOrDefault(i => i.Id == id));

        public async Task<List<BranchImage>> GetActiveByBranchIdAsync(
            EstablishmentBranchId branchId, CancellationToken cancellationToken)
        {
            await Task.Yield();
            await Task.Delay(5, cancellationToken);

            return [.. All.Where(i => i.BranchId == branchId && i.IsActive).OrderBy(i => i.SortOrder)];
        }

        public async Task<IAsyncDisposable?> TryLockGalleryAsync(
            EstablishmentBranchId branchId, CancellationToken cancellationToken)
        {
            if (Busy)
            {
                return null;
            }

            await _lock.WaitAsync(cancellationToken);
            Interlocked.Increment(ref _held);

            return new Release(this);
        }

        public void Add(BranchImage image)
        {
            lock (_gate)
            {
                _images.Add(image);
            }
        }

        public Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            if (SaveFailure is null)
            {
                Events.Commit();

                return Task.CompletedTask;
            }

            // Una persistencia real descarta lo pendiente si el guardado falla, también el evento de auditoría.
            lock (_gate)
            {
                _images.Clear();
            }

            Events.Rollback();

            throw SaveFailure;
        }

        public Task<bool> BranchExistsAsync(EstablishmentBranchId branchId, CancellationToken cancellationToken) =>
            Branches.ExistsByIdAsync(branchId, cancellationToken);

        public Task<BranchImagesResponse?> GetByBranchIdAsync(
            EstablishmentBranchId branchId, CancellationToken cancellationToken)
        {
            List<BranchImageResponse> items = [.. All
                .Where(i => i.BranchId == branchId && i.IsActive)
                .OrderBy(i => i.SortOrder)
                .Select(i => new BranchImageResponse(
                    i.Id.Value, i.Url, i.FileName, i.AlternativeText, i.IsPrimary, i.SortOrder, i.IsActive))];

            return Task.FromResult<BranchImagesResponse?>(new BranchImagesResponse(branchId.Value, items));
        }

        private sealed class Release(MemoryImages owner) : IAsyncDisposable
        {
            public ValueTask DisposeAsync()
            {
                Interlocked.Decrement(ref owner._held);
                owner._lock.Release();

                return ValueTask.CompletedTask;
            }
        }
    }
}
