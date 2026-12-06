using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Geo;
using UrbexT.Core.Models;

namespace UrbexT.Core.Search;

public sealed record OfflineCity(string Id, string Name, string Region, double Lat, double Lon, string[] Aliases, int PopularRank = 99);

public static class MapSearchEngine
{
    public static readonly IReadOnlyList<OfflineCity> OfflineCities =
    [
        new("moscow", "Москва", "Россия", 55.7558, 37.6173, ["moscow", "msk", "мск", "moskva"], 1),
        new("spb", "Санкт-Петербург", "Россия", 59.9343, 30.3351, ["spb", "спб", "питер", "ленинград", "saint petersburg", "piter"], 2),
        new("kazan", "Казань", "Татарстан, Россия", 55.7961, 49.1064, ["kazan", "кзн"], 3),
        new("ekb", "Екатеринбург", "Свердловская обл., Россия", 56.8389, 60.6057, ["ekb", "екб", "yekaterinburg", "свердловск"], 4),
        new("nsk", "Новосибирск", "Новосибирская обл., Россия", 55.0084, 82.9357, ["nsk", "нск", "novosibirsk"], 5),
        new("tyumen", "Тюмень", "Тюменская обл., Россия", 57.1553, 65.5619, ["tyumen"]),
        new("nnov", "Нижний Новгород", "Нижегородская обл., Россия", 56.3269, 44.0059, ["nizhny novgorod", "nn", "нн", "горький"]),
        new("samara", "Самара", "Самарская обл., Россия", 53.1959, 50.1002, ["samara", "куйбышев"]),
        new("krasnodar", "Краснодар", "Краснодарский край, Россия", 45.0355, 38.9753, ["krasnodar", "крд"]),
        new("sochi", "Сочи", "Краснодарский край, Россия", 43.5855, 39.7231, ["sochi"]),
        new("rostov", "Ростов-на-Дону", "Ростовская обл., Россия", 47.2357, 39.7015, ["rostov", "рнд", "rostov-on-don"]),
        new("ufa", "Уфа", "Башкортостан, Россия", 54.7388, 55.9721, ["ufa"]),
        new("krasnoyarsk", "Красноярск", "Красноярский край, Россия", 56.0153, 92.8932, ["krasnoyarsk"]),
        new("voronezh", "Воронеж", "Воронежская обл., Россия", 51.672, 39.1843, ["voronezh", "врн"]),
        new("perm", "Пермь", "Пермский край, Россия", 58.0105, 56.2502, ["perm"]),
        new("volgograd", "Волгоград", "Волгоградская обл., Россия", 48.708, 44.5133, ["volgograd", "сталинград"]),
        new("chelyabinsk", "Челябинск", "Челябинская обл., Россия", 55.1644, 61.4368, ["chelyabinsk", "члб"]),
        new("omsk", "Омск", "Омская обл., Россия", 54.9885, 73.3242, ["omsk"]),
        new("saratov", "Саратов", "Саратовская обл., Россия", 51.5336, 46.0343, ["saratov"]),
        new("tolyatti", "Тольятти", "Самарская обл., Россия", 53.5078, 49.4204, ["tolyatti"]),
        new("izhevsk", "Ижевск", "Удмуртия, Россия", 56.8526, 53.2069, ["izhevsk"]),
        new("barnaul", "Барнаул", "Алтайский край, Россия", 53.3548, 83.7698, ["barnaul"]),
        new("irkutsk", "Иркутск", "Иркутская обл., Россия", 52.2869, 104.305, ["irkutsk"]),
        new("khabarovsk", "Хабаровск", "Хабаровский край, Россия", 48.4802, 135.0719, ["khabarovsk"]),
        new("vladivostok", "Владивосток", "Приморский край, Россия", 43.1155, 131.8855, ["vladivostok", "вдк"]),
        new("kaliningrad", "Калининград", "Калининградская обл., Россия", 54.7104, 20.4522, ["kaliningrad", "кёнигсберг"]),
        new("murmansk", "Мурманск", "Мурманская обл., Россия", 68.9707, 33.075, ["murmansk"]),
        new("arkhangelsk", "Архангельск", "Архангельская обл., Россия", 64.5399, 40.5158, ["arkhangelsk"]),
        new("yaroslavl", "Ярославль", "Ярославская обл., Россия", 57.6261, 39.8845, ["yaroslavl"]),
        new("tula", "Тула", "Тульская обл., Россия", 54.1931, 37.6173, ["tula"]),
        new("tver", "Тверь", "Тверская обл., Россия", 56.8587, 35.9176, ["tver"]),
        new("ryazan", "Рязань", "Рязанская обл., Россия", 54.6292, 39.7364, ["ryazan"]),
        new("kaluga", "Калуга", "Калужская обл., Россия", 54.5138, 36.2612, ["kaluga"]),
        new("vladimir", "Владимир", "Владимирская обл., Россия", 56.1291, 40.4066, ["vladimir"]),
        new("smolensk", "Смоленск", "Смоленская обл., Россия", 54.7826, 32.0453, ["smolensk"]),
        new("pskov", "Псков", "Псковская обл., Россия", 57.8193, 28.3324, ["pskov"]),
        new("minsk", "Минск", "Беларусь", 53.9006, 27.559, ["minsk"]),
        new("almaty", "Алматы", "Казахстан", 43.2389, 76.8897, ["almaty", "алма-ата"]),
        new("astana", "Астана", "Казахстан", 51.1605, 71.4704, ["astana", "нур-султан"]),
        new("kyiv", "Киев", "Украина", 50.4501, 30.5234, ["kyiv", "kiev"]),
        new("tbilisi", "Тбилиси", "Грузия", 41.7151, 44.8271, ["tbilisi"]),
        new("berlin", "Берлин", "Германия", 52.52, 13.405, ["berlin"]),
        new("prague", "Прага", "Чехия", 50.0755, 14.4378, ["prague", "praha"]),
        new("london", "Лондон", "Великобритания", 51.5072, -0.1276, ["london"]),
    ];

