using System.Text.RegularExpressions;
using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Features.Users.ChangeOwnEmail;
using Lyria.Domain.Users;
using Lyria.Domain.Users.EmailChanges;
using Lyria.Infrastructure.Persistence;
using Lyria.Infrastructure.Persistence.Administration;
using Lyria.Infrastructure.Persistence.Repositories;
using Lyria.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.RefreshTokens;

/// <summary>
/// Revisión de seguridad del cambio de correo (cierre de la entrega 8.2.3) con los componentes REALES: separación de
/// propósito del código (mismo secreto HMAC que la verificación de correo), generación aleatoria y restricciones del
/// esquema que respaldan las invariantes. SQLite hace cumplir los CHECK, la FK y el índice único filtrado del modelo, pero
/// no demuestra el aislamiento ni los bloqueos de SQL Server.
/// </summary>
public sealed class EmailChangeSecurityReviewTests : IDisposable
{
    private const string Secret = "secreto-de-pruebas-con-al-menos-treinta-y-dos-caracteres";
    private const string Code = "482731";

    private readonly SqliteFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static EmailVerificationCodeHasher CreateHasher(string secret = Secret) =>
        new(Options.Create(new EmailVerificationOptions { CodeSecret = secret }));

    private async Task<UserId> SeedActiveUserAsync()
    {
        var user = User.Create(UserId.New(), "Ana", "Mora", $"{Guid.NewGuid():N}@example.com", "hash", null, null, null);
        user.MarkEmailAsVerified();
        user.ChangeStatus(UserStatus.Active);

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<User>().Add(user);
        await context.SaveChangesAsync(Token);

        return user.Id;
    }

    private async Task<EmailChangeRequest> SeedRequestAsync(UserId userId, string email = "nueva@example.com")
    {
        DateTime created = DateTime.UtcNow.AddMinutes(-1);
        var request = EmailChangeRequest.Create(
            EmailChangeRequestId.New(), userId, email, new string('a', 64), 0, created, created.AddMinutes(15));

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<EmailChangeRequest>().Add(request);
        await context.SaveChangesAsync(Token);

        return request;
    }

    private static readonly EmailChangeRequestId RequestId = EmailChangeRequestId.New();

    private static string Key(Guid id) => id.ToString().ToUpperInvariant();

    // --- Separación de propósito del código ---

    [Fact]
    public void AnEmailChangeHash_IsNeverEqualToTheVerificationHashOfTheSameDigits_EvenWithTheSameSecret()
    {
        EmailVerificationCodeHasher hasher = CreateHasher();
        var userId = UserId.New();

        string verification = hasher.ComputeHash(Code);
        string change = hasher.ComputeHash(EmailChangeBinding.Bind(userId, RequestId, "nueva@example.com", Code));

        Assert.NotEqual(verification, change);
        Assert.Matches("^[0-9a-f]{64}$", change);
        Assert.False(hasher.Matches(verification, EmailChangeBinding.Bind(userId, RequestId, "nueva@example.com", Code)));
        Assert.False(hasher.Matches(change, Code));
    }

    [Fact]
    public void ACodeIsBoundToTheUser_TheNewEmail_AndTheCodeItself()
    {
        EmailVerificationCodeHasher hasher = CreateHasher();
        var user = UserId.New();
        string stored = hasher.ComputeHash(EmailChangeBinding.Bind(user, RequestId, "nueva@example.com", Code));

        Assert.True(hasher.Matches(stored, EmailChangeBinding.Bind(user, RequestId, "nueva@example.com", Code)));
        Assert.False(hasher.Matches(stored, EmailChangeBinding.Bind(UserId.New(), RequestId, "nueva@example.com", Code)));
        Assert.False(hasher.Matches(stored, EmailChangeBinding.Bind(user, RequestId, "otra@example.com", Code)));
        Assert.False(hasher.Matches(stored, EmailChangeBinding.Bind(user, RequestId, "nueva@example.com", "000000")));
        Assert.False(hasher.Matches(stored, EmailChangeBinding.Bind(user, EmailChangeRequestId.New(), "nueva@example.com", Code)));
    }

    [Fact]
    public void AHashComputedWithAnotherSecret_NeverMatches()
    {
        var user = UserId.New();
        string bound = EmailChangeBinding.Bind(user, RequestId, "nueva@example.com", Code);

        Assert.False(CreateHasher("otro-secreto-de-pruebas-con-treinta-y-dos-caracteres").Matches(CreateHasher().ComputeHash(bound), bound));
    }

