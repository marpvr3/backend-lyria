using Lyria.Application.Abstractions.Persistence;
using Lyria.Application.Features.UserRestrictions;
using Lyria.Domain.Restrictions;
using Lyria.Domain.Users;
using Lyria.Domain.Users.UserRestrictions;
using Microsoft.EntityFrameworkCore;

namespace Lyria.Infrastructure.Persistence.ReadServices;

internal sealed class UserRestrictionReadService(LyriaDbContext dbContext)
    : IUserRestrictionReadService
{
    public async Task<IReadOnlyList<UserRestrictionResponse>> GetByUserIdAsync(
        UserId userId,
        CancellationToken cancellationToken)
    {
        return await dbContext.Set<UserRestriction>()
            .AsNoTracking()
            .Where(ur => ur.UserId == userId)
            .Join(
                dbContext.Set<Restriction>().AsNoTracking(),
                ur => ur.RestrictionId,
                r => r.Id,
                (ur, r) => new UserRestrictionResponse(
                    ur.UserId.Value,
                    ur.RestrictionId.Value,
                    r.Name,
                    ur.ImportanceLevel,
                    ur.CreatedAtUtc))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CurrentUserRestrictionResponse>> ListByActiveUserAsync(
        UserId userId,
        CancellationToken cancellationToken)
    {
        List<CurrentUserRestrictionRow> rows =
            await CurrentUserRestrictionsQuery(userId).ToListAsync(cancellationToken);

        // El id de la restricción se desenvuelve aquí: el resto del trabajo, incluido el
        // Distinct, ya se ejecutó en SQL.
        return rows
            .Select(row => new CurrentUserRestrictionResponse(
                row.Name, row.RestrictionName, row.RestrictionId.Value))
            .ToList();
    }

    /// <summary>
    /// Equivale a <c>SELECT DISTINCT</c> de Usuarios ⨝ UsuarioRestricciones ⨝ Restricciones
    /// con <c>Estado = 'Active'</c> para un usuario. Es interno para poder comprobar el SQL
    /// que genera cada proveedor sin ejecutarlo.
    /// </summary>
    internal IQueryable<CurrentUserRestrictionRow> CurrentUserRestrictionsQuery(UserId userId) =>
        (from user in dbContext.Set<User>().AsNoTracking()
         join userRestriction in dbContext.Set<UserRestriction>().AsNoTracking()
             on user.Id equals userRestriction.UserId
         join restriction in dbContext.Set<Restriction>().AsNoTracking()
             on userRestriction.RestrictionId equals restriction.Id
         where user.Id == userId && user.Status == UserStatus.Active
         select new CurrentUserRestrictionRow(
             user.Name + " " + user.LastName,
             restriction.Name,
             restriction.Id))
        .Distinct();

    internal sealed record CurrentUserRestrictionRow(
        string Name,
        string RestrictionName,
        RestrictionId RestrictionId);

    public async Task<UserRestrictionResponse?> GetByIdsAsync(
        UserId userId,
        RestrictionId restrictionId,
        CancellationToken cancellationToken)
    {
        return await dbContext.Set<UserRestriction>()
            .AsNoTracking()
            .Where(ur => ur.UserId == userId && ur.RestrictionId == restrictionId)
            .Join(
                dbContext.Set<Restriction>().AsNoTracking(),
                ur => ur.RestrictionId,
                r => r.Id,
                (ur, r) => new UserRestrictionResponse(
                    ur.UserId.Value,
                    ur.RestrictionId.Value,
                    r.Name,
                    ur.ImportanceLevel,
                    ur.CreatedAtUtc))
            .FirstOrDefaultAsync(cancellationToken);
    }
}
