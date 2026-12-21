using Lyria.Infrastructure.Persistence.Administration;
using Microsoft.EntityFrameworkCore;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.Administration;

/// <summary>
/// Doble del bloqueo de coordinación. SQLite no tiene <c>sp_getapplock</c>: este doble solo
/// permite comprobar CUÁNDO y EN QUÉ MODO se solicita el bloqueo, y simular sus fallos. No
/// demuestra que el bloqueo real serialice nada.
/// </summary>
internal sealed class RecordingAdministrativeLock : IAdministrativeLock
{
    public List<(AdministrativeLockMode Mode, bool InsideTransaction)> Acquisitions { get; } = [];

    /// <summary>Excepción que simula un fallo del bloqueo (ocupado o de infraestructura).</summary>
    public Exception? Failure { get; set; }

    /// <summary>
    /// Se ejecuta tras conceder el bloqueo, dentro de la transacción: permite simular un cambio
    /// concurrente que ya estaba confirmado cuando el bloqueo se concedió.
    /// </summary>
    public Func<DbContext, Task>? AfterAcquired { get; set; }

    public async Task AcquireAsync(
        DbContext context,
        AdministrativeLockMode mode,
        CancellationToken cancellationToken)
    {
        Acquisitions.Add((mode, context.Database.CurrentTransaction is not null));

        if (Failure is not null)
        {
            throw Failure;
        }

        if (AfterAcquired is not null)
        {
            await AfterAcquired(context);
        }
    }
}
