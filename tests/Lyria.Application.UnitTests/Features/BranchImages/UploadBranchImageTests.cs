using Lyria.Application.Abstractions.Security;
using Lyria.Application.Abstractions.Storage;
using Lyria.Application.Features.BranchImages.Create;
using Lyria.Application.Features.BranchImages.SetPrimary;
using Lyria.Application.Features.BranchImages.Upload;
using Lyria.Application.Features.Media;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lyria.Application.UnitTests.Features.BranchImages;

public sealed class UploadBranchImageTests
{
    private static readonly byte[] SomeBytes = [1, 2, 3, 4, 5, 6, 7, 8];

    private readonly FakeBranchImageRepository _images = new();
    private readonly FakeEstablishmentBranchRepository _branches = new();
    private readonly FakeImageStorage _storage = new();
    private readonly FakeImageInspector _inspector = new();
    private readonly FakeImageUploadPolicy _policy = new();
    private readonly FakeSecurityEventStager _events = new();
    private readonly FakeCurrentUser _currentUser = new() { UserId = UserId.New() };
    private readonly UploadBranchImageCommandHandler _handler;
    private readonly Guid _branchId = Guid.NewGuid();

    public UploadBranchImageTests()
    {
        _branches.Add(EstablishmentBranch.Create(
            new EstablishmentBranchId(_branchId), EstablishmentId.New(),
            "Sede Test", "Calle Test 123",
            null, null, null, null, null, null, null,
            null, null, null, null, null, "America/Argentina/Buenos_Aires"));

        // Por defecto, quien carga administra la sede (branches:manage-images con cobertura).
        _handler = CreateHandler(AuthorizationOutcome.Allowed);
    }

    /// <param name="manageImages">Resultado de la pregunta «¿administra esta sede?».</param>
    private UploadBranchImageCommandHandler CreateHandler(
        AuthorizationOutcome manageImages,
        AuthorizationOutcome access = AuthorizationOutcome.Allowed) =>
        new(
            _images,
            _branches,
            _storage,
            new ImageUploadValidator(_policy, _inspector),
            _policy,
            _currentUser,
            new ScriptedPermissionEvaluator(access, manageImages),
            _events,
            NullLogger<UploadBranchImageCommandHandler>.Instance);

    private UploadBranchImageCommand Command(
        byte[]? content = null,
        string? fileName = "foto.png",
        bool isPrimary = false,
        int? sortOrder = null,
        string? alt = "Fachada",
        Guid? branchId = null) =>
        new(
            branchId ?? _branchId,
            new MemoryStream(content ?? SomeBytes),
            fileName,
            alt,
            isPrimary,
            sortOrder);

    // ---------------------------------------------------------------- éxito

    [Fact]
    public async Task ValidUpload_StoresTheFile_AndRegistersTheImage_WithStorageMetadata()
    {
        var result = await _handler.Handle(Command(), CancellationToken.None);

        Assert.True(result.IsSuccess);

        BranchImage image = Assert.Single(_images.Added);
        Assert.Equal(image.Id.Value, result.Value.Id);
        Assert.Equal($"branches/{_branchId:D}/{image.Id.Value:N}.png", image.StorageKey);
        Assert.Equal("image/png", image.MimeType);
        Assert.Equal($"{FakeImageStorage.BaseUrl}/{image.StorageKey}", image.Url);
        Assert.Equal(image.Url, result.Value.Url);
        Assert.Equal("foto.png", image.FileName);
        Assert.Equal("Fachada", image.AlternativeText);
        Assert.Equal(SomeBytes, _storage.Files[image.StorageKey!]);
        Assert.Equal(1, _images.SaveChangesCallCount);
    }

    [Fact]
    public async Task TheFirstImage_BecomesPrimary_EvenIfNotRequested()
    {
        var result = await _handler.Handle(Command(isPrimary: false), CancellationToken.None);

        Assert.True(result.Value.IsPrimary);
        Assert.Equal(0, result.Value.SortOrder);
    }

