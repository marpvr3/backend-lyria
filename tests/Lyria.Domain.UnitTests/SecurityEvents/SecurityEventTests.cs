using Lyria.Domain.SecurityEvents;
using Lyria.Domain.Users;
using Xunit;

namespace Lyria.Domain.UnitTests.SecurityEvents;

public sealed class SecurityEventTests
{
    private static readonly DateTime OccurredAtUtc =
        new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Create_WithRequiredData_CreatesTheEventWithoutOptionalValues()
    {
        var id = SecurityEventId.New();

        var securityEvent = SecurityEvent.Create(
            id, OccurredAtUtc, "RoleAssigned", SecurityEventOutcome.Succeeded);

        Assert.Equal(id, securityEvent.Id);
        Assert.Equal(OccurredAtUtc, securityEvent.OccurredAtUtc);
        Assert.Equal("RoleAssigned", securityEvent.EventType);
        Assert.Equal(SecurityEventOutcome.Succeeded, securityEvent.Outcome);
        Assert.Null(securityEvent.ActorUserId);
        Assert.Null(securityEvent.DatabaseOperator);
        Assert.Null(securityEvent.ResourceType);
        Assert.Null(securityEvent.ResourceId);
        Assert.Null(securityEvent.Code);
        Assert.Null(securityEvent.Detail);
        Assert.Null(securityEvent.CorrelationId);
    }

    [Fact]
    public void Create_WithAllData_KeepsTheValues()
    {
        var actor = UserId.New();
        var resourceId = Guid.NewGuid();

        var securityEvent = SecurityEvent.Create(
            SecurityEventId.New(),
            OccurredAtUtc,
            "RoleAssigned",
            SecurityEventOutcome.Denied,
            actor,
            "operador-bd",
            "UserRole",
            resourceId,
            "admin:assign-roles",
            "Alcance insuficiente",
            "corr-1");

        Assert.Equal(actor, securityEvent.ActorUserId);
        Assert.Equal("operador-bd", securityEvent.DatabaseOperator);
        Assert.Equal("UserRole", securityEvent.ResourceType);
        Assert.Equal(resourceId, securityEvent.ResourceId);
        Assert.Equal("admin:assign-roles", securityEvent.Code);
        Assert.Equal("Alcance insuficiente", securityEvent.Detail);
        Assert.Equal("corr-1", securityEvent.CorrelationId);
    }

    [Theory]
    [InlineData(SecurityEventOutcome.Succeeded)]
    [InlineData(SecurityEventOutcome.Denied)]
    [InlineData(SecurityEventOutcome.Failed)]
    public void Create_AcceptsEveryDefinedOutcome(SecurityEventOutcome outcome)
    {
        var securityEvent = SecurityEvent.Create(
            SecurityEventId.New(), OccurredAtUtc, "Evento", outcome);

        Assert.Equal(outcome, securityEvent.Outcome);
    }

    [Fact]
    public void Create_WithUndefinedOutcome_Throws()
    {
        Assert.Throws<SecurityEventException>(() => SecurityEvent.Create(
            SecurityEventId.New(), OccurredAtUtc, "Evento", (SecurityEventOutcome)99));
    }

