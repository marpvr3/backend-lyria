using Lyria.Domain.Establishments.Branches;
using Xunit;

namespace Lyria.Domain.UnitTests.Establishments.Branches;

public sealed class BranchImageStorageTests
{
    private static BranchImage Create(
        string url = "https://cdn.example.com/a.jpg",
        string? storageKey = null,
        string? mimeType = null) =>
        BranchImage.Create(
            BranchImageId.New(), EstablishmentBranchId.New(),
            url, "a.jpg", null, false, 0, storageKey, mimeType);

    [Fact]
    public void AnExternalUrl_HasNoStorageKeyAndNoMimeType()
    {
        BranchImage image = Create();

        Assert.Null(image.StorageKey);
        Assert.Null(image.MimeType);
    }

    [Fact]
    public void ALegacyCall_WithoutStorageData_StillWorks()
    {
        BranchImage image = BranchImage.Create(
            BranchImageId.New(), EstablishmentBranchId.New(),
            "https://cdn.example.com/a.jpg", "a.jpg", "alt", true, 3);

        Assert.Null(image.StorageKey);
        Assert.True(image.IsPrimary);
    }

    [Theory]
    [InlineData("image/jpeg")]
    [InlineData("image/png")]
    [InlineData("image/webp")]
    public void AStoredFile_KeepsItsKeyAndMimeType(string mime)
    {
        BranchImage image = Create(storageKey: "branches/abc/0123.png", mimeType: mime);

        Assert.Equal("branches/abc/0123.png", image.StorageKey);
        Assert.Equal(mime, image.MimeType);
    }

    [Theory]
    [InlineData("image/gif")]
    [InlineData("image/svg+xml")]
    [InlineData("text/html")]
    [InlineData("IMAGE/PNG")]
    [InlineData("")]
    public void AMimeTypeOutsideTheAllowedList_IsRejected(string mime)
    {
        Assert.Throws<EstablishmentBranchException>(() =>
            Create(storageKey: "branches/abc/0123.png", mimeType: mime));
    }

    [Fact]
    public void TheKeyAndTheMimeType_GoTogether()
    {
        Assert.Throws<EstablishmentBranchException>(() => Create(storageKey: "branches/abc/0123.png"));
        Assert.Throws<EstablishmentBranchException>(() => Create(mimeType: "image/png"));
    }

    [Theory]
    [InlineData("../secreto.png")]
    [InlineData("branches/../../secreto.png")]
    [InlineData("/absoluta.png")]
    [InlineData("branches\\abc.png")]
    [InlineData("branches//abc.png")]
    [InlineData(".oculto/abc.png")]
    [InlineData("branches/a b.png")]
    [InlineData("branches/a:b.png")]
    [InlineData("")]
    [InlineData("   ")]
    public void AStorageKeyThatCouldEscapeTheStorage_IsRejected(string key)
    {
        Assert.Throws<EstablishmentBranchException>(() => Create(storageKey: key, mimeType: "image/png"));
    }

    [Fact]
    public void AStorageKeyLongerThanTheColumn_IsRejected()
    {
        string key = "branches/" + new string('a', BranchImage.StorageKeyMaxLength) + ".png";

        Assert.Throws<EstablishmentBranchException>(() => Create(storageKey: key, mimeType: "image/png"));
    }

    [Fact]
    public void ChangingTheUrl_DropsTheStorageKey_BecauseTheFileIsNoLongerTheImage()
    {
        BranchImage image = Create("https://api.test/media/branches/abc/0123.png", "branches/abc/0123.png", "image/png");

        image.UpdateMetadata("https://cdn.example.com/otra.jpg", "otra.jpg", null, 0);

        Assert.Null(image.StorageKey);
        Assert.Null(image.MimeType);
    }

    [Fact]
    public void KeepingTheUrl_KeepsTheStorageKey()
    {
        const string url = "https://api.test/media/branches/abc/0123.png";
        BranchImage image = Create(url, "branches/abc/0123.png", "image/png");

        image.UpdateMetadata(url, "nuevo-nombre.png", "texto", 4);

        Assert.Equal("branches/abc/0123.png", image.StorageKey);
        Assert.Equal("image/png", image.MimeType);
        Assert.Equal(4, image.SortOrder);
    }

    [Fact]
    public void ValidateStorageKey_AcceptsTheKeysTheServerGenerates()
    {
        BranchImage.ValidateStorageKey($"branches/{Guid.NewGuid():D}/{Guid.NewGuid():N}.webp");
        BranchImage.ValidateStorageKey($"establishments/{Guid.NewGuid():D}/logo/{Guid.NewGuid():N}.jpg");
    }
}
