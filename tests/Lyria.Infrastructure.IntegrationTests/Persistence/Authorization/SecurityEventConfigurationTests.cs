using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.Authorization;

public sealed class SecurityEventConfigurationTests : IDisposable
{
    private static readonly DateTime OccurredAtUtc =
        new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void Table_AndColumns_FollowTheApprovedStructure()
    {
        using var context = _fixture.CreateContext();

        IEntityType entityType = context.Model.FindEntityType(typeof(SecurityEvent))!;

        Assert.Equal("EventosSeguridad", entityType.GetTableName());
        Assert.Equal("PK_EventosSeguridad", entityType.FindPrimaryKey()!.GetName());

        Assert.Equal("EventoSeguridadId", Column(entityType, nameof(SecurityEvent.Id)));
        Assert.Equal("FechaEvento", Column(entityType, nameof(SecurityEvent.OccurredAtUtc)));
        Assert.Equal("TipoEvento", Column(entityType, nameof(SecurityEvent.EventType)));
        Assert.Equal("Resultado", Column(entityType, nameof(SecurityEvent.Outcome)));
        Assert.Equal("ActorUsuarioId", Column(entityType, nameof(SecurityEvent.ActorUserId)));
        Assert.Equal("OperadorBaseDatos", Column(entityType, nameof(SecurityEvent.DatabaseOperator)));
        Assert.Equal("RecursoTipo", Column(entityType, nameof(SecurityEvent.ResourceType)));
        Assert.Equal("RecursoId", Column(entityType, nameof(SecurityEvent.ResourceId)));
        Assert.Equal("Codigo", Column(entityType, nameof(SecurityEvent.Code)));
        Assert.Equal("Detalle", Column(entityType, nameof(SecurityEvent.Detail)));
        Assert.Equal("CorrelacionId", Column(entityType, nameof(SecurityEvent.CorrelationId)));
    }

    [Fact]
    public void RequiredAndOptionalColumns_AreDeclaredAsApproved()
    {
        using var context = _fixture.CreateContext();

        IEntityType entityType = context.Model.FindEntityType(typeof(SecurityEvent))!;

        Assert.False(entityType.FindProperty(nameof(SecurityEvent.OccurredAtUtc))!.IsNullable);
        Assert.False(entityType.FindProperty(nameof(SecurityEvent.EventType))!.IsNullable);
        Assert.False(entityType.FindProperty(nameof(SecurityEvent.Outcome))!.IsNullable);

        Assert.True(entityType.FindProperty(nameof(SecurityEvent.ActorUserId))!.IsNullable);
        Assert.True(entityType.FindProperty(nameof(SecurityEvent.DatabaseOperator))!.IsNullable);
        Assert.True(entityType.FindProperty(nameof(SecurityEvent.ResourceType))!.IsNullable);
        Assert.True(entityType.FindProperty(nameof(SecurityEvent.ResourceId))!.IsNullable);
        Assert.True(entityType.FindProperty(nameof(SecurityEvent.Code))!.IsNullable);
        Assert.True(entityType.FindProperty(nameof(SecurityEvent.Detail))!.IsNullable);
        Assert.True(entityType.FindProperty(nameof(SecurityEvent.CorrelationId))!.IsNullable);
    }

