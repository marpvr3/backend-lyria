using Lyria.Application.Features.UserRestrictions;
using Lyria.Domain.Restrictions;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRestrictions;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.ReadServices;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.UserRestrictions;

public sealed class CurrentUserRestrictionReadServiceTests : IDisposable
{
    private static readonly DateTime CreatedAtUtc =
        new(2026, 8, 2, 5, 0, 0, DateTimeKind.Utc);

    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private async Task<UserId> SeedUserAsync(
        string name = "Juan",
        string lastName = "Garcia",
        UserStatus status = UserStatus.Active)
    {
        var user = User.Create(
            UserId.New(), name, lastName, $"{Guid.NewGuid():N}@example.com",
            "hashed_pw", null, null, null);

        // Activar una cuenta exige confirmar el correo; los demás estados parten de Active.
        if (status != UserStatus.Unverified)
        {
            user.MarkEmailAsVerified();
            user.ChangeStatus(UserStatus.Active);
        }

        if (status is UserStatus.Suspended or UserStatus.Deleted)
        {
            user.ChangeStatus(UserStatus.Suspended);
        }

        if (status == UserStatus.Deleted)
        {
            user.ChangeStatus(UserStatus.Deleted);
        }

        await using var context = _fixture.CreateContext();
        context.Set<User>().Add(user);
        await context.SaveChangesAsync(CancellationToken.None);

        return user.Id;
    }

    private async Task<RestrictionId> SeedRestrictionAsync(string name)
    {
        var restriction = Restriction.Create(RestrictionId.New(), name, null);

        await using var context = _fixture.CreateContext();
        context.Set<Restriction>().Add(restriction);
        await context.SaveChangesAsync(CancellationToken.None);

        return restriction.Id;
    }

    private async Task AssociateAsync(UserId userId, RestrictionId restrictionId)
    {
        await using var context = _fixture.CreateContext();
        context.Set<UserRestriction>().Add(UserRestriction.Create(
            userId, restrictionId, UserRestrictionImportanceLevels.High, CreatedAtUtc));
        await context.SaveChangesAsync(CancellationToken.None);
    }

    private async Task<IReadOnlyList<CurrentUserRestrictionResponse>> ListAsync(UserId userId)
    {
        await using var context = _fixture.CreateContext();
        var readService = new UserRestrictionReadService(context);

        return await readService.ListByActiveUserAsync(userId, CancellationToken.None);
    }

    [Fact]
    public async Task ListByActiveUserAsync_ReturnsTheSingleRestriction_WithFullName()
    {
        UserId userId = await SeedUserAsync("Juan", "Garcia");
        RestrictionId restrictionId = await SeedRestrictionAsync("Sin TACC");
        await AssociateAsync(userId, restrictionId);

        IReadOnlyList<CurrentUserRestrictionResponse> result = await ListAsync(userId);

        CurrentUserRestrictionResponse item = Assert.Single(result);
        Assert.Equal("Juan Garcia", item.Name);
        Assert.Equal("Sin TACC", item.RestrictionName);
        Assert.Equal(restrictionId.Value, item.RestrictionId);
    }

    [Fact]
    public async Task ListByActiveUserAsync_ReturnsEveryRestrictionOfTheUser()
    {
        UserId userId = await SeedUserAsync();
        RestrictionId first = await SeedRestrictionAsync("Sin TACC");
        RestrictionId second = await SeedRestrictionAsync("Vegano");
        await AssociateAsync(userId, first);
        await AssociateAsync(userId, second);

        IReadOnlyList<CurrentUserRestrictionResponse> result = await ListAsync(userId);

        Assert.Equal(2, result.Count);
        Assert.Contains(result, r => r.RestrictionId == first.Value);
        Assert.Contains(result, r => r.RestrictionId == second.Value);
    }

