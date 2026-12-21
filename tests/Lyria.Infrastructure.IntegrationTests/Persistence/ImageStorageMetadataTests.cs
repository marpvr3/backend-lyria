using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Establishments.Categories;
using Lyria.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence;

public sealed class ImageStorageMetadataTests : IDisposable
{
    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // -------------------------------------------------------------- modelo

    [Fact]
    public void BranchImage_StorageKey_IsAnOptionalNonUnicodeColumn()
    {
        using LyriaDbContext context = _fixture.CreateContext();
        IProperty property = context.Model.FindEntityType(typeof(BranchImage))!
            .FindProperty(nameof(BranchImage.StorageKey))!;

        Assert.Equal("ClaveAlmacenamiento", property.GetColumnName());
        Assert.True(property.IsNullable);
        Assert.Equal(300, property.GetMaxLength());
        Assert.False(property.IsUnicode());
    }

    [Fact]
    public void BranchImage_MimeType_IsAnOptionalNonUnicodeColumn()
    {
        using LyriaDbContext context = _fixture.CreateContext();
        IProperty property = context.Model.FindEntityType(typeof(BranchImage))!
            .FindProperty(nameof(BranchImage.MimeType))!;

        Assert.Equal("TipoMime", property.GetColumnName());
        Assert.True(property.IsNullable);
        Assert.Equal(100, property.GetMaxLength());
        Assert.False(property.IsUnicode());
    }

    [Fact]
    public void Establishment_LogoStorageKey_IsAnOptionalNonUnicodeColumn()
    {
        using LyriaDbContext context = _fixture.CreateContext();
        IProperty property = context.Model.FindEntityType(typeof(Establishment))!
            .FindProperty(nameof(Establishment.LogoStorageKey))!;

        Assert.Equal("LogoClaveAlmacenamiento", property.GetColumnName());
        Assert.True(property.IsNullable);
        Assert.Equal(300, property.GetMaxLength());
        Assert.False(property.IsUnicode());
    }

    [Fact]
    public void TheIndexes_AreTheOnesThatAlreadyExisted_PlusOnlyTheUniqueStorageKey()
    {
        using LyriaDbContext context = _fixture.CreateContext();
        IEntityType entity = context.Model.FindEntityType(typeof(BranchImage))!;

        Assert.Equal(
            [
                "IX_ImagenesSede_SedeId",
                "IX_ImagenesSede_SedeId_EsActivo_Orden",
                "IX_ImagenesSede_SedeId_EsPrincipal",
                "UX_ImagenesSede_ClaveAlmacenamiento"
            ],
            entity.GetIndexes().Select(i => i.GetDatabaseName()!).Order(StringComparer.Ordinal));

        // Ningún índice único sobre la sede: un "una sola principal por sede" en la base haría fallar el
        // cambio de principal, que desmarca la anterior y marca la nueva en un único SaveChanges.
        Assert.DoesNotContain(
            entity.GetIndexes(),
            i => i.IsUnique && i.Properties.Any(p => p.Name == nameof(BranchImage.BranchId)));
    }

    [Fact]
    public void TheStorageKeyIndex_IsUnique_AndFilteredToStoredFiles()
    {
        using LyriaDbContext context = _fixture.CreateContext();
        IIndex index = context.Model.FindEntityType(typeof(BranchImage))!
            .GetIndexes().Single(i => i.GetDatabaseName() == "UX_ImagenesSede_ClaveAlmacenamiento");

        Assert.True(index.IsUnique);
        Assert.Contains("IS NOT NULL", index.GetFilter(), StringComparison.Ordinal);
    }

    // ------------------------------------------------------ datos y límites

    [Fact]
    public async Task AnImageWithoutStorageData_RoundTrips_LikeEveryRowCreatedBeforeThisChange()
    {
        EstablishmentBranchId branch = await SeedBranchAsync();
        var id = BranchImageId.New();

        await using (LyriaDbContext write = _fixture.CreateContext())
        {
            write.Set<BranchImage>().Add(BranchImage.Create(
                id, branch, "https://cdn.example.com/legado.jpg", "legado.jpg", "alt", true, 2));
            await write.SaveChangesAsync(Token);
        }

        await using LyriaDbContext read = _fixture.CreateContext();
        BranchImage loaded = await read.Set<BranchImage>().SingleAsync(i => i.Id == id, Token);

        Assert.Equal("https://cdn.example.com/legado.jpg", loaded.Url);
        Assert.Null(loaded.StorageKey);
        Assert.Null(loaded.MimeType);
        Assert.True(loaded.IsPrimary);
    }

    [Fact]
    public async Task AStoredImage_RoundTrips_WithItsKeyAndMimeType()
    {
        EstablishmentBranchId branch = await SeedBranchAsync();
        var id = BranchImageId.New();

        await using (LyriaDbContext write = _fixture.CreateContext())
        {
            write.Set<BranchImage>().Add(BranchImage.Create(
                id, branch, "https://api.test/media/branches/x/1.png", "1.png", null, false, 0,
                "branches/x/1.png", "image/png"));
            await write.SaveChangesAsync(Token);
        }

        await using LyriaDbContext read = _fixture.CreateContext();
        BranchImage loaded = await read.Set<BranchImage>().SingleAsync(i => i.Id == id, Token);

        Assert.Equal("branches/x/1.png", loaded.StorageKey);
        Assert.Equal("image/png", loaded.MimeType);
    }