    private static readonly Regex CoordRegex = new(
        @"^\s*([+-]?\d+(?:[.,]\d+)?)\s*°?\s*([NSСЮ]?)\s*[,;\s]+\s*([+-]?\d+(?:[.,]\d+)?)\s*°?\s*([EWВЗ]?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static string NormalizeToken(string value) =>
        Regex.Replace(value.Trim().ToLowerInvariant().Replace('ё', 'е'), @"\s+", " ");

    public static (double lat, double lon)? ParseCoordinateSearch(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var m = CoordRegex.Match(query.Trim());
        if (!m.Success) return null;

        if (!double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat))
            return null;
        if (!double.TryParse(m.Groups[3].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
            return null;

        var latHem = m.Groups[2].Value.ToUpperInvariant();
        var lonHem = m.Groups[4].Value.ToUpperInvariant();
        if (latHem is "S" or "Ю") lat = -Math.Abs(lat);
        if (lonHem is "W" or "З") lon = -Math.Abs(lon);

        if (!GeoMath.IsValidCoordinate(lat, lon)) return null;
        return (Math.Round(lat, 6), Math.Round(lon, 6));
    }

    public static List<MapSearchResult> SearchOffline(string query, IReadOnlyList<UrbexObject> objects, int limit = 8)
    {
        var normalized = NormalizeToken(query);
        var results = new List<MapSearchResult>();

        if (string.IsNullOrEmpty(normalized))
        {
            return OfflineCities
                .Where(c => c.PopularRank < 99)
                .OrderBy(c => c.PopularRank)
                .Take(Math.Min(limit, 5))
                .Select(c => new MapSearchResult
                {
                    Id = $"city-{c.Id}",
                    Title = c.Name,
                    Subtitle = c.Region,
                    Lat = c.Lat,
                    Lon = c.Lon,
                    Kind = "city",
                    Source = "local",
                    ZoomLevel = 12,
                })
                .ToList();
        }

        var coord = ParseCoordinateSearch(query);
        if (coord is not null)
        {
            results.Add(new MapSearchResult
            {
                Id = $"coord-{coord.Value.lat}-{coord.Value.lon}",
                Title = string.Create(CultureInfo.InvariantCulture, $"{coord.Value.lat:F5}, {coord.Value.lon:F5}"),
                Subtitle = "Перейти к координатам",
                Lat = coord.Value.lat,
                Lon = coord.Value.lon,
                Kind = "coord",
                Source = "local",
                ZoomLevel = 15,
            });
        }

        var scoredObjects = new List<(int score, MapSearchResult item)>();
        foreach (var obj in objects)
        {
            var titleNorm = NormalizeToken(obj.Title);
            var subNorm = NormalizeToken(obj.Subtype ?? string.Empty);
            var catLabel = Catalogs.Catalogs.CategoryLabels.TryGetValue(obj.Category, out var lbl) ? lbl : obj.Category;
            var catNorm = NormalizeToken(catLabel);
            var score = 0;
            if (titleNorm == normalized) score = 120;
            else if (titleNorm.StartsWith(normalized, StringComparison.Ordinal)) score = 100;
            else if (titleNorm.Contains(normalized, StringComparison.Ordinal)) score = 80;
            else if (subNorm.Contains(normalized, StringComparison.Ordinal) || catNorm.Contains(normalized, StringComparison.Ordinal)) score = 60;

            if (score > 0)
            {
                scoredObjects.Add((score, new MapSearchResult
                {
                    Id = $"obj-{obj.Id}",
                    Title = obj.Title,
                    Subtitle = string.IsNullOrWhiteSpace(obj.Subtype) ? catLabel : $"{catLabel} · {obj.Subtype}",
                    Lat = obj.Lat,
                    Lon = obj.Lon,
                    Kind = "object",
                    Source = "local",
                    ZoomLevel = 16,
                    ObjectId = obj.Id,
                }));
            }
        }

        var scoredCities = new List<(int score, MapSearchResult item)>();
        foreach (var city in OfflineCities)
        {
            var nameNorm = NormalizeToken(city.Name);
            var regionNorm = NormalizeToken(city.Region);
            var aliasesNorm = city.Aliases.Select(NormalizeToken).ToArray();

            var score = 0;
            if (nameNorm == normalized || aliasesNorm.Contains(normalized)) score = 130;
            else if (nameNorm.StartsWith(normalized, StringComparison.Ordinal) || aliasesNorm.Any(a => a.StartsWith(normalized, StringComparison.Ordinal))) score = 105;
            else if (nameNorm.Contains(normalized, StringComparison.Ordinal) || aliasesNorm.Any(a => a.Contains(normalized, StringComparison.Ordinal))) score = 82;
            else if (regionNorm.Contains(normalized, StringComparison.Ordinal)) score = 50;

            if (score > 0)
            {
                scoredCities.Add((score + (city.PopularRank < 99 ? 6 - city.PopularRank : 0), new MapSearchResult
                {
                    Id = $"city-{city.Id}",
                    Title = city.Name,
                    Subtitle = city.Region,
                    Lat = city.Lat,
                    Lon = city.Lon,
                    Kind = "city",
                    Source = "local",
                    ZoomLevel = 12,
                }));
            }
        }

        foreach (var entry in scoredObjects.OrderByDescending(x => x.score).Take(4))
            results.Add(entry.item);

        foreach (var entry in scoredCities.OrderByDescending(x => x.score))
        {
            if (results.Count >= limit) break;
            results.Add(entry.item);
        }

        return results.Take(limit).ToList();
    }

    public static List<MapSearchResult> ParseNominatimJson(string json)
    {
        var list = new List<MapSearchResult>();
        if (string.IsNullOrWhiteSpace(json)) return list;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return list;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("lat", out var latEl) || !item.TryGetProperty("lon", out var lonEl))
                    continue;
                if (!double.TryParse(latEl.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)) continue;
                if (!double.TryParse(lonEl.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon)) continue;
                if (!GeoMath.IsValidCoordinate(lat, lon)) continue;

                var displayName = item.TryGetProperty("display_name", out var dn) ? dn.GetString()?.Trim() ?? string.Empty : string.Empty;
                var explicitName = item.TryGetProperty("name", out var nm) ? nm.GetString()?.Trim() ?? string.Empty : string.Empty;
                var parts = displayName.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
                var title = !string.IsNullOrEmpty(explicitName) ? explicitName : (parts.FirstOrDefault() ?? $"{lat:F4}, {lon:F4}");
                var subtitle = string.Join(", ", parts.Skip(1).Take(3));
                if (string.IsNullOrWhiteSpace(subtitle)) subtitle = "OpenStreetMap";

                var addrType = item.TryGetProperty("addresstype", out var at) ? at.GetString() ?? string.Empty : string.Empty;
                var isCity = addrType is "city" or "town" or "village" or "state" or "region";
                var placeId = item.TryGetProperty("place_id", out var pid) ? pid.ToString() : $"{lat}-{lon}";

                list.Add(new MapSearchResult
                {
                    Id = $"osm-{placeId}",
                    Title = title,
                    Subtitle = subtitle,
                    Lat = Math.Round(lat, 6),
                    Lon = Math.Round(lon, 6),
                    Kind = isCity ? "city" : "place",
                    Source = "online",
                    ZoomLevel = isCity ? 12 : 15,
                });
            }
        }
        catch
        {
            // Ignore malformed responses
        }

        return list;
    }

    public static List<MapSearchResult> MergeResults(IReadOnlyList<MapSearchResult> local, IReadOnlyList<MapSearchResult> online, int limit = 10)
    {
        var merged = new List<MapSearchResult>(local);
        foreach (var remote in online)
        {
            var remoteTitle = NormalizeToken(remote.Title);
            var duplicate = merged.Any(existing =>
                NormalizeToken(existing.Title) == remoteTitle &&
                GeoMath.HaversineDistanceM(existing.Lat, existing.Lon, remote.Lat, remote.Lon) < 15_000.0);
            if (!duplicate) merged.Add(remote);
            if (merged.Count >= limit) break;
        }
        return merged.Take(limit).ToList();
    }

    public static async Task<List<MapSearchResult>> SearchOnlineAsync(string query, HttpClient http, CancellationToken ct = default)
    {
        var trimmed = query.Trim();
        if (trimmed.Length < 2) return [];
        var url = $"https://nominatim.openstreetmap.org/search?format=jsonv2&accept-language=ru&limit=6&q={Uri.EscapeDataString(trimmed)}";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("UrbexT-Desktop", "1.0"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            using var res = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return [];
            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseNominatimJson(body);
        }
        catch
        {
            return [];
        }
    }
}
