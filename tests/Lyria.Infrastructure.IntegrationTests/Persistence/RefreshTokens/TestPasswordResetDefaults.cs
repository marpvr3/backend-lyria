using Lyria.Application.Abstractions.Services;

namespace Lyria.Infrastructure.IntegrationTests.Persistence.RefreshTokens;

/// <summary>
/// Política del restablecimiento de contraseña para las pruebas del escritor. Por defecto no hay intervalo mínimo (las
/// pruebas de secuencias crean varias solicitudes seguidas); las pruebas de límites fijan los valores aprobados explícitamente.
/// </summary>
internal sealed class TestPasswordResetDefaults : IPasswordResetDefaults
{
    public int ExpirationMinutes { get; init; } = 15;

    public int MaximumFailedAttempts { get; init; } = 5;

    public int RequestCooldownSeconds { get; init; }

    public int MaximumRequestsPerWindow { get; init; } = 5;

    public int RequestWindowHours { get; init; } = 24;
}