    [Fact]
    public async Task ManyImagesWithoutAKey_Coexist_BecauseTheKeyIndexIgnoresNulls()
    {
        EstablishmentBranchId branch = await SeedBranchAsync();

        await using LyriaDbContext write = _fixture.CreateContext();
        for (int i = 0; i < 3; i++)
        {
            write.Set<BranchImage>().Add(BranchImage.Create(
                BranchImageId.New(), branch, $"https://cdn.example.com/{i}.jpg", $"{i}.jpg", null, false, i));
        }

        await write.SaveChangesAsync(Token);
    }

    [Fact]
    public async Task TwoImagesCannotShareAStorageKey()
    {
        EstablishmentBranchId branch = await SeedBranchAsync();

        await using LyriaDbContext write = _fixture.CreateContext();
        write.Set<BranchImage>().Add(BranchImage.Create(
            BranchImageId.New(), branch, "https://api.test/a.png", "a.png", null, false, 0, "branches/x/dup.png", "image/png"));
        write.Set<BranchImage>().Add(BranchImage.Create(
            BranchImageId.New(), branch, "https://api.test/b.png", "b.png", null, false, 1, "branches/x/dup.png", "image/png"));

        await Assert.ThrowsAsync<DbUpdateException>(() => write.SaveChangesAsync(Token));
    }

    [Fact]
    public async Task ThePrimaryImage_CanBeSwappedAndReplacedInASingleSave_WhichAUniquePrimaryIndexWouldBreak()
    {
        EstablishmentBranchId branch = await SeedBranchAsync();
        var first = BranchImageId.New();
        var second = BranchImageId.New();

        await using (LyriaDbContext seed = _fixture.CreateContext())
        {
            seed.Set<BranchImage>().Add(BranchImage.Create(first, branch, "https://x.test/1.jpg", "1.jpg", null, true, 0));
            seed.Set<BranchImage>().Add(BranchImage.Create(second, branch, "https://x.test/2.jpg", "2.jpg", null, false, 1));
            await seed.SaveChangesAsync(Token);
        }

        await using LyriaDbContext swap = _fixture.CreateContext();
        BranchImage previous = await swap.Set<BranchImage>().SingleAsync(i => i.Id == first, Token);
        BranchImage next = await swap.Set<BranchImage>().SingleAsync(i => i.Id == second, Token);

        // Se marca la nueva ANTES de desmarcar la anterior, el orden que rompería un índice único.
        next.SetAsPrimary();
        previous.UnsetPrimary();
        await swap.SaveChangesAsync(Token);

        await using LyriaDbContext read = _fixture.CreateContext();
        Assert.Equal(
            [second.Value],
            await read.Set<BranchImage>().Where(i => i.IsPrimary).Select(i => i.Id.Value).ToListAsync(Token));
    }

    [Fact]
    public async Task AnEstablishment_RoundTrips_WithAndWithoutALogoKey()
    {
        EstablishmentCategoryId category = await SeedCategoryAsync();
        var legacy = EstablishmentId.New();
        var stored = EstablishmentId.New();

        await using (LyriaDbContext write = _fixture.CreateContext())
        {
            write.Set<Establishment>().Add(Establishment.Create(
                legacy, category, "Legado", "legado", null, null, null, "https://externo.example.com/l.png", null, null));

            Establishment withFile = Establishment.Create(
                stored, category, "Propio", "propio", null, null, null, null, null, null);
            withFile.ReplaceLogo("https://api.test/media/establishments/e/logo/1.png", "establishments/e/logo/1.png");
            write.Set<Establishment>().Add(withFile);

            await write.SaveChangesAsync(Token);
        }

        await using LyriaDbContext read = _fixture.CreateContext();
        Establishment loadedLegacy = await read.Set<Establishment>().SingleAsync(e => e.Id == legacy, Token);
        Establishment loadedStored = await read.Set<Establishment>().SingleAsync(e => e.Id == stored, Token);

        Assert.Equal("https://externo.example.com/l.png", loadedLegacy.LogoUrl);
        Assert.Null(loadedLegacy.LogoStorageKey);
        Assert.Equal("establishments/e/logo/1.png", loadedStored.LogoStorageKey);
    }

    // -------------------------------------------------------------- semillas

    private async Task<EstablishmentCategoryId> SeedCategoryAsync()
    {
        var id = EstablishmentCategoryId.New();

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<EstablishmentCategory>().Add(
            EstablishmentCategory.Create(id, $"Cat-{id.Value:N}", "Desc", null, 1));
        await context.SaveChangesAsync(Token);

        return id;
    }

    private async Task<EstablishmentBranchId> SeedBranchAsync()
    {
        EstablishmentCategoryId category = await SeedCategoryAsync();
        var establishmentId = EstablishmentId.New();
        var branchId = EstablishmentBranchId.New();

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<Establishment>().Add(Establishment.Create(
            establishmentId, category, $"Est-{establishmentId.Value:N}", $"est-{establishmentId.Value:N}",
            null, null, null, null, null, null));
        context.Set<EstablishmentBranch>().Add(EstablishmentBranch.Create(
            branchId, establishmentId, $"Sede-{branchId.Value:N}", "Calle 1",
            null, null, null, "Bogota", "Cundinamarca", null, "Colombia",
            null, null, null, null, null, "America/Argentina/Buenos_Aires"));
        await context.SaveChangesAsync(Token);

        return branchId;
    }
}
