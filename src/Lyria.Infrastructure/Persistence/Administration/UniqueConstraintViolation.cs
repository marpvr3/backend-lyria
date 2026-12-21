using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Lyria.Infrastructure.Persistence.Administration;

/// <summary>
/// Reconoce únicamente la violación del índice único <c>UX_UsuarioRoles_Vigente</c> (una sola
/// asignación vigente por usuario, rol y alcance). Cualquier otra restricción, otro número de
/// error o un fallo de infraestructura no se reconoce y conserva su tratamiento.
/// </summary>
internal static class UniqueConstraintViolation
{
    public const string ActiveAssignmentIndex = "UX_UsuarioRoles_Vigente";

    // Columnas del índice, en el orden en que SQLite las informa en su mensaje.
    private static readonly string[] ActiveAssignmentColumns =
        ["UsuarioId", "RolId", "AlcanceTipo", "EstablecimientoId", "SedeId"];

    public static bool IsActiveAssignment(DbUpdateException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        for (Exception? current = exception.InnerException; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql)
            {
                return IsSqlServerViolation(sql.Number, sql.Message);
            }

            if (current is DbException database && IsSqliteViolation(database.Message))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// SQL Server: 2601 (índice único) o 2627 (restricción única), y el nombre del índice entre
    /// comillas en el mensaje. Otro número, u otro índice, no se reconoce.
    /// </summary>
    internal static bool IsSqlServerViolation(int number, string? message) =>
        number is 2601 or 2627
        && message is not null
        && message.Contains($"'{ActiveAssignmentIndex}'", StringComparison.Ordinal);

    /// <summary>
    /// SQLite (solo pruebas relacionales): informa las columnas, no el nombre del índice. Se
    /// reconoce únicamente si son exactamente las del índice.
    /// </summary>
    internal static bool IsSqliteViolation(string? message)
    {
        const string marker = "UNIQUE constraint failed: ";

        if (message is null)
        {
            return false;
        }

        int start = message.IndexOf(marker, StringComparison.Ordinal);

        if (start < 0)
        {
            return false;
        }

        string[] reported = [.. message[(start + marker.Length)..]
            .Trim().TrimEnd('\'', '.')
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];

        string[] expected = [.. ActiveAssignmentColumns.Select(column => $"UsuarioRoles.{column}")];

        return reported.Length == expected.Length
               && reported.Order(StringComparer.Ordinal).SequenceEqual(expected.Order(StringComparer.Ordinal));
    }
}
