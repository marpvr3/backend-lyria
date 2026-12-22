namespace Lyria.Application.Features.PublicCatalog;

/// <summary>
/// Cálculos geográficos para la consulta de sedes en el mapa.
/// </summary>
public static class GeoDistance
{
    /// <summary>Radio medio de la Tierra en kilómetros.</summary>
    public const double EarthRadiusKm = 6371.0088;

    // Kilómetros por grado de latitud (valor mínimo, para que el prefiltro sea siempre un superconjunto).
    private const double KmPerDegreeLatitude = 110.5;

    /// <summary>
    /// Distancia en kilómetros entre dos puntos mediante la fórmula de Haversine.
    /// </summary>
    public static double HaversineKm(double lat1, double lng1, double lat2, double lng2)
    {
        double dLat = ToRadians(lat2 - lat1);
        double dLng = ToRadians(lng2 - lng1);

        double a = Math.Pow(Math.Sin(dLat / 2), 2)
                   + Math.Cos(ToRadians(lat1)) * Math.Cos(ToRadians(lat2)) * Math.Pow(Math.Sin(dLng / 2), 2);

        return 2 * EarthRadiusKm * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    /// <summary>
    /// Rectángulo que contiene el círculo de radio <paramref name="radiusKm"/> alrededor del punto.
    /// Las longitudes son nulas cuando el círculo toca un polo o cruza el antimeridiano:
    /// en ese caso no se prefiltra por longitud y el refinamiento exacto lo hace Haversine.
    /// </summary>
    public static (decimal MinLat, decimal MaxLat, decimal? MinLng, decimal? MaxLng) BoundingBox(
        double lat, double lng, double radiusKm)
    {
        double dLat = radiusKm / KmPerDegreeLatitude;
        double minLat = Math.Max(-90, lat - dLat);
        double maxLat = Math.Min(90, lat + dLat);

        decimal? minLng = null;
        decimal? maxLng = null;

        if (Math.Abs(lat) + dLat < 90)
        {
            double dLng = radiusKm / (KmPerDegreeLatitude * Math.Cos(ToRadians(Math.Abs(lat) + dLat)));
            if (lng - dLng >= -180 && lng + dLng <= 180)
            {
                minLng = (decimal)(lng - dLng);
                maxLng = (decimal)(lng + dLng);
            }
        }

        return ((decimal)minLat, (decimal)maxLat, minLng, maxLng);
    }

    private static double ToRadians(double degrees) => degrees * Math.PI / 180;
}
