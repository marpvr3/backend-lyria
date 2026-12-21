using System.Collections.Concurrent;
using Lyria.Domain.Users;

namespace Lyria.Application.Common.Authorization;

/// <summary>
/// Limita la tasa de eventos de denegación por actor y tipo, para que un actor autenticado no
/// pueda saturar <c>EventosSeguridad</c> repitiendo peticiones rechazadas. No participa en
/// ninguna decisión de autorización: solo decide si el rechazo se anota en la tabla.
/// </summary>
public sealed class SecurityEventThrottle(TimeProvider timeProvider)
{
    public const int MaxEventsPerWindow = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private const int MaxKeys = 10_000;

    private readonly ConcurrentDictionary<(Guid Actor, string EventType), (DateTime WindowStart, int Count)> _entries = new();

    public bool TryAcquire(UserId actor, string eventType)
    {
        DateTime now = timeProvider.GetUtcNow().UtcDateTime;

        if (_entries.Count > MaxKeys)
        {
            _entries.Clear();
        }

        bool allowed = false;

        _entries.AddOrUpdate(
            (actor.Value, eventType),
            _ =>
            {
                allowed = true;
                return (now, 1);
            },
            (_, current) =>
            {
                if (now - current.WindowStart >= Window)
                {
                    allowed = true;
                    return (now, 1);
                }

                if (current.Count < MaxEventsPerWindow)
                {
                    allowed = true;
                    return (current.WindowStart, current.Count + 1);
                }

                allowed = false;
                return current;
            });

        return allowed;
    }
}
