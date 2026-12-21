using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// Prepara las variables de entorno que necesita el host de pruebas.
/// </summary>
/// <remarks>
/// La configuración JWT y la de verificación de correo se validan al arrancar
/// (<c>ValidateOnStart</c>), de modo que ningún host puede iniciarse sin clave de firma
/// ni sin secreto de códigos. Aquí se genera un valor criptográficamente aleatorio para
/// cada uno, por ejecución del proceso de pruebas.
///
/// Deliberadamente no hay ningún secreto fijo en el repositorio: un valor compartido y
/// versionado sería un secreto filtrado, y las pruebas no necesitan que sea estable entre
/// ejecuciones. Los dos secretos son independientes entre sí, igual que en producción.
///
/// Se usan las variables de entorno <c>Jwt__SigningKey</c> y
/// <c>EmailVerification__CodeSecret</c> —el mismo mecanismo que en producción— para que
/// todas las pruebas funcionales las hereden sin configurarlas una por una.
///
/// No se configura ningún dato SMTP: las pruebas funcionales sustituyen el remitente por
/// un doble y nunca envían correo real.
///
/// La cadena de conexión también se fija aquí, por variable de entorno, a un servidor que no
/// existe. Las variables de entorno sí se aplican a tiempo —<c>AddInfrastructure</c> lee la
/// cadena al registrar los servicios, antes de que <c>ConfigureAppConfiguration</c> de un
/// factory surta efecto— y prevalecen sobre <c>appsettings.Development.json</c>. Sin esto, una
/// prueba que olvidara sustituir un servicio de lectura consultaría en silencio la base de
/// datos de desarrollo (<c>localhost,1433</c>) y pasaría o fallaría según la máquina. Ahora
/// falla de inmediato.
/// </remarks>
internal static class TestEnvironment
{
    /// <summary>
    /// Servidor inexistente: el dominio <c>.invalid</c> está reservado y su resolución falla.
    /// </summary>
    private const string UnreachableConnectionString =
        "Server=sin-base-de-datos.invalid;Database=LyriaPruebas;Trusted_Connection=True;" +
        "Connect Timeout=2;TrustServerCertificate=True";

    [ModuleInitializer]
    public static void Initialize()
    {
        Environment.SetEnvironmentVariable(
            "Jwt__SigningKey",
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)));

        Environment.SetEnvironmentVariable(
            "EmailVerification__CodeSecret",
            Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)));

        Environment.SetEnvironmentVariable(
            "ConnectionStrings__LyriaDatabase",
            UnreachableConnectionString);

        RepositoryLogsBaseline.Capture();
    }
}

/// <summary>
/// Fotografía de <c>src/Lyria.Api/logs</c> tomada al iniciar la suite.
/// </summary>
/// <remarks>
/// Ese directorio ya puede contener logs de ejecuciones manuales de la API o de
/// <c>dotnet ef</c>, que construyen el host desde <c>src/Lyria.Api</c> y escriben allí. Lo que
/// las pruebas no deben hacer es crear o modificar archivos en él, así que se compara contra
/// el estado inicial en lugar de exigir que el directorio esté vacío.
/// </remarks>
internal static class RepositoryLogsBaseline
{
    private static readonly Dictionary<string, (long Length, DateTime LastWriteUtc)> Baseline = [];

    public static string FindRepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory, "Lyria.slnx")))
            {
                return directory;
            }

            directory = Directory.GetParent(directory)?.FullName;
        }

        throw new InvalidOperationException("No se encontró la raíz del repositorio (Lyria.slnx).");
    }

    public static string LogsDirectory =>
        Path.Combine(FindRepositoryRoot(), "src", "Lyria.Api", "logs");

    public static void Capture()
    {
        Baseline.Clear();

        foreach (KeyValuePair<string, (long Length, DateTime LastWriteUtc)> entry in Snapshot())
        {
            Baseline[entry.Key] = entry.Value;
        }
    }

    /// <summary>
    /// Archivos de log creados o modificados desde que arrancó la suite.
    /// </summary>
    public static IReadOnlyList<string> ChangesSinceStart() =>
        [.. Snapshot()
            .Where(entry => !Baseline.TryGetValue(entry.Key, out var initial) ||
                            initial != entry.Value)
            .Select(entry => entry.Key)];

    private static Dictionary<string, (long Length, DateTime LastWriteUtc)> Snapshot()
    {
        Dictionary<string, (long Length, DateTime LastWriteUtc)> result = [];

        if (!Directory.Exists(LogsDirectory))
        {
            return result;
        }

        foreach (string file in Directory.GetFiles(LogsDirectory, "*.log", SearchOption.AllDirectories))
        {
            var info = new FileInfo(file);
            result[file] = (info.Length, info.LastWriteTimeUtc);
        }

        return result;
    }
}