    [Fact]
    public void TheGenerator_ProducesSixDigitCodes_FromTheCryptographicSource_WithoutAPredictableSequence()
    {
        var generator = new EmailVerificationCodeGenerator(Options.Create(new EmailVerificationOptions { CodeSecret = Secret }));

        string[] codes = [.. Enumerable.Range(0, 300).Select(_ => generator.Generate())];

        Assert.All(codes, code => Assert.Matches(new Regex("^[0-9]{6}$"), code));
        Assert.True(codes.Distinct().Count() > 250, "300 codigos aleatorios no deberian repetirse tanto.");
        Assert.NotEqual(codes.Order(StringComparer.Ordinal), codes);
    }

    // --- Restricciones del esquema ---

    [Fact]
    public async Task TheCheckConstraints_RejectNegativeAttemptsAndNegativeVersions()
    {
        UserId userId = await SeedActiveUserAsync();
        EmailChangeRequest request = await SeedRequestAsync(userId);

        await using LyriaDbContext first = _fixture.CreateContext();
        await Assert.ThrowsAnyAsync<Exception>(async () => await first.Database.ExecuteSqlAsync(
            $"UPDATE CambiosCorreo SET IntentosFallidos = -1 WHERE CambioCorreoId = {Key(request.Id.Value)}", Token));

        await using LyriaDbContext second = _fixture.CreateContext();
        await Assert.ThrowsAnyAsync<Exception>(async () => await second.Database.ExecuteSqlAsync(
            $"UPDATE CambiosCorreo SET VersionCuentaSolicitud = -1 WHERE CambioCorreoId = {Key(request.Id.Value)}", Token));
    }

    [Fact]
    public async Task TheForeignKey_IsRestrict_ADeletedUserCannotSilentlyDropItsRequestHistory()
    {
        UserId userId = await SeedActiveUserAsync();
        await SeedRequestAsync(userId);

        await using LyriaDbContext context = _fixture.CreateContext();

        await Assert.ThrowsAnyAsync<Exception>(async () => await context.Database.ExecuteSqlAsync(
            $"DELETE FROM Usuarios WHERE UsuarioId = {Key(userId.Value)}", Token));
    }

    [Fact]
    public async Task TheFilteredUniqueIndex_IsPerUser_TwoAccountsMayEachHoldOneLiveRequest_AndAHistoryOfClosedOnesIsAllowed()
    {
        UserId first = await SeedActiveUserAsync();
        UserId second = await SeedActiveUserAsync();

        EmailChangeRequest closed = await SeedRequestAsync(first, "uno@example.com");
        await using (LyriaDbContext context = _fixture.CreateContext())
        {
            await context.Database.ExecuteSqlAsync(
                $"UPDATE CambiosCorreo SET FechaUso = {DateTime.UtcNow} WHERE CambioCorreoId = {Key(closed.Id.Value)}", Token);
        }

        await SeedRequestAsync(first, "dos@example.com");
        await SeedRequestAsync(second, "tres@example.com");

        await using LyriaDbContext verify = _fixture.CreateContext();
        Assert.Equal(3, await verify.Set<EmailChangeRequest>().CountAsync(Token));
        Assert.Equal(2, await verify.Set<EmailChangeRequest>().CountAsync(r => r.UsedAtUtc == null && r.RevokedAtUtc == null, Token));
    }

    // --- Concurrencia adicional (secuencias reproducibles; no certifican SQL Server) ---

