using Lyria.Application.Abstractions.Security;
using Lyria.Application.Common.Authorization;
using Lyria.Domain.SecurityEvents;

namespace Lyria.Infrastructure.Persistence.Administration;

/// <summary>
/// Agrega el evento al MISMO <see cref="LyriaDbContext"/> que usa el caso de uso: se persiste con su siguiente
/// <c>SaveChanges</c>, dentro de la misma transacción. Si el guardado falla, el evento tampoco existe.
/// </summary>
/// <remarks>
/// No abre conexiones ni escribe por sí mismo. Es el mismo mecanismo con el que el ejecutor administrativo
/// registra los eventos de las operaciones exitosas, expuesto como puerto para los casos de uso que no pasan
/// por él.
/// </remarks>
internal sealed class SecurityEventStager(
    LyriaDbContext dbContext,
    TimeProvider timeProvider)
    : ISecurityEventStager
{
    public void Stage(SecurityEventDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        dbContext.Set<SecurityEvent>().Add(SecurityEventFactory.Create(draft, timeProvider));
    }
}