    [Fact]
    public async Task ASecondImage_DoesNotStealThePrimary_AndGoesAtTheEnd()
    {
        await _handler.Handle(Command(), CancellationToken.None);
        var second = await _handler.Handle(Command(), CancellationToken.None);

        Assert.False(second.Value.IsPrimary);
        Assert.Equal(1, second.Value.SortOrder);
        Assert.Equal(1, _images.Added.Count(i => i.IsPrimary));
    }

    [Fact]
    public async Task RequestingPrimary_LeavesExactlyOnePrimary()
    {
        await _handler.Handle(Command(), CancellationToken.None);
        var second = await _handler.Handle(Command(isPrimary: true), CancellationToken.None);

        BranchImage primary = Assert.Single(_images.Added, i => i.IsPrimary);
        Assert.Equal(second.Value.Id, primary.Id.Value);
    }

    [Fact]
    public async Task AnExplicitSortOrder_IsHonored()
    {
        var result = await _handler.Handle(Command(sortOrder: 7), CancellationToken.None);

        Assert.Equal(7, result.Value.SortOrder);
    }

    [Fact]
    public async Task ThePrimaryRule_IsTheSame_ForJsonRegistrationAndFileUpload()
    {
        // La imagen principal anterior cede el puesto igual venga la nueva por URL o por archivo.
        var json = new CreateBranchImageCommandHandler(_images, _branches);

        await json.Handle(
            new CreateBranchImageCommand(_branchId, "https://cdn.example.com/a.jpg", "a.jpg", null, true, 0),
            CancellationToken.None);
        await _handler.Handle(Command(isPrimary: true), CancellationToken.None);
        await json.Handle(
            new CreateBranchImageCommand(_branchId, "https://cdn.example.com/b.jpg", "b.jpg", null, true, 5),
            CancellationToken.None);

        Assert.Equal(1, _images.Added.Count(i => i.IsPrimary));
        Assert.Equal("https://cdn.example.com/b.jpg", _images.Added.Single(i => i.IsPrimary).Url);
        Assert.Equal(3, _images.GalleryLocksTaken);
        Assert.Equal(0, _images.GalleryLocksHeld);
    }

    [Fact]
    public async Task TheGalleryLock_IsHeldWhileRegistering_AndAlwaysReleased()
    {
        await _handler.Handle(Command(), CancellationToken.None);

        Assert.Equal(1, _images.GalleryLocksTaken);
        Assert.Equal(0, _images.GalleryLocksHeld);
    }

