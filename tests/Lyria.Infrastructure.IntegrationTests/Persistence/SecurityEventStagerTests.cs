using Lyria.Application.Common.Authorization;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Establishments.Categories;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.Administration;
using Lyria.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence;

/// <summary>
/// El evento de una carga se guarda en la MISMA transacción que la imagen: o existen los dos, o ninguno.
/// </summary>
public sealed class SecurityEventStagerTests : IDisposable
{
    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static SecurityEventDraft Draft(UserId actor, Guid resourceId) =>
        SecurityEventDraft.Create(
            SecurityEventTypes.ImageUploaded,
            SecurityEventOutcome.Succeeded,
            actor,
            resourceType: "BranchImage",
            resourceId: resourceId,
            code: "BranchImage.Uploaded",
            detail: "format=png;bytes=10");

    [Fact]
    public async Task TheStagedEvent_IsPersisted_WithTheImage_InTheSameSave()
    {
        (UserId user, EstablishmentBranchId branch) = await SeedAsync();
        var imageId = BranchImageId.New();

        await using (LyriaDbContext context = _fixture.CreateContext())
        {
            var repository = new BranchImageRepository(context);
            var stager = new SecurityEventStager(context, _fixture.TimeProvider);

            repository.Add(BranchImage.Create(
                imageId, branch, "https://api.test/media/a.png", "a.png", null, false, 0, "branches/x/a.png", "image/png"));
            stager.Stage(Draft(user, imageId.Value));

            await repository.SaveChangesAsync(Token);
        }

        await using LyriaDbContext read = _fixture.CreateContext();
        SecurityEvent saved = await read.Set<SecurityEvent>().SingleAsync(Token);

        Assert.Equal(SecurityEventTypes.ImageUploaded, saved.EventType);
        Assert.Equal(SecurityEventOutcome.Succeeded, saved.Outcome);
        Assert.Equal(user, saved.ActorUserId);
        Assert.Equal("BranchImage", saved.ResourceType);
        Assert.Equal(imageId.Value, saved.ResourceId);
        Assert.Equal("BranchImage.Uploaded", saved.Code);
        Assert.Equal("format=png;bytes=10", saved.Detail);
        Assert.Single(await read.Set<BranchImage>().ToListAsync(Token));
    }

    [Fact]
    public async Task WhenTheImageCannotBeSaved_TheEventIsNotSaved_Either()
    {
        (UserId user, EstablishmentBranchId branch) = await SeedAsync();

        await using (LyriaDbContext first = _fixture.CreateContext())
        {
            first.Set<BranchImage>().Add(BranchImage.Create(
                BranchImageId.New(), branch, "https://api.test/media/a.png", "a.png", null, false, 0, "branches/x/dup.png", "image/png"));
            await first.SaveChangesAsync(Token);
        }

        await using (LyriaDbContext context = _fixture.CreateContext())
        {
            var repository = new BranchImageRepository(context);
            var stager = new SecurityEventStager(context, _fixture.TimeProvider);
            var imageId = BranchImageId.New();

            // La clave de almacenamiento ya existe: el guardado viola el índice único y falla.
            repository.Add(BranchImage.Create(
                imageId, branch, "https://api.test/media/b.png", "b.png", null, false, 1, "branches/x/dup.png", "image/png"));
            stager.Stage(Draft(user, imageId.Value));

            await Assert.ThrowsAsync<DbUpdateException>(() => repository.SaveChangesAsync(Token));
        }

        await using LyriaDbContext read = _fixture.CreateContext();

        Assert.Empty(await read.Set<SecurityEvent>().ToListAsync(Token));
        Assert.Single(await read.Set<BranchImage>().ToListAsync(Token));
    }

    [Fact]
    public async Task Staging_WritesNothingByItself()
    {
        (UserId user, _) = await SeedAsync();

        await using (LyriaDbContext context = _fixture.CreateContext())
        {
            new SecurityEventStager(context, _fixture.TimeProvider).Stage(Draft(user, Guid.NewGuid()));
        }

        await using LyriaDbContext read = _fixture.CreateContext();

        Assert.Empty(await read.Set<SecurityEvent>().ToListAsync(Token));
    }

    [Fact]
    public async Task TheLogoReplacement_IsRecordedWithTheEstablishmentChange()
    {
        (UserId user, EstablishmentBranchId branch) = await SeedAsync();
        EstablishmentId establishmentId;

        await using (LyriaDbContext lookup = _fixture.CreateContext())
        {
            establishmentId = (await lookup.Set<EstablishmentBranch>().SingleAsync(b => b.Id == branch, Token)).EstablishmentId;
        }

        await using (LyriaDbContext context = _fixture.CreateContext())
        {
            var repository = new EstablishmentRepository(context);
            var stager = new SecurityEventStager(context, _fixture.TimeProvider);

            Establishment establishment = (await repository.GetByIdAsync(establishmentId, Token))!;
            establishment.ReplaceLogo("https://api.test/media/establishments/e/logo/1.png", "establishments/e/logo/1.png");
            stager.Stage(SecurityEventDraft.Create(
                SecurityEventTypes.LogoUploaded,
                SecurityEventOutcome.Succeeded,
                user,
                resourceType: "Establishment",
                resourceId: establishmentId.Value,
                code: "Establishment.LogoUploaded",
                detail: "format=png;bytes=10"));

            await repository.SaveChangesAsync(Token);
        }

        await using LyriaDbContext read = _fixture.CreateContext();
        SecurityEvent saved = await read.Set<SecurityEvent>().SingleAsync(Token);
        Establishment loaded = await read.Set<Establishment>().SingleAsync(e => e.Id == establishmentId, Token);

        Assert.Equal(SecurityEventTypes.LogoUploaded, saved.EventType);
        Assert.Equal(user, saved.ActorUserId);
        Assert.Equal(establishmentId.Value, saved.ResourceId);
        Assert.Equal("establishments/e/logo/1.png", loaded.LogoStorageKey);
    }

    [Fact]
    public void Staging_ANullDraft_IsRejected()
    {
        using LyriaDbContext context = _fixture.CreateContext();

        Assert.Throws<ArgumentNullException>(() =>
            new SecurityEventStager(context, _fixture.TimeProvider).Stage(null!));
    }

    private async Task<(UserId User, EstablishmentBranchId Branch)> SeedAsync()
    {
        var userId = UserId.New();
        var categoryId = EstablishmentCategoryId.New();
        var establishmentId = EstablishmentId.New();
        var branchId = EstablishmentBranchId.New();

        await using LyriaDbContext context = _fixture.CreateContext();

        context.Set<User>().Add(User.Create(
            userId, "Ana", "Prueba", $"{Guid.NewGuid():N}@email.com",
            "AQAAAAIAAYagAAAAEHashSimuladoDePruebas==", null, null, null));
        context.Set<EstablishmentCategory>().Add(
            EstablishmentCategory.Create(categoryId, $"Cat-{categoryId.Value:N}", "Desc", null, 1));
        context.Set<Establishment>().Add(Establishment.Create(
            establishmentId, categoryId, $"Est-{establishmentId.Value:N}", $"est-{establishmentId.Value:N}",
            null, null, null, null, null, null));
        context.Set<EstablishmentBranch>().Add(EstablishmentBranch.Create(
            branchId, establishmentId, $"Sede-{branchId.Value:N}", "Calle 1",
            null, null, null, "Bogota", "Cundinamarca", null, "Colombia",
            null, null, null, null, null, "America/Argentina/Buenos_Aires"));
        await context.SaveChangesAsync(Token);

        return (userId, branchId);
    }
}
