using Lyria.Application.Abstractions.Services;
using Lyria.Infrastructure.Security;
using Microsoft.Extensions.Options;

namespace Lyria.Infrastructure.Services;

/// <summary>Expone a los casos de uso los valores de política del cambio de correo (nunca el secreto del HMAC).</summary>
internal sealed class EmailChangeDefaults(IOptions<EmailChangeOptions> options) : IEmailChangeDefaults
{
    public int ExpirationMinutes => options.Value.ExpirationMinutes;

    public int MaximumFailedAttempts => options.Value.MaximumFailedAttempts;

    public int RequestCooldownSeconds => options.Value.RequestCooldownSeconds;

    public int MaximumRequestsPerWindow => options.Value.MaximumRequestsPerWindow;

    public int RequestWindowHours => options.Value.RequestWindowHours;
}