    [Fact]
    public void ActorForeignKey_IsOptionalAndRestrictive()
    {
        using var context = _fixture.CreateContext();

        IEntityType entityType = context.Model.FindEntityType(typeof(SecurityEvent))!;

        IForeignKey foreignKey = Assert.Single(
            entityType.GetForeignKeys(),
            fk => fk.GetConstraintName() == "FK_EventosSeguridad_Usuarios_ActorUsuarioId");

        Assert.False(foreignKey.IsRequired);
        Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior);
    }

    [Fact]
    public async Task Event_WithRequiredDataOnly_RoundTripsWithNullOptionalValues()
    {
        var id = SecurityEventId.New();

        await using (var context = _fixture.CreateContext())
        {
            context.Set<SecurityEvent>().Add(SecurityEvent.Create(
                id, OccurredAtUtc, "AdminProvisioned", SecurityEventOutcome.Succeeded));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var context = _fixture.CreateContext())
        {
            SecurityEvent stored = await context.Set<SecurityEvent>()
                .AsNoTracking()
                .SingleAsync(e => e.Id == id, TestContext.Current.CancellationToken);

            Assert.Equal(OccurredAtUtc, stored.OccurredAtUtc);
            Assert.Equal("AdminProvisioned", stored.EventType);
            Assert.Equal(SecurityEventOutcome.Succeeded, stored.Outcome);
            Assert.Null(stored.ActorUserId);
            Assert.Null(stored.DatabaseOperator);
            Assert.Null(stored.ResourceType);
            Assert.Null(stored.ResourceId);
            Assert.Null(stored.Code);
            Assert.Null(stored.Detail);
            Assert.Null(stored.CorrelationId);
        }
    }

    [Theory]
    [InlineData(SecurityEventOutcome.Succeeded)]
    [InlineData(SecurityEventOutcome.Denied)]
    [InlineData(SecurityEventOutcome.Failed)]
    public async Task Event_WithAllData_RoundTrips_AndStoresTheOutcomeAsText(
        SecurityEventOutcome outcome)
    {
        var user = User.Create(
            UserId.New(), "Ana", "Mora", $"{Guid.NewGuid():N}@example.com", "hash", null, null, null);
        var id = SecurityEventId.New();
        var resourceId = Guid.NewGuid();

        await using (var context = _fixture.CreateContext())
        {
            context.Set<User>().Add(user);
            context.Set<SecurityEvent>().Add(SecurityEvent.Create(
                id,
                OccurredAtUtc,
                "RoleAssigned",
                outcome,
                user.Id,
                "operador-bd",
                "UserRole",
                resourceId,
                "admin:assign-roles",
                "Detalle acotado",
                "corr-1"));
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (var context = _fixture.CreateContext())
        {
            SecurityEvent stored = await context.Set<SecurityEvent>()
                .AsNoTracking()
                .SingleAsync(e => e.Id == id, TestContext.Current.CancellationToken);

            Assert.Equal(outcome, stored.Outcome);
            Assert.Equal(user.Id, stored.ActorUserId);
            Assert.Equal("operador-bd", stored.DatabaseOperator);
            Assert.Equal("UserRole", stored.ResourceType);
            Assert.Equal(resourceId, stored.ResourceId);
            Assert.Equal("admin:assign-roles", stored.Code);
            Assert.Equal("Detalle acotado", stored.Detail);
            Assert.Equal("corr-1", stored.CorrelationId);

            string raw = await context.Database
                .SqlQuery<string>($"SELECT Resultado AS Value FROM EventosSeguridad")
                .SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal(outcome.ToString(), raw);
        }
    }

    [Fact]
    public async Task Event_WithAnUnknownActor_IsRejected()
    {
        await using var context = _fixture.CreateContext();
        context.Set<SecurityEvent>().Add(SecurityEvent.Create(
            SecurityEventId.New(),
            OccurredAtUtc,
            "RoleAssigned",
            SecurityEventOutcome.Denied,
            UserId.New()));

        await Assert.ThrowsAsync<DbUpdateException>(
            () => context.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ColumnLengths_MatchTheApprovedValues_AndTheDomainConstants()
    {
        using var context = _fixture.CreateContext();

        IEntityType entityType = context.Model.FindEntityType(typeof(SecurityEvent))!;

        // Valores aprobados de forma explícita: si cambian, deben cambiar dominio, mapeo y migración.
        (string Property, int Approved, int Domain)[] lengths =
        [
            (nameof(SecurityEvent.EventType), 100, SecurityEvent.EventTypeMaxLength),
            (nameof(SecurityEvent.DatabaseOperator), 128, SecurityEvent.DatabaseOperatorMaxLength),
            (nameof(SecurityEvent.ResourceType), 100, SecurityEvent.ResourceTypeMaxLength),
            (nameof(SecurityEvent.Code), 100, SecurityEvent.CodeMaxLength),
            (nameof(SecurityEvent.Detail), 1000, SecurityEvent.DetailMaxLength),
            (nameof(SecurityEvent.CorrelationId), 64, SecurityEvent.CorrelationIdMaxLength)
        ];

        foreach ((string property, int approved, int domain) in lengths)
        {
            Assert.Equal(approved, domain);
            Assert.Equal(approved, entityType.FindProperty(property)!.GetMaxLength());
        }
    }

    private static string? Column(IEntityType entityType, string propertyName) =>
        entityType.FindProperty(propertyName)!.GetColumnName();
}
