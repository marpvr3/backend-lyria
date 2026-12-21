using Lyria.Domain.Users;
using Xunit;

namespace Lyria.Domain.UnitTests.Users;

/// <summary>
/// Regla 70 de <c>domain-rules.md</c> (entrega 8.2.3): un correo modificado sin verificación NO conserva el estado
/// verificado, y solo el cambio confirmado con el código del nuevo correo lo deja verificado. Sustituye a la prueba de
/// caracterización del incumplimiento conocido de la entrega 8.1.
/// </summary>
public sealed class UserEmailChangeVerificationTests
{
    private static User ActiveVerifiedUser()
    {
        var user = User.Create(UserId.New(), "Ana", "Mora", "ana@example.com", "hash", null, null, null);
        user.MarkEmailAsVerified();
        user.ChangeStatus(UserStatus.Active);

        return user;
    }

    [Fact]
    public void ChangeEmail_ToADifferentAddress_ResetsTheVerifiedState_ItIsNotInherited()
    {
        User user = ActiveVerifiedUser();

        user.ChangeEmail("Otra@Example.com");

        Assert.Equal("otra@example.com", user.Email);
        Assert.False(user.IsEmailVerified);
    }

    [Fact]
    public void ChangeEmail_ToTheSameAddress_KeepsTheVerifiedState()
    {
        User user = ActiveVerifiedUser();

        user.ChangeEmail(" ANA@example.com ");

        Assert.Equal("ana@example.com", user.Email);
        Assert.True(user.IsEmailVerified);
    }

    [Fact]
    public void ConfirmEmailChange_SetsTheNewEmailAsVerified_AndDoesNotTouchStatusOrSecurityVersion()
    {
        User user = ActiveVerifiedUser();

        user.ConfirmEmailChange("Nuevo@Example.com");

        Assert.Equal("nuevo@example.com", user.Email);
        Assert.True(user.IsEmailVerified);
        Assert.Equal(UserStatus.Active, user.Status);
        Assert.Equal(0, user.SecurityVersion);
    }

    [Fact]
    public void ConfirmEmailChange_ToTheCurrentAddress_IsRejected()
    {
        User user = ActiveVerifiedUser();

        Assert.Throws<UserException>(() => user.ConfirmEmailChange("ANA@example.com"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("sin-arroba")]
    [InlineData("a@sin-punto")]
    public void ConfirmEmailChange_WithAnInvalidAddress_IsRejected_AndNothingChanges(string invalid)
    {
        User user = ActiveVerifiedUser();

        Assert.Throws<UserException>(() => user.ConfirmEmailChange(invalid));
        Assert.Equal("ana@example.com", user.Email);
        Assert.True(user.IsEmailVerified);
    }
}