    [Fact]
    public async Task TwoSimultaneousRequestsOfTheSameUser_BothReadBeforeEitherWrote_LeaveExactlyOneLiveRequest()
    {
        UserId userId = await SeedActiveUserAsync();

        await using LyriaDbContext firstContext = _fixture.CreateContext();
        await using LyriaDbContext secondContext = _fixture.CreateContext();
        User firstUser = await firstContext.Set<User>().SingleAsync(u => u.Id == userId, Token);
        User secondUser = await secondContext.Set<User>().SingleAsync(u => u.Id == userId, Token);

        DateTime now = DateTime.UtcNow;
        var first = EmailChangeRequest.Create(EmailChangeRequestId.New(), userId, "uno@example.com", new string('a', 64), 0, now, now.AddMinutes(15));
        var second = EmailChangeRequest.Create(EmailChangeRequestId.New(), userId, "dos@example.com", new string('b', 64), 0, now, now.AddMinutes(15));

        EmailChangeWriter Writer(LyriaDbContext context) =>
            new(context, new UserSessionInvalidator(context, TimeProvider.System), new TestEmailChangeDefaults(), TimeProvider.System);

        Assert.Equal(EmailChangeRequestOutcome.Created, await Writer(firstContext).RequestAsync(firstUser, first, 0, Token));
        Assert.Equal(EmailChangeRequestOutcome.Created, await Writer(secondContext).RequestAsync(secondUser, second, 0, Token));

        await using LyriaDbContext verify = _fixture.CreateContext();
        EmailChangeRequest live = await verify.Set<EmailChangeRequest>().SingleAsync(r => r.RevokedAtUtc == null && r.UsedAtUtc == null, Token);
        Assert.Equal(second.Id, live.Id);
        Assert.Equal(2, await verify.Set<EmailChangeRequest>().CountAsync(Token));
    }

    [Fact]
    public async Task ThePersistedWindowCap_IsEvaluatedInsideTheTransaction_SoTwoRequestsThatBothSawTheSameCountCannotOvershoot()
    {
        // Corrección de la 8.2.3: antes el tope se evaluaba fuera de la transacción y dos solicitudes que leyeron el mismo
        // conteo podían superarlo. Ahora lo evalúa el escritor tras la guarda de la cuenta. SQLite reproduce la secuencia
        // (la segunda ve lo que la primera confirmó); el bloqueo real de SQL Server sigue sin validar.
        UserId userId = await SeedActiveUserAsync();
        DateTime now = DateTime.UtcNow;

        for (int i = 0; i < 4; i++)
        {
            await SeedClosedAsync(userId, now.AddHours(-3).AddMinutes(-i), i);
        }

        EmailChangeRequestOutcome[] outcomes = new EmailChangeRequestOutcome[2];

        // Ambas leyeron el usuario ANTES de que alguna escribiera (cada una con su propio contexto).
        await using LyriaDbContext firstContext = _fixture.CreateContext();
        await using LyriaDbContext secondContext = _fixture.CreateContext();
        User firstUser = await firstContext.Set<User>().SingleAsync(u => u.Id == userId, Token);
        User secondUser = await secondContext.Set<User>().SingleAsync(u => u.Id == userId, Token);

        var defaults = new TestEmailChangeDefaults();
        EmailChangeWriter Writer(LyriaDbContext context) =>
            new(context, new UserSessionInvalidator(context, TimeProvider.System), defaults, TimeProvider.System);

        var first = EmailChangeRequest.Create(EmailChangeRequestId.New(), userId, "n0@example.com", new string('c', 64), 0, now, now.AddMinutes(15));
        var second = EmailChangeRequest.Create(EmailChangeRequestId.New(), userId, "n1@example.com", new string('c', 64), 0, now.AddSeconds(1), now.AddMinutes(15));

        outcomes[0] = await Writer(firstContext).RequestAsync(firstUser, first, 0, Token);
        outcomes[1] = await Writer(secondContext).RequestAsync(secondUser, second, 0, Token);

        Assert.Equal(EmailChangeRequestOutcome.Created, outcomes[0]);
        Assert.Equal(EmailChangeRequestOutcome.RateLimited, outcomes[1]);

        await using LyriaDbContext verify = _fixture.CreateContext();
        Assert.Equal(5, await verify.Set<EmailChangeRequest>().CountAsync(Token));
        Assert.Equal(1, await verify.Set<EmailChangeRequest>().CountAsync(r => r.RevokedAtUtc == null && r.UsedAtUtc == null, Token));
        Assert.Equal(first.Id, (await verify.Set<EmailChangeRequest>().SingleAsync(r => r.RevokedAtUtc == null && r.UsedAtUtc == null, Token)).Id);
    }

    private async Task SeedClosedAsync(UserId userId, DateTime createdAtUtc, int seed)
    {
        var request = EmailChangeRequest.Create(
            EmailChangeRequestId.New(), userId, $"cerrada{seed}@example.com", new string('d', 64), 0, createdAtUtc, createdAtUtc.AddMinutes(15));
        request.Revoke(createdAtUtc.AddMinutes(1));

        await using LyriaDbContext context = _fixture.CreateContext();
        context.Set<EmailChangeRequest>().Add(request);
        await context.SaveChangesAsync(Token);
    }
}
