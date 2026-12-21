using System.Reflection;
using Lyria.Domain.Users;
using Xunit;

namespace Lyria.Domain.UnitTests.Users;

/// <summary>
/// La versión de seguridad de la cuenta empieza en 0, no tiene setter público y no se modifica desde el
/// dominio: solo el mecanismo transaccional de invalidación de sesiones la incrementa (atómicamente, en la base).
/// </summary>
public sealed class UserSecurityVersionTests
{
    private static User NewUser() =>
        User.Create(UserId.New(), "Ana", "Mora", "ana@example.com", "hash", null, null, null);

    [Fact]
    public void ANewUser_StartsAtVersionZero()
    {
        Assert.Equal(0, NewUser().SecurityVersion);
    }

    [Fact]
    public void TheVersion_HasNoPublicSetter()
    {
        PropertyInfo property = typeof(User).GetProperty(nameof(User.SecurityVersion))!;

        Assert.NotNull(property.GetMethod);
        Assert.True(property.GetMethod!.IsPublic);
        Assert.False(property.SetMethod is { IsPublic: true }, "La versión no debe poder asignarse desde fuera.");
    }

    [Fact]
    public void NoPublicMethodOfTheAggregate_CanLowerOrAssignTheVersion()
    {
        MethodInfo[] mutators = [.. typeof(User).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => method.GetParameters().Any(p => p.ParameterType == typeof(int))
                              && method.Name.Contains("Version", StringComparison.OrdinalIgnoreCase))];

        Assert.Empty(mutators);
    }

    [Fact]
    public void TheDomainTransitions_DoNotChangeTheVersion_InvalidationIsATransactionalConcern()
    {
        User user = NewUser();

        user.MarkEmailAsVerified();
        user.ChangeStatus(UserStatus.Active);
        user.ChangePasswordHash("otro-hash");
        user.ChangeStatus(UserStatus.Suspended);
        user.ChangeStatus(UserStatus.Deleted);

        Assert.Equal(0, user.SecurityVersion);
    }

    [Fact]
    public void TheDomainOnlyAllowsTheKnownTransitions_ThereIsNoReactivationFromSuspended()
    {
        User user = NewUser();
        user.ChangeStatus(UserStatus.Active);
        user.ChangeStatus(UserStatus.Suspended);

        Assert.Throws<UserException>(() => user.ChangeStatus(UserStatus.Active));
    }
}
