using Lyria.Domain.Abstractions;
using Lyria.Domain.Establishments;
using Lyria.Domain.Establishments.Branches;
using Lyria.Domain.Roles;

namespace Lyria.Domain.Users.UserRoles;

public sealed class UserRole : Entity<UserRoleId>
{
    public UserId UserId { get; private set; }
    public RoleId RoleId { get; private set; }
    public ScopeType ScopeType { get; private set; }
    public EstablishmentId? EstablishmentId { get; private set; }
    public EstablishmentBranchId? BranchId { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime AssignedAtUtc { get; private set; }
    public DateTime? EndedAtUtc { get; private set; }

    /// <summary>
    /// Administrador que otorgó la asignación. <see langword="null"/> significa que no hay un
    /// autor verificable (asignaciones históricas, registro móvil y aprovisionamiento); no se
    /// atribuye al sistema.
    /// </summary>
    public UserId? GrantedByUserId { get; private set; }

    /// <summary>
    /// Usuario que finalizó la asignación. <see langword="null"/> significa que no hay un
    /// autor verificable o que la asignación no fue finalizada.
    /// </summary>
    public UserId? EndedByUserId { get; private set; }

    /// <summary>
    /// Canal de creación de la asignación. <see langword="null"/> significa origen desconocido
    /// (asignaciones históricas).
    /// </summary>
    public UserRoleOrigin? Origin { get; private set; }

    private UserRole()
    {
    }

    private UserRole(
        UserRoleId id,
        UserId userId,
        RoleId roleId,
        ScopeType scopeType,
        EstablishmentId? establishmentId,
        EstablishmentBranchId? branchId,
        DateTime assignedAtUtc,
        UserRoleOrigin? origin,
        UserId? grantedByUserId)
        : base(id)
    {
        UserId = userId;
        RoleId = roleId;
        ScopeType = scopeType;
        EstablishmentId = establishmentId;
        BranchId = branchId;
        IsActive = true;
        AssignedAtUtc = assignedAtUtc;
        EndedAtUtc = null;
        Origin = origin;
        GrantedByUserId = grantedByUserId;
    }

    public static UserRole Assign(
        UserRoleId id,
        UserId userId,
        RoleId roleId,
        ScopeType scopeType,
        EstablishmentId? establishmentId,
        EstablishmentBranchId? branchId,
        DateTime assignedAtUtc,
        UserRoleOrigin? origin = null,
        UserId? grantedByUserId = null)
    {
        ValidateUserId(userId);
        ValidateRoleId(roleId);
        ValidateScope(scopeType, establishmentId, branchId);
        ValidateAudit(origin, grantedByUserId);

        return new UserRole(
            id,
            userId,
            roleId,
            scopeType,
            establishmentId,
            branchId,
            assignedAtUtc,
            origin,
            grantedByUserId);
    }

    public void Activate()
    {
        if (EndedAtUtc is not null)
        {
            throw new UserRoleException(
                "La asignación de rol ya ha sido finalizada y no puede reactivarse.");
        }

        if (IsActive)
        {
            throw new UserRoleException("La asignación de rol ya se encuentra activa.");
        }

        IsActive = true;
    }

    public void Deactivate()
    {
        if (!IsActive)
        {
            throw new UserRoleException("La asignación de rol ya se encuentra inactiva.");
        }

        IsActive = false;
    }

    public void Finalize(DateTime endedAtUtc, UserId? endedByUserId = null)
    {
        if (EndedAtUtc is not null)
        {
            throw new UserRoleException("La asignación de rol ya ha sido finalizada.");
        }

        if (endedByUserId is { } endedBy && endedBy.Value == Guid.Empty)
        {
            throw new UserRoleException("El usuario que finaliza la asignación no es válido.");
        }

        IsActive = false;
        EndedAtUtc = endedAtUtc;
        EndedByUserId = endedByUserId;
    }

    private static void ValidateAudit(UserRoleOrigin? origin, UserId? grantedByUserId)
    {
        if (origin is { } value && !Enum.IsDefined(value))
        {
            throw new UserRoleException($"El origen '{value}' no es válido.");
        }

        if (grantedByUserId is not { } grantedBy)
        {
            return;
        }

        if (grantedBy.Value == Guid.Empty)
        {
            throw new UserRoleException("El usuario que otorga la asignación no es válido.");
        }

        // Solo una asignación administrativa tiene un autor verificable; el registro móvil y el
        // aprovisionamiento no tienen actor, y un origen desconocido no puede atribuirse.
        if (origin != UserRoleOrigin.Administrative)
        {
            throw new UserRoleException(
                "Solo una asignación administrativa puede registrar quién la otorgó.");
        }
    }

    private static void ValidateUserId(UserId userId)
    {
        if (userId.Value == Guid.Empty)
        {
            throw new UserRoleException("El usuario es obligatorio.");
        }
    }

    private static void ValidateRoleId(RoleId roleId)
    {
        if (roleId.Value == Guid.Empty)
        {
            throw new UserRoleException("El rol es obligatorio.");
        }
    }

    private static void ValidateScope(
        ScopeType scopeType,
        EstablishmentId? establishmentId,
        EstablishmentBranchId? branchId)
    {
        switch (scopeType)
        {
            case ScopeType.Global:
                if (establishmentId is not null)
                {
                    throw new UserRoleException(
                        "El alcance global no permite especificar un establecimiento.");
                }

                if (branchId is not null)
                {
                    throw new UserRoleException(
                        "El alcance global no permite especificar una sede.");
                }

                break;

            case ScopeType.Establishment:
                if (establishmentId is null)
                {
                    throw new UserRoleException(
                        "El alcance de establecimiento requiere un establecimiento.");
                }

                if (branchId is not null)
                {
                    throw new UserRoleException(
                        "El alcance de establecimiento no permite especificar una sede.");
                }

                break;

            case ScopeType.Branch:
                if (branchId is null)
                {
                    throw new UserRoleException(
                        "El alcance de sede requiere una sede.");
                }

                break;

            default:
                throw new UserRoleException(
                    $"El tipo de alcance '{scopeType}' no es válido.");
        }
    }
}
