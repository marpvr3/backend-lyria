using System.Data.Common;

namespace Lyria.Application.Common.Authorization;

/// <summary>
/// Resumen controlado de una excepción para los logs del motor de autorización: solo los tipos
/// de la cadena de excepciones y, para errores de base de datos, el código numérico. Nunca el
/// mensaje, la pila ni los datos, que pueden contener cadenas de conexión, credenciales o valores
/// de la consulta.
/// </summary>
internal static class ExceptionSummary
{
    private const int MaxDepth = 4;

    public static string Types(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var names = new List<string>(MaxDepth);

        for (Exception? current = exception; current is not null && names.Count < MaxDepth; current = current.InnerException)
        {
            names.Add(current.GetType().Name);
        }

        return string.Join(">", names);
    }

    public static int? DatabaseCode(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbException database)
            {
                return database.ErrorCode;
            }
        }

        return null;
    }
}
