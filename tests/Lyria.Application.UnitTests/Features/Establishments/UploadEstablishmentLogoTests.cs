using Lyria.Application.Abstractions.Security;
using Lyria.Application.Abstractions.Storage;
using Lyria.Application.Features.Establishments.UploadLogo;
using Lyria.Application.Features.Media;
using Lyria.Application.UnitTests.Fakes;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Categories;
using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Lyria.Application.UnitTests.Features.Establishments;

public sealed class UploadEstablishmentLogoTests
{
    private static readonly byte[] SomeBytes = [1, 2, 3, 4, 5, 6, 7, 8];

    private readonly FakeEstablishmentRepository _repository = new();
    private readonly FakeImageStorage _storage = new();
    private readonly FakeImageInspector _inspector = new();
    private readonly FakeImageUploadPolicy _policy = new();
    private readonly FakeSecurityEventStager _events = new();
    private readonly FakeCurrentUser _currentUser = new() { UserId = UserId.New() };
    private readonly UploadEstablishmentLogoCommandHandler _handler;
    private readonly Establishment _establishment;

    public UploadEstablishmentLogoTests()
    {
        _establishment = Establishment.Create(
            EstablishmentId.New(), EstablishmentCategoryId.New(),
            "Let It V", "let-it-v", null, null, null,
            "https://externo.example.com/logo-viejo.png", null, null);
        _repository.Seed(_establishment);

        _handler = new UploadEstablishmentLogoCommandHandler(
            _repository,
            _storage,
            new ImageUploadValidator(_policy, _inspector),
            _currentUser,
            Evaluator(AuthorizationOutcome.Allowed),
            _events,
            NullLogger<UploadEstablishmentLogoCommandHandler>.Instance);
    }

    /// <summary>Evaluador cuyo permiso base de carga responde con el resultado indicado.</summary>
    private static ScriptedPermissionEvaluator Evaluator(AuthorizationOutcome access) =>
        new(access, AuthorizationOutcome.Denied);

    private UploadEstablishmentLogoCommand Command(string? fileName = "logo.png", Guid? id = null) =>
        new(id ?? _establishment.Id.Value, new MemoryStream(SomeBytes), fileName);