    [Fact]
    public async Task ListByActiveUserAsync_ReturnsEmpty_WhenTheUserHasNoRestrictions()
    {
        UserId userId = await SeedUserAsync();

        Assert.Empty(await ListAsync(userId));
    }

    [Theory]
    [InlineData(UserStatus.Unverified)]
    [InlineData(UserStatus.Suspended)]
    [InlineData(UserStatus.Deleted)]
    public async Task ListByActiveUserAsync_ReturnsEmpty_WhenTheUserIsNotActive(UserStatus status)
    {
        UserId userId = await SeedUserAsync(status: status);
        RestrictionId restrictionId = await SeedRestrictionAsync("Sin TACC");
        await AssociateAsync(userId, restrictionId);

        Assert.Empty(await ListAsync(userId));
    }

    [Fact]
    public async Task ListByActiveUserAsync_ReturnsEmpty_WhenTheUserDoesNotExist()
    {
        RestrictionId restrictionId = await SeedRestrictionAsync("Sin TACC");
        UserId other = await SeedUserAsync();
        await AssociateAsync(other, restrictionId);

        Assert.Empty(await ListAsync(UserId.New()));
    }

    [Fact]
    public async Task ListByActiveUserAsync_DoesNotReturnTheRestrictionsOfOtherUsers()
    {
        UserId mine = await SeedUserAsync("Ana", "Mora");
        UserId theirs = await SeedUserAsync("Luis", "Rey");
        RestrictionId own = await SeedRestrictionAsync("Sin TACC");
        RestrictionId foreign = await SeedRestrictionAsync("Vegano");
        await AssociateAsync(mine, own);
        await AssociateAsync(theirs, foreign);

        IReadOnlyList<CurrentUserRestrictionResponse> result = await ListAsync(mine);

        CurrentUserRestrictionResponse item = Assert.Single(result);
        Assert.Equal("Sin TACC", item.RestrictionName);
        Assert.Equal("Ana Mora", item.Name);
    }

    /// <summary>
    /// La clave primaria compuesta de UsuarioRestricciones impide asociaciones duplicadas, de
    /// modo que el modelo no puede almacenar el caso que Distinct protege. Se comprueba que
    /// el motor lo rechaza; que Distinct viaja en el SQL lo verifica la prueba siguiente.
    /// </summary>
    [Fact]
    public async Task TheModel_DoesNotAllowDuplicateAssociations()
    {
        UserId userId = await SeedUserAsync();
        RestrictionId restrictionId = await SeedRestrictionAsync("Sin TACC");
        await AssociateAsync(userId, restrictionId);

        await Assert.ThrowsAsync<DbUpdateException>(
            () => AssociateAsync(userId, restrictionId));
    }

    [Fact]
    public async Task CurrentUserRestrictionsQuery_TranslatesFiltersAndDistinctToSqlServer()
    {
        // ToQueryString genera el SQL sin abrir ninguna conexión.
        DbContextOptions<LyriaDbContext> options = new DbContextOptionsBuilder<LyriaDbContext>()
            .UseSqlServer("Server=sin-base-de-datos.invalid;Database=Aislada")
            .Options;

        await using var context = new LyriaDbContext(options, TimeProvider.System);
        var readService = new UserRestrictionReadService(context);

        string sql = readService.CurrentUserRestrictionsQuery(UserId.New()).ToQueryString();

        Assert.Contains("SELECT DISTINCT", sql, StringComparison.Ordinal);
        Assert.Contains("[Usuarios]", sql, StringComparison.Ordinal);
        Assert.Contains("[UsuarioRestricciones]", sql, StringComparison.Ordinal);
        Assert.Contains("[Restricciones]", sql, StringComparison.Ordinal);
        Assert.Contains("[UsuarioId] = @", sql, StringComparison.Ordinal);
        Assert.Contains("[Estado] = 'Active'", sql, StringComparison.Ordinal);

        TestContext.Current.SendDiagnosticMessage(sql);
    }
}
