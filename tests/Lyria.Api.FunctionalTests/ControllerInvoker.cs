using System.Text.Json;
using Lyria.Application.Common.Behaviors;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Lyria.Api.FunctionalTests;

/// <summary>
/// Invoca la acción de un controlador directamente (sin HTTP) con el pipeline real de Mediator, la
/// validación real, los manejadores reales y los dobles de persistencia de la prueba, retirando únicamente
/// <c>AuthorizationBehavior</c>.
/// </summary>
/// <remarks>
/// Sirve para conservar las pruebas de negocio de los endpoints que permanecen CONTENIDOS (lecturas sin
/// política aprobada): su contrato (campos serializados, códigos de error, mapeo de parámetros, validación
/// y paginación) se sigue verificando sin volver a exponerlos. No prueba autorización: eso lo hacen las
/// matrices HTTP (<c>ProtectedEndpointsTests</c> y <c>CatalogAndEstablishmentEndpointsTests</c>), que
/// demuestran que por HTTP estas rutas responden 401 o 403. No se evalúan el enlace de rutas ni de la
/// cadena de consulta del framework.
/// </remarks>
internal static class ControllerInvoker
{
    internal sealed record Outcome(int Status, JsonElement? Body)
    {
        public JsonElement Json => Body ?? throw new InvalidOperationException("La respuesta no tiene cuerpo.");

        public string? Code => Json.TryGetProperty("code", out JsonElement code) ? code.GetString() : null;
    }

    public static async Task<Outcome> InvokeAsync<TController>(
        WebApplicationFactory<Program> factory,
        Func<TController, Task<IActionResult>> action)
        where TController : ControllerBase
    {
        using WebApplicationFactory<Program> direct = factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
                services.Remove(services.Single(d => d.ImplementationType == typeof(AuthorizationBehavior<,>)))));

        using IServiceScope scope = direct.Services.CreateScope();
        TController controller = ActivatorUtilities.CreateInstance<TController>(scope.ServiceProvider);

        IActionResult result = await action(controller);

        JsonSerializerOptions json =
            scope.ServiceProvider.GetRequiredService<IOptions<Microsoft.AspNetCore.Mvc.JsonOptions>>().Value.JsonSerializerOptions;

        switch (result)
        {
            case ObjectResult objectResult:
                JsonElement body = JsonSerializer.SerializeToElement(objectResult.Value, json);

                return new Outcome(objectResult.StatusCode ?? 200, body.Clone());

            case IStatusCodeActionResult status:
                return new Outcome(status.StatusCode ?? 200, null);

            default:
                throw new InvalidOperationException($"Resultado no soportado: {result.GetType().Name}.");
        }
    }
}