    [Fact]
    public async Task ValidLogo_ReplacesTheUrl_AndRemembersTheStorageKey()
    {
        var result = await _handler.Handle(Command(), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(_establishment.LogoUrl, result.Value.LogoUrl);
        Assert.StartsWith($"{FakeImageStorage.BaseUrl}/establishments/{_establishment.Id.Value:D}/logo/", _establishment.LogoUrl);
        Assert.EndsWith(".png", _establishment.LogoUrl);
        Assert.StartsWith($"establishments/{_establishment.Id.Value:D}/logo/", _establishment.LogoStorageKey);
        Assert.Equal(1, _repository.SaveChangesCallCount);
        Assert.Single(_storage.Files);
    }

    [Fact]
    public async Task ReplacingTheLogoTwice_UsesANewName_AndDoesNotOverwriteTheFirstFile()
    {
        await _handler.Handle(Command(), CancellationToken.None);
        string? firstKey = _establishment.LogoStorageKey;

        await _handler.Handle(Command(), CancellationToken.None);

        Assert.NotEqual(firstKey, _establishment.LogoStorageKey);
        Assert.Equal(2, _storage.Files.Count);
        Assert.Empty(_storage.Deleted);
    }

    [Fact]
    public async Task UnknownEstablishment_Answers404_WithoutTouchingTheStorage()
    {
        var result = await _handler.Handle(Command(id: Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(Lyria.Application.Common.Errors.ErrorType.NotFound, result.Error.Type);
        Assert.Equal(0, _storage.SaveCalls);
    }

    [Fact]
    public async Task NoFile_IsRejected()
    {
        var result = await _handler.Handle(
            new UploadEstablishmentLogoCommand(_establishment.Id.Value, null, null), CancellationToken.None);

        Assert.Equal("Image.FileRequired", result.Error.Code);
    }

    [Fact]
    public async Task ANotAllowedFile_IsRejected_AndTheCurrentLogoIsKept()
    {
        _inspector.Result = ImageInspection.Unrecognized;

        var result = await _handler.Handle(Command(), CancellationToken.None);

        Assert.Equal("Image.UnsupportedFormat", result.Error.Code);
        Assert.Equal("https://externo.example.com/logo-viejo.png", _establishment.LogoUrl);
        Assert.Equal(0, _storage.SaveCalls);
        Assert.Equal(0, _repository.SaveChangesCallCount);
    }

    [Fact]
    public async Task ACorruptFile_IsRejected_AndTheCurrentLogoIsKept()
    {
        _inspector.Result = ImageInspection.Corrupted(ImageFormat.Png);

        var result = await _handler.Handle(Command(), CancellationToken.None);

        Assert.Equal("Image.Corrupted", result.Error.Code);
        Assert.Equal("https://externo.example.com/logo-viejo.png", _establishment.LogoUrl);
    }

    [Fact]
    public async Task WhenTheStorageFails_Answers503_AndTheLogoIsNotChanged()
    {
        _storage.SaveFailure = new ImageStorageException("sin espacio");

        var result = await _handler.Handle(Command(), CancellationToken.None);

        Assert.Equal("Image.StorageUnavailable", result.Error.Code);
        Assert.Equal("https://externo.example.com/logo-viejo.png", _establishment.LogoUrl);
        Assert.Equal(0, _repository.SaveChangesCallCount);
    }

    [Fact]
    public async Task WhenPersistenceFails_TheStoredFileIsRemoved()
    {
        var failing = new FailingEstablishmentRepository(_establishment);
        var handler = new UploadEstablishmentLogoCommandHandler(
            failing,
            _storage,
            new ImageUploadValidator(_policy, _inspector),
            _currentUser,
            Evaluator(AuthorizationOutcome.Allowed),
            _events,
            NullLogger<UploadEstablishmentLogoCommandHandler>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.Handle(Command(), CancellationToken.None).AsTask());

        Assert.Empty(_storage.Files);
        Assert.Single(_storage.Deleted);
    }

    // ---------------------------------------------- quién cargó cada logotipo

    [Fact]
    public async Task EachLogoReplacement_IsStagedWithTheUserWhoMadeIt()
    {
        UserId actor = _currentUser.UserId!.Value;

        await _handler.Handle(Command(), CancellationToken.None);

        var staged = Assert.Single(_events.Staged);
        Assert.Equal(SecurityEventTypes.LogoUploaded, staged.EventType);
        Assert.Equal(SecurityEventOutcome.Succeeded, staged.Outcome);
        Assert.Equal(actor, staged.ActorUserId);
        Assert.Equal("Establishment", staged.ResourceType);
        Assert.Equal(_establishment.Id.Value, staged.ResourceId);
        Assert.Contains("format=png", staged.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain("logo.png", staged.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheRecord_IsPrepared_BeforeTheSave_SoBothPersistInTheSameTransaction()
    {
        var journal = new List<string>();
        _events.Journal = journal;
        _repository.OnSave = () => journal.Add("save");

        await _handler.Handle(Command(), CancellationToken.None);

        Assert.Equal(["stage", "save"], journal);
    }

    [Fact]
    public async Task ARejectedLogo_LeavesNoRecord()
    {
        _inspector.Result = ImageInspection.Corrupted(ImageFormat.Png);
        await _handler.Handle(Command(), CancellationToken.None);

        _inspector.Result = new ImageInspection(ImageInspectionStatus.Valid, ImageFormat.Png, 5, 5);
        await _handler.Handle(Command(id: Guid.NewGuid()), CancellationToken.None);

        _storage.SaveFailure = new ImageStorageException("sin espacio");
        await _handler.Handle(Command(), CancellationToken.None);

        Assert.Empty(_events.Staged);
    }

    [Theory]
    [InlineData(AuthorizationOutcome.Unauthenticated, Lyria.Application.Common.Errors.ErrorType.Unauthorized)]
    [InlineData(AuthorizationOutcome.Denied, Lyria.Application.Common.Errors.ErrorType.Forbidden)]
    public async Task WhenTheBasePermissionIsNotGranted_TheHandlerFailsClosed_EvenIfTheGateWasSkipped(
        AuthorizationOutcome access, Lyria.Application.Common.Errors.ErrorType expected)
    {
        var handler = new UploadEstablishmentLogoCommandHandler(
            _repository,
            _storage,
            new ImageUploadValidator(_policy, _inspector),
            _currentUser,
            Evaluator(access),
            _events,
            NullLogger<UploadEstablishmentLogoCommandHandler>.Instance);

        var result = await handler.Handle(Command(), CancellationToken.None);

        Assert.Equal(expected, result.Error.Type);
        Assert.Equal(0, _storage.SaveCalls);
        Assert.Empty(_events.Staged);
        Assert.Equal("https://externo.example.com/logo-viejo.png", _establishment.LogoUrl);
    }

    [Fact]
    public async Task WithoutAnIdentity_TheLogoUploadFailsClosed()
    {
        _currentUser.UserId = null;

        var result = await _handler.Handle(Command(), CancellationToken.None);

        Assert.Equal(Lyria.Application.Common.Errors.ErrorType.Unauthorized, result.Error.Type);
        Assert.Equal(0, _storage.SaveCalls);
        Assert.Empty(_events.Staged);
        Assert.Equal("https://externo.example.com/logo-viejo.png", _establishment.LogoUrl);
    }

    [Fact]
    public async Task ReplacingTheLogoByJson_ClearsTheStorageKey_OnlyWhenTheUrlChanges()
    {
        await _handler.Handle(Command(), CancellationToken.None);
        string uploadedUrl = _establishment.LogoUrl!;

        // Reenviar el mismo logo (por ejemplo, el PUT completo sin cambios) conserva la clave.
        _establishment.UpdateDetails("Let It V", "let-it-v", null, null, null, uploadedUrl, null, null);
        Assert.NotNull(_establishment.LogoStorageKey);

        // Fijar una URL externa la descarta: el archivo propio ya no es el logo.
        _establishment.UpdateDetails("Let It V", "let-it-v", null, null, null, "https://otro.example.com/x.png", null, null);
        Assert.Null(_establishment.LogoStorageKey);
    }

    private sealed class FailingEstablishmentRepository(Establishment establishment)
        : Lyria.Application.Abstractions.Persistence.IEstablishmentRepository
    {
        public Task<Establishment?> GetByIdAsync(EstablishmentId id, CancellationToken cancellationToken) =>
            Task.FromResult<Establishment?>(establishment);

        public Task<bool> ExistsBySlugAsync(
            string normalizedSlug, EstablishmentId? excludingId, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task AddAsync(Establishment value, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task SaveChangesAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("base de datos caída");
    }
}
