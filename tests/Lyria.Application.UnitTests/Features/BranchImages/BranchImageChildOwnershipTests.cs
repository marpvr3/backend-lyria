using Lyria.Application.Features.BranchImages.Reorder;
using Lyria.Application.Features.BranchImages.SetPrimary;
using Lyria.Application.Features.BranchImages.UpdateMetadata;
using Lyria.Application.Features.BranchImages.UpdateStatus;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Xunit;

namespace Lyria.Application.UnitTests.Features.BranchImages;

/// <summary>
/// Un recurso hijo indicado en la ruta no se acepta solo porque el cliente lo relacione con una sede:
/// el manejador comprueba que la imagen pertenece realmente a esa sede, y si no, no modifica nada.
/// La autorización de la sede de la ruta (otra capa) no sustituye esta comprobación.
/// </summary>
public sealed class BranchImageChildOwnershipTests
{
    private readonly FakeBranchImageRepository _images = new();
    private readonly FakeEstablishmentBranchRepository _branches = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private EstablishmentBranchId SeedBranch()
    {
        var id = EstablishmentBranchId.New();
        _branches.Seed(EstablishmentBranch.Create(
            id, EstablishmentId.New(), "Sede", "Calle 1",
            null, null, null, null, null, null, null, null, null, null, null, null, "America/Argentina/Buenos_Aires"));

        return id;
    }

    private BranchImage SeedImage(EstablishmentBranchId branchId, bool primary = false, int sort = 0)
    {
        var image = BranchImage.Create(
            BranchImageId.New(), branchId, "https://cdn.example.com/a.jpg", "a.jpg", null, primary, sort);
        _images.Seed(image);

        return image;
    }

    [Fact]
    public async Task SetPrimary_WithAnImageOfAnotherBranch_IsRejected_AndNothingChanges()
    {
        EstablishmentBranchId own = SeedBranch();
        EstablishmentBranchId other = SeedBranch();
        BranchImage foreign = SeedImage(other);

        var result = await new SetBranchImagePrimaryCommandHandler(_images, _branches)
            .Handle(new SetBranchImagePrimaryCommand(own.Value, foreign.Id.Value), Token);

        Assert.True(result.IsFailure);
        Assert.False(foreign.IsPrimary);
    }

    [Fact]
    public async Task UpdateMetadata_WithAnImageOfAnotherBranch_IsRejected_AndNothingChanges()
    {
        EstablishmentBranchId own = SeedBranch();
        EstablishmentBranchId other = SeedBranch();
        BranchImage foreign = SeedImage(other);

        var result = await new UpdateBranchImageMetadataCommandHandler(_images, _branches).Handle(
            new UpdateBranchImageMetadataCommand(own.Value, foreign.Id.Value, "https://cdn.example.com/x.jpg", "x.jpg", "texto", 9),
            Token);

        Assert.True(result.IsFailure);
        Assert.Equal("a.jpg", foreign.FileName);
        Assert.Equal(0, foreign.SortOrder);
    }

    [Fact]
    public async Task UpdateStatus_WithAnImageOfAnotherBranch_IsRejected_AndNothingChanges()
    {
        EstablishmentBranchId own = SeedBranch();
        EstablishmentBranchId other = SeedBranch();
        BranchImage foreign = SeedImage(other);

        var result = await new UpdateBranchImageStatusCommandHandler(_images, _branches)
            .Handle(new UpdateBranchImageStatusCommand(own.Value, foreign.Id.Value, false), Token);

        Assert.True(result.IsFailure);
        Assert.True(foreign.IsActive);
    }

    [Fact]
    public async Task Reorder_WithAnImageOfAnotherBranch_IsRejected_AndNoImageIsReordered()
    {
        EstablishmentBranchId own = SeedBranch();
        EstablishmentBranchId other = SeedBranch();
        BranchImage mine = SeedImage(own, sort: 0);
        BranchImage foreign = SeedImage(other, sort: 0);

        var result = await new ReorderBranchImagesCommandHandler(_images, _branches).Handle(
            new ReorderBranchImagesCommand(
                own.Value,
                [new ImageOrderItem(mine.Id.Value, 5), new ImageOrderItem(foreign.Id.Value, 6)]),
            Token);

        Assert.True(result.IsFailure);
        Assert.Equal(0, mine.SortOrder);
        Assert.Equal(0, foreign.SortOrder);
    }

    [Fact]
    public async Task AnImageOfTheSameBranch_IsAccepted()
    {
        EstablishmentBranchId own = SeedBranch();
        BranchImage mine = SeedImage(own);

        var result = await new UpdateBranchImageStatusCommandHandler(_images, _branches)
            .Handle(new UpdateBranchImageStatusCommand(own.Value, mine.Id.Value, false), Token);

        Assert.True(result.IsSuccess);
        Assert.False(mine.IsActive);
    }
}