    [Fact]
    public async Task TheClientFileName_NeverReachesTheStorageKey_AndIsSanitizedForDisplay()
    {
        var result = await _handler.Handle(
            Command(fileName: "..\\..\\windows\\system32\\<evil>.png"), CancellationToken.None);

        BranchImage image = Assert.Single(_images.Added);
        Assert.Equal("evil.png", image.FileName);
        Assert.DoesNotContain("windows", image.StorageKey!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("evil", image.StorageKey!, StringComparison.OrdinalIgnoreCase);
        Assert.True(result.IsSuccess);
    }

    // ------------------------------------------------------------ rechazos

    [Fact]
    public async Task UnknownBranch_Answers404_WithoutTouchingTheStorage()
    {
        var result = await _handler.Handle(Command(branchId: Guid.NewGuid()), CancellationToken.None);

        Assert.Equal("EstablishmentBranch.NotFound", result.Error.Code);
        Assert.Equal(0, _storage.SaveCalls);
        Assert.Equal(0, _inspector.Calls);
    }

    [Fact]
    public async Task NoFile_IsRejected_WithoutTouchingTheStorage()
    {
        var result = await _handler.Handle(
            new UploadBranchImageCommand(_branchId, null, null, null, false, null), CancellationToken.None);

        Assert.Equal("Image.FileRequired", result.Error.Code);
        Assert.Equal(0, _storage.SaveCalls);
    }

    [Fact]
    public async Task EmptyFile_IsRejected()
    {
        var result = await _handler.Handle(Command(content: []), CancellationToken.None);

        Assert.Equal("Image.FileRequired", result.Error.Code);
        Assert.Equal(0, _storage.SaveCalls);
    }

    [Fact]
    public async Task ATooLargeFile_IsRejected_BeforeInspectingOrStoringIt()
    {
        _policy.MaxFileSizeBytes = 100;

        var result = await _handler.Handle(Command(content: new byte[101]), CancellationToken.None);

        Assert.Equal("Image.TooLarge", result.Error.Code);
        Assert.Equal(Lyria.Application.Common.Errors.ErrorType.PayloadTooLarge, result.Error.Type);
        Assert.Equal(0, _inspector.Calls);
        Assert.Equal(0, _storage.SaveCalls);
    }

    [Fact]
    public async Task AFileExactlyAtTheLimit_IsAccepted()
    {
        _policy.MaxFileSizeBytes = 100;

        var result = await _handler.Handle(Command(content: new byte[100]), CancellationToken.None);

        Assert.True(result.IsSuccess);
    }

    [Theory]
    [InlineData("foto.gif")]
    [InlineData("foto.exe")]
    [InlineData("foto.php")]
    [InlineData("foto.svg")]
    [InlineData("foto")]
    [InlineData("")]
    [InlineData(null)]
    public async Task AnExtensionOutsideTheAllowedList_IsRejected(string? fileName)
    {
        var result = await _handler.Handle(Command(fileName: fileName), CancellationToken.None);

        Assert.Equal(Lyria.Application.Common.Errors.ErrorType.UnsupportedMediaType, result.Error.Type);
        Assert.Equal(0, _storage.SaveCalls);
    }

    [Fact]
    public async Task ContentThatIsNotAnAllowedImage_IsRejected_EvenWithAnImageExtension()
    {
        _inspector.Result = ImageInspection.Unrecognized;

        var result = await _handler.Handle(Command(fileName: "falsa.png"), CancellationToken.None);

        Assert.Equal("Image.UnsupportedFormat", result.Error.Code);
        Assert.Equal(0, _storage.SaveCalls);
    }

    [Fact]
    public async Task AFormatTheConfigurationDoesNotAllow_IsRejected()
    {
        _policy.AllowedFormats = new HashSet<ImageFormat> { ImageFormat.Jpeg };
        _inspector.Result = new ImageInspection(ImageInspectionStatus.Valid, ImageFormat.Png, 5, 5);

        var result = await _handler.Handle(Command(fileName: "foto.jpg"), CancellationToken.None);

        Assert.Equal("Image.UnsupportedFormat", result.Error.Code);
    }

    [Fact]
    public async Task AnExtensionThatContradictsTheRealContent_IsRejected()
    {
        _inspector.Result = new ImageInspection(ImageInspectionStatus.Valid, ImageFormat.Png, 5, 5);

        var result = await _handler.Handle(Command(fileName: "foto.jpg"), CancellationToken.None);

        Assert.Equal("Image.ExtensionMismatch", result.Error.Code);
        Assert.Equal(0, _storage.SaveCalls);
    }

    [Fact]
    public async Task ACorruptFile_IsRejected_AndNothingIsStored()
    {
        _inspector.Result = ImageInspection.Corrupted(ImageFormat.Png);

        var result = await _handler.Handle(Command(), CancellationToken.None);

        Assert.Equal("Image.Corrupted", result.Error.Code);
        Assert.Equal(0, _storage.SaveCalls);
        Assert.Empty(_images.Added);
    }

    [Fact]
    public async Task AnImageWithTooManyPixels_IsRejected()
    {
        _inspector.Result = new ImageInspection(ImageInspectionStatus.TooManyPixels, ImageFormat.Png, 9000, 9000);

        var result = await _handler.Handle(Command(), CancellationToken.None);

        Assert.Equal("Image.DimensionsNotAllowed", result.Error.Code);
        Assert.Equal(_policy.MaxImagePixels, _inspector.LastMaxPixels);
    }

    // ----------------------------------------------------- límite y bloqueo

    [Fact]
    public async Task WhenTheGalleryIsFull_Answers409_AndTheStoredFileIsRemoved()
    {
        _policy.MaxActiveImagesPerBranch = 2;

        await _handler.Handle(Command(), CancellationToken.None);
        await _handler.Handle(Command(), CancellationToken.None);
        int filesBefore = _storage.Files.Count;

        var third = await _handler.Handle(Command(), CancellationToken.None);

        Assert.Equal("BranchImage.LimitReached", third.Error.Code);
        Assert.Equal(Lyria.Application.Common.Errors.ErrorType.Conflict, third.Error.Type);
        Assert.Equal(2, _images.Added.Count);
        Assert.Equal(filesBefore, _storage.Files.Count);
        Assert.Single(_storage.Deleted);
        Assert.Equal(0, _images.GalleryLocksHeld);
    }

    [Fact]
    public async Task InactiveImages_DoNotCountTowardsTheLimit()
    {
        _policy.MaxActiveImagesPerBranch = 1;

        var first = await _handler.Handle(Command(), CancellationToken.None);
        _images.Added.Single(i => i.Id.Value == first.Value.Id).Deactivate();

        var second = await _handler.Handle(Command(), CancellationToken.None);

        Assert.True(second.IsSuccess);
    }

    [Fact]
    public async Task WhenTheGalleryIsBusy_Answers503_AndTheStoredFileIsRemoved()
    {
        _images.GalleryBusy = true;

        var result = await _handler.Handle(Command(), CancellationToken.None);

        Assert.Equal("BranchImage.GalleryBusy", result.Error.Code);
        Assert.Equal(Lyria.Application.Common.Errors.ErrorType.Unavailable, result.Error.Type);
        Assert.Empty(_images.Added);
        Assert.Empty(_storage.Files);
        Assert.Single(_storage.Deleted);
    }

    // ------------------------------------------------------------- fallos

    [Fact]
    public async Task WhenTheStorageFails_Answers503_AndNothingIsPersisted()
    {
        _storage.SaveFailure = new ImageStorageException("disco lleno");

        var result = await _handler.Handle(Command(), CancellationToken.None);

        Assert.Equal("Image.StorageUnavailable", result.Error.Code);
        Assert.Equal(Lyria.Application.Common.Errors.ErrorType.Unavailable, result.Error.Type);
        Assert.Empty(_images.Added);
        Assert.Equal(0, _images.SaveChangesCallCount);
        Assert.DoesNotContain("disco", result.Error.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WhenPersistenceFails_TheExceptionPropagates_AndTheStoredFileIsRemoved()
    {
        _images.SaveFailure = new InvalidOperationException("base de datos caída");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _handler.Handle(Command(), CancellationToken.None).AsTask());

        Assert.Empty(_storage.Files);
        Assert.Single(_storage.Deleted);
        Assert.Empty(_images.Added);
        Assert.Equal(0, _images.GalleryLocksHeld);
    }

    [Fact]
    public async Task WhenTheCleanupItselfFails_TheOriginalFailureIsStillReported()
    {
        _images.GalleryBusy = true;
        _storage.DeleteFailure = new ImageStorageException("sin permisos");

        var result = await _handler.Handle(Command(), CancellationToken.None);

        Assert.Equal("BranchImage.GalleryBusy", result.Error.Code);
    }

    [Fact]
    public async Task WhenPersistenceFailsAndCleanupFails_TheOriginalExceptionIsTheOneThatPropagates()
    {
        _images.SaveFailure = new InvalidOperationException("base de datos caída");
        _storage.DeleteFailure = new ImageStorageException("sin permisos");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _handler.Handle(Command(), CancellationToken.None).AsTask());

        Assert.Equal("base de datos caída", exception.Message);
    }

    // ----------------------------------- cualquier persona activa, sin gestionar

    [Fact]
    public async Task ARegularUser_CanUpload_ButTheImageIsNotPrimary_AndGoesToTheEnd()
    {
        UploadBranchImageCommandHandler regular = CreateHandler(AuthorizationOutcome.Denied);

        var result = await regular.Handle(Command(isPrimary: true, sortOrder: 7), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.IsPrimary);
        Assert.Equal(0, result.Value.SortOrder);
        Assert.Single(_images.Added);
    }

    [Fact]
    public async Task ARegularUser_NeverDisplacesTheCurrentPrimary()
    {
        await _handler.Handle(Command(isPrimary: true), CancellationToken.None);
        BranchImage current = Assert.Single(_images.Added);
        UploadBranchImageCommandHandler regular = CreateHandler(AuthorizationOutcome.Denied);

        await regular.Handle(Command(isPrimary: true), CancellationToken.None);
        await regular.Handle(Command(isPrimary: true, sortOrder: 0), CancellationToken.None);

        Assert.Equal(3, _images.Added.Count);
        BranchImage primary = Assert.Single(_images.Added, i => i.IsPrimary);
        Assert.Equal(current.Id, primary.Id);
    }

    [Fact]
    public async Task ARegularUser_DoesNotMakeTheFirstImagePrimary_ThatIsAManagementDecision()
    {
        UploadBranchImageCommandHandler regular = CreateHandler(AuthorizationOutcome.Denied);

        var result = await regular.Handle(Command(), CancellationToken.None);

        Assert.False(result.Value.IsPrimary);
        Assert.DoesNotContain(_images.Added, i => i.IsPrimary);
    }

    [Fact]
    public async Task ARegularUser_StillRespectsTheValidationsAndTheLimit()
    {
        UploadBranchImageCommandHandler regular = CreateHandler(AuthorizationOutcome.Denied);
        _policy.MaxActiveImagesPerBranch = 1;
        _inspector.Result = ImageInspection.Corrupted(ImageFormat.Png);

        var corrupt = await regular.Handle(Command(), CancellationToken.None);
        Assert.Equal("Image.Corrupted", corrupt.Error.Code);

        _inspector.Result = new ImageInspection(ImageInspectionStatus.Valid, ImageFormat.Png, 5, 5);
        Assert.True((await regular.Handle(Command(), CancellationToken.None)).IsSuccess);

        var full = await regular.Handle(Command(), CancellationToken.None);
        Assert.Equal("BranchImage.LimitReached", full.Error.Code);
    }

    [Fact]
    public async Task WithoutAnIdentity_TheUploadFailsClosed_WithoutTouchingTheStorage()
    {
        _currentUser.UserId = null;

        var result = await _handler.Handle(Command(), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(Lyria.Application.Common.Errors.ErrorType.Unauthorized, result.Error.Type);
        Assert.Equal(0, _storage.SaveCalls);
        Assert.Empty(_events.Staged);
    }

    // ------------------------- defensa en profundidad: el manejador no depende del Gate

    [Theory]
    [InlineData(AuthorizationOutcome.Unauthenticated, Lyria.Application.Common.Errors.ErrorType.Unauthorized)]
    [InlineData(AuthorizationOutcome.Denied, Lyria.Application.Common.Errors.ErrorType.Forbidden)]
    public async Task WhenTheBasePermissionIsNotGranted_TheHandlerFailsClosed_EvenIfTheGateWasSkipped(
        AuthorizationOutcome access, Lyria.Application.Common.Errors.ErrorType expected)
    {
        UploadBranchImageCommandHandler handler = CreateHandler(AuthorizationOutcome.Allowed, access);

        var result = await handler.Handle(Command(), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal(expected, result.Error.Type);
        Assert.Equal(0, _storage.SaveCalls);
        Assert.Empty(_images.Added);
        Assert.Empty(_events.Staged);
    }

    [Fact]
    public async Task TheHandler_AsksForTheBasePermission_AndOnlyThenForTheBranchManagement()
    {
        var evaluator = new ScriptedPermissionEvaluator(AuthorizationOutcome.Allowed, AuthorizationOutcome.Denied);
        var handler = new UploadBranchImageCommandHandler(
            _images, _branches, _storage, new ImageUploadValidator(_policy, _inspector), _policy,
            _currentUser, evaluator, _events, NullLogger<UploadBranchImageCommandHandler>.Instance);

        await handler.Handle(Command(), CancellationToken.None);

        Assert.Equal(["media:upload-images"], evaluator.AccessChecks);
        AccessRequirement management = Assert.Single(evaluator.Requirements);
        Assert.Equal("branches:manage-images", management.PermissionCode);
        Assert.Equal(AuthorizationTargetKind.Branch, management.Target.Kind);
        Assert.Equal(_branchId, management.Target.BranchId!.Value.Value);
    }

    // ---------------------------------------------- quién cargó cada imagen

    [Fact]
    public async Task EachUpload_IsStagedWithTheUserWhoMadeIt_AndTheImage()
    {
        UserId actor = _currentUser.UserId!.Value;

        var result = await _handler.Handle(Command(), CancellationToken.None);

        var staged = Assert.Single(_events.Staged);
        Assert.Equal(SecurityEventTypes.ImageUploaded, staged.EventType);
        Assert.Equal(SecurityEventOutcome.Succeeded, staged.Outcome);
        Assert.Equal(actor, staged.ActorUserId);
        Assert.Equal("BranchImage", staged.ResourceType);
        Assert.Equal(result.Value.Id, staged.ResourceId);
        Assert.Contains($"branch={_branchId:D}", staged.Detail, StringComparison.Ordinal);
        Assert.Contains("format=png", staged.Detail, StringComparison.Ordinal);
        Assert.Contains($"bytes={SomeBytes.Length}", staged.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRecord_IsAlsoWrittenForARegularUser()
    {
        UploadBranchImageCommandHandler regular = CreateHandler(AuthorizationOutcome.Denied);

        await regular.Handle(Command(), CancellationToken.None);

        Assert.Equal(_currentUser.UserId, Assert.Single(_events.Staged).ActorUserId);
    }

    [Fact]
    public async Task TheRecord_IsPrepared_BeforeTheSave_SoBothPersistInTheSameTransaction()
    {
        var journal = new List<string>();
        _events.Journal = journal;
        _images.OnSave = () => journal.Add("save");

        await _handler.Handle(Command(), CancellationToken.None);

        Assert.Equal(["stage", "save"], journal);
    }

    [Fact]
    public async Task TheRecord_ContainsNoFileNameNoContentAndNoPath()
    {
        await _handler.Handle(Command(fileName: "secreto-personal.png"), CancellationToken.None);

        var staged = Assert.Single(_events.Staged);
        string everything = string.Join('|', staged.Detail, staged.Code, staged.ResourceType);
        Assert.DoesNotContain("secreto", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("\\", everything, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARejectedUpload_LeavesNoRecord()
    {
        _inspector.Result = ImageInspection.Corrupted(ImageFormat.Png);
        await _handler.Handle(Command(), CancellationToken.None);

        _inspector.Result = new ImageInspection(ImageInspectionStatus.Valid, ImageFormat.Png, 5, 5);
        _images.GalleryBusy = true;
        await _handler.Handle(Command(), CancellationToken.None);

        _images.GalleryBusy = false;
        await _handler.Handle(Command(branchId: Guid.NewGuid()), CancellationToken.None);

        Assert.Empty(_events.Staged);
    }

    // ------------------------------------------------- bloqueo en SetPrimary

    [Fact]
    public async Task SetPrimary_TakesTheSameGalleryLock_AndReportsBusy()
    {
        var uploaded = await _handler.Handle(Command(), CancellationToken.None);
        var setPrimary = new SetBranchImagePrimaryCommandHandler(_images, _branches);
        _images.GalleryBusy = true;

        var result = await setPrimary.Handle(
            new SetBranchImagePrimaryCommand(_branchId, uploaded.Value.Id), CancellationToken.None);

        Assert.Equal("BranchImage.GalleryBusy", result.Error.Code);
    }
}
