using System.Globalization;
using UrbexT.Core.Models;

namespace UrbexT.Core.Geo;

public static class GeoMath
{
    public const double EarthRadiusM = 6_371_000.0;

    public static bool IsValidCoordinate(double lat, double lon) =>
        double.IsFinite(lat) && double.IsFinite(lon) &&
        lat >= -90.0 && lat <= 90.0 &&
        lon >= -180.0 && lon <= 180.0;

    public static double HaversineDistanceM(double lat1, double lon1, double lat2, double lon2)
    {
        static double ToRad(double deg) => deg * Math.PI / 180.0;
        var dLat = ToRad(lat2 - lat1);
        var dLon = ToRad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(ToRad(lat1)) * Math.Cos(ToRad(lat2))
            * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        var c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(Math.Max(0, 1 - a)));
        return EarthRadiusM * c;
    }

    public static double BearingDeg(double lat1, double lon1, double lat2, double lon2)
    {
        static double ToRad(double deg) => deg * Math.PI / 180.0;
        static double ToDeg(double rad) => rad * 180.0 / Math.PI;
        var dLon = ToRad(lon2 - lon1);
        var y = Math.Sin(dLon) * Math.Cos(ToRad(lat2));
        var x = Math.Cos(ToRad(lat1)) * Math.Sin(ToRad(lat2))
            - Math.Sin(ToRad(lat1)) * Math.Cos(ToRad(lat2)) * Math.Cos(dLon);
        return (ToDeg(Math.Atan2(y, x)) + 360.0) % 360.0;
    }

    public static string FormatDistance(double meters)
    {
        if (!double.IsFinite(meters) || meters < 0) return "—";
        if (meters < 1000.0) return $"{Math.Round(meters)} м";
        return string.Create(CultureInfo.InvariantCulture, $"{meters / 1000.0:F2} км");
    }

    public static string FormatCoordinates(double lat, double lon, string format = "dd", bool maskOnScreen = false)
    {
        if (maskOnScreen) return "••.•••••° · ••.•••••° [OPSEC]";
        if (!IsValidCoordinate(lat, lon)) return "Нет координат";

        if (string.Equals(format, "dms", StringComparison.OrdinalIgnoreCase))
        {
            var latDir = lat >= 0 ? 'N' : 'S';
            var lonDir = lon >= 0 ? 'E' : 'W';
            var (ld, lm, ls) = ToDms(Math.Abs(lat));
            var (od, om, os) = ToDms(Math.Abs(lon));
            return string.Create(CultureInfo.InvariantCulture,
                $"{ld}°{lm:00}'{ls:0.0}\"{latDir} {od}°{om:00}'{os:0.0}\"{lonDir}");
        }

        if (string.Equals(format, "utm", StringComparison.OrdinalIgnoreCase))
        {
            return ToUtmApproximate(lat, lon);
        }

        var latHem = lat >= 0 ? 'N' : 'S';
        var lonHem = lon >= 0 ? 'E' : 'W';
        return string.Create(CultureInfo.InvariantCulture,
            $"{Math.Abs(lat):F5}° {latHem}, {Math.Abs(lon):F5}° {lonHem}");
    }

    private static (int d, int m, double s) ToDms(double absDeg)
    {
        var d = (int)Math.Floor(absDeg);
        var minFloat = (absDeg - d) * 60.0;
        var m = (int)Math.Floor(minFloat);
        var s = (minFloat - m) * 60.0;
        return (d, m, s);
    }

    private static string ToUtmApproximate(double lat, double lon)
    {
        var zone = (int)Math.Floor((lon + 180.0) / 6.0) + 1;
        const string bands = "CDEFGHJKLMNPQRSTUVWX";
        var idx = Math.Clamp((int)Math.Floor((lat + 80.0) / 8.0), 0, bands.Length - 1);
        var band = bands[idx];
        var centralMeridian = (zone - 1) * 6.0 - 180.0 + 3.0;
        var radLat = lat * Math.PI / 180.0;
        var radLonDelta = (lon - centralMeridian) * Math.PI / 180.0;
        var easting = (int)Math.Round(500_000.0 + EarthRadiusM * Math.Cos(radLat) * radLonDelta);
        var northingRaw = (int)Math.Round(EarthRadiusM * radLat);
        var northing = lat >= 0 ? northingRaw : 10_000_000 + northingRaw;
        return string.Create(CultureInfo.InvariantCulture, $"{zone}{band} {easting:000000}E {northing:0000000}N");
    }

    // Web Mercator slippy tile projection (fast bit-shift for integer zoom levels 0..30)
    public static double ScaleForZoom(double zoom)
    {
        var zi = (int)zoom;
        if (zoom == zi)
        {
            if ((uint)zi <= 30) return 1 << zi;
            if (zi < 0 && zi >= -30) return 1.0 / (1 << -zi);
        }
        return Math.Pow(2.0, zoom);
    }

    public static double LonToTileX(double lon, double zoom) =>
        (lon + 180.0) / 360.0 * ScaleForZoom(zoom);

    public static double LatToTileY(double lat, double zoom)
    {
        var clamped = Math.Clamp(lat, -85.05112878, 85.05112878);
        var rad = clamped * Math.PI / 180.0;
        return (1.0 - Math.Log(Math.Tan(rad) + 1.0 / Math.Cos(rad)) / Math.PI) / 2.0 * ScaleForZoom(zoom);
    }

    public static double TileXToLon(double x, double zoom) =>
        x / ScaleForZoom(zoom) * 360.0 - 180.0;

    public static double TileYToLat(double y, double zoom)
    {
        var n = Math.PI - 2.0 * Math.PI * y / ScaleForZoom(zoom);
        return 180.0 / Math.PI * Math.Atan(Math.Sinh(n));
    }

    public static (double x, double y) LatLonToScreen(
        double lat, double lon,
        double centerLat, double centerLon,
        int tileZoom, double viewWidth, double viewHeight)
    {
        const double tileSize = 256.0;
        var cx = LonToTileX(centerLon, tileZoom) * tileSize;
        var cy = LatToTileY(centerLat, tileZoom) * tileSize;
        var px = LonToTileX(lon, tileZoom) * tileSize;
        var py = LatToTileY(lat, tileZoom) * tileSize;
        return (viewWidth / 2.0 + (px - cx), viewHeight / 2.0 + (py - cy));
    }

    public static (double lat, double lon) ScreenToLatLon(
        double x, double y,
        double centerLat, double centerLon,
        int tileZoom, double viewWidth, double viewHeight)
    {
        const double tileSize = 256.0;
        var cx = LonToTileX(centerLon, tileZoom) * tileSize;
        var cy = LatToTileY(centerLat, tileZoom) * tileSize;
        var px = cx + (x - viewWidth / 2.0);
        var py = cy + (y - viewHeight / 2.0);
        var lon = TileXToLon(px / tileSize, tileZoom);
        var lat = TileYToLat(py / tileSize, tileZoom);
        return (
            Math.Round(Math.Clamp(lat, -85.0, 85.0), 6),
            Math.Round(Math.Clamp(lon, -179.999999, 179.999999), 6)
        );
    }

    public static double ComputePolygonPerimeterM(IReadOnlyList<GeoPoint>? points)
    {
        if (points is null || points.Count < 2) return 0;
        var total = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            if (points.Count == 2 && i == 1) break;
            var a = points[i];
            var b = points[(i + 1) % points.Count];
            total += HaversineDistanceM(a.Lat, a.Lon, b.Lat, b.Lon);
        }
        return total;
    }

    public static double ComputePolygonAreaM2(IReadOnlyList<GeoPoint>? points)
    {
        if (points is null || points.Count < 3) return 0;
        var latSum = 0.0;
        for (var i = 0; i < points.Count; i++) latSum += points[i].Lat;
        var avgLat = latSum / points.Count;
        const double metersPerDegLat = 111_320.0;
        var metersPerDegLon = 111_320.0 * Math.Max(0.1, Math.Cos(avgLat * Math.PI / 180.0));
        var oLat = points[0].Lat;
        var oLon = points[0].Lon;

        var area2 = 0.0;
        for (var i = 0; i < points.Count; i++)
        {
            var p1 = points[i];
            var p2 = points[(i + 1) % points.Count];
            var x1 = (p1.Lon - oLon) * metersPerDegLon;
            var y1 = (p1.Lat - oLat) * metersPerDegLat;
            var x2 = (p2.Lon - oLon) * metersPerDegLon;
            var y2 = (p2.Lat - oLat) * metersPerDegLat;
            area2 += x1 * y2 - x2 * y1;
        }
        return Math.Abs(area2) / 2.0;
    }

    public static string FormatArea(double areaM2)
    {
        if (!double.IsFinite(areaM2) || areaM2 <= 0) return "0 м²";
        if (areaM2 < 10_000.0) return $"{Math.Round(areaM2)} м²";
        return string.Create(CultureInfo.InvariantCulture, $"{areaM2 / 10_000.0:F2} га");
    }

    public static List<GeoPoint> BuildZoneCircle(double centerLat, double centerLon, double radiusMeters, int steps = 18)
    {
        var safeR = Math.Clamp(radiusMeters, 10.0, 5000.0);
        const double metersPerDegLat = 111_320.0;
        var metersPerDegLon = 111_320.0 * Math.Max(0.1, Math.Cos(centerLat * Math.PI / 180.0));
        var dLat = safeR / metersPerDegLat;
        var dLon = safeR / metersPerDegLon;
        var pts = new List<GeoPoint>(steps);
        for (var i = 0; i < steps; i++)
        {
            var angle = 2.0 * Math.PI * i / steps;
            pts.Add(new GeoPoint
            {
                Lat = Math.Round(centerLat + dLat * Math.Sin(angle), 6),
                Lon = Math.Round(centerLon + dLon * Math.Cos(angle), 6),
            });
        }
        return pts;
    }
}