    [Fact]
    public void Create_WithEmptyId_Throws()
    {
        Assert.Throws<SecurityEventException>(() => SecurityEvent.Create(
            new SecurityEventId(Guid.Empty), OccurredAtUtc, "Evento", SecurityEventOutcome.Succeeded));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Create_WithoutEventType_Throws(string? eventType)
    {
        Assert.Throws<SecurityEventException>(() => SecurityEvent.Create(
            SecurityEventId.New(), OccurredAtUtc, eventType!, SecurityEventOutcome.Succeeded));
    }

    [Fact]
    public void Create_WithEmptyActor_Throws()
    {
        Assert.Throws<SecurityEventException>(() => SecurityEvent.Create(
            SecurityEventId.New(),
            OccurredAtUtc,
            "Evento",
            SecurityEventOutcome.Succeeded,
            actorUserId: new UserId(Guid.Empty)));
    }

    [Fact]
    public void Create_NormalizesBlankOptionalValuesToNull()
    {
        var securityEvent = SecurityEvent.Create(
            SecurityEventId.New(),
            OccurredAtUtc,
            " Evento ",
            SecurityEventOutcome.Succeeded,
            databaseOperator: "  ",
            resourceType: "",
            code: " ",
            detail: "   ",
            correlationId: " ");

        Assert.Equal("Evento", securityEvent.EventType);
        Assert.Null(securityEvent.DatabaseOperator);
        Assert.Null(securityEvent.ResourceType);
        Assert.Null(securityEvent.Code);
        Assert.Null(securityEvent.Detail);
        Assert.Null(securityEvent.CorrelationId);
    }

    [Fact]
    public void Create_WithEventTypeTooLong_Throws()
    {
        Assert.Throws<SecurityEventException>(() => SecurityEvent.Create(
            SecurityEventId.New(),
            OccurredAtUtc,
            new string('a', SecurityEvent.EventTypeMaxLength + 1),
            SecurityEventOutcome.Succeeded));
    }

    [Fact]
    public void Create_WithDetailTooLong_Throws()
    {
        Assert.Throws<SecurityEventException>(() => SecurityEvent.Create(
            SecurityEventId.New(),
            OccurredAtUtc,
            "Evento",
            SecurityEventOutcome.Succeeded,
            detail: new string('a', SecurityEvent.DetailMaxLength + 1)));
    }

    [Fact]
    public void Create_WithOtherFieldsTooLong_Throws()
    {
        Assert.Throws<SecurityEventException>(() => SecurityEvent.Create(
            SecurityEventId.New(),
            OccurredAtUtc,
            "Evento",
            SecurityEventOutcome.Succeeded,
            databaseOperator: new string('a', SecurityEvent.DatabaseOperatorMaxLength + 1)));

        Assert.Throws<SecurityEventException>(() => SecurityEvent.Create(
            SecurityEventId.New(),
            OccurredAtUtc,
            "Evento",
            SecurityEventOutcome.Succeeded,
            resourceType: new string('a', SecurityEvent.ResourceTypeMaxLength + 1)));

        Assert.Throws<SecurityEventException>(() => SecurityEvent.Create(
            SecurityEventId.New(),
            OccurredAtUtc,
            "Evento",
            SecurityEventOutcome.Succeeded,
            code: new string('a', SecurityEvent.CodeMaxLength + 1)));

        Assert.Throws<SecurityEventException>(() => SecurityEvent.Create(
            SecurityEventId.New(),
            OccurredAtUtc,
            "Evento",
            SecurityEventOutcome.Succeeded,
            correlationId: new string('a', SecurityEvent.CorrelationIdMaxLength + 1)));
    }

    [Fact]
    public void SecurityEvent_DeclaresOnlyTheApprovedFields_AndNoSecretFields()
    {
        // Un campo nuevo (por ejemplo una contraseña, un token o un código) obliga a revisar esta lista.
        string[] approved =
        [
            nameof(SecurityEvent.ActorUserId),
            nameof(SecurityEvent.Code),
            nameof(SecurityEvent.CorrelationId),
            nameof(SecurityEvent.DatabaseOperator),
            nameof(SecurityEvent.Detail),
            nameof(SecurityEvent.EventType),
            nameof(SecurityEvent.OccurredAtUtc),
            nameof(SecurityEvent.Outcome),
            nameof(SecurityEvent.ResourceId),
            nameof(SecurityEvent.ResourceType)
        ];

        string[] declared = [.. typeof(SecurityEvent)
            .GetProperties(System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.DeclaredOnly)
            .Select(p => p.Name)
            .Order(StringComparer.Ordinal)];

        Assert.Equal(approved.Order(StringComparer.Ordinal), declared);
    }

    [Fact]
    public void PasswordChanged_IsAControlledEventType_AndFitsInTheEventTypeColumn()
    {
        Assert.Contains(SecurityEventTypes.PasswordChanged, SecurityEventTypes.All);
        Assert.Equal(SecurityEventTypes.PasswordChanged.Length, SecurityEventTypes.PasswordChanged.Trim().Length);
        Assert.Equal(SecurityEventTypes.All.Count, SecurityEventTypes.All.Distinct(StringComparer.Ordinal).Count());

        var securityEvent = SecurityEvent.Create(
            SecurityEventId.New(), OccurredAtUtc, SecurityEventTypes.PasswordChanged, SecurityEventOutcome.Succeeded);

        Assert.Equal(SecurityEventTypes.PasswordChanged, securityEvent.EventType);
    }

    [Fact]
    public void SecurityEvent_IsAppendOnly_ExposesNoPublicMutators()
    {
        var publicSetters = typeof(SecurityEvent)
            .GetProperties()
            .Where(p => p.SetMethod is { IsPublic: true })
            .Select(p => p.Name);

        var publicInstanceMethods = typeof(SecurityEvent)
            .GetMethods(System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.Public
                | System.Reflection.BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .Select(m => m.Name);

        Assert.Empty(publicSetters);
        Assert.Empty(publicInstanceMethods);
    }
}
