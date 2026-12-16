using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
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
        new("tyumen", "Тюмень", "Тюменская обл., Россия", 57.1553, 65.5619, ["tyumen", "тмн"]),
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

    private sealed record IndexedCity(
        OfflineCity City,
        string NameNorm,
        string RegionNorm,
        string[] AliasesNorm,
        string[] SearchTerms);

    private static readonly IndexedCity[] CityIndex = BuildCityIndex();

    private static readonly List<MapSearchResult> DefaultPopularCities = OfflineCities
        .Where(c => c.PopularRank < 99)
        .OrderBy(c => c.PopularRank)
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

    private static IndexedCity[] BuildCityIndex()
    {
        var arr = new IndexedCity[OfflineCities.Count];
        for (var i = 0; i < OfflineCities.Count; i++)
        {
            var c = OfflineCities[i];
            var nameNorm = NormalizeToken(c.Name);
            var regionNorm = NormalizeToken(c.Region);
            var aliasesNorm = new string[c.Aliases.Length];
            var terms = new List<string>(1 + c.Aliases.Length) { nameNorm };
            for (var a = 0; a < c.Aliases.Length; a++)
            {
                var an = NormalizeToken(c.Aliases[a]);
                aliasesNorm[a] = an;
                if (!string.IsNullOrEmpty(an)) terms.Add(an);
            }
            arr[i] = new IndexedCity(c, nameNorm, regionNorm, aliasesNorm, terms.ToArray());
        }
        return arr;
    }

    private static readonly Regex CoordRegex = new(
        @"^\s*([+-]?\d+(?:[.,]\d+)?)\s*°?\s*([NSСЮ]?)\s*[,;\s]+\s*([+-]?\d+(?:[.,]\d+)?)\s*°?\s*([EWВЗ]?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex DmsCoordRegex = new(
        @"^\s*([+-]?\d{1,3})\s*[°\s:]\s*(\d{1,2}(?:[.,]\d+)?)\s*(?:['’′\s:]\s*(\d{1,2}(?:[.,]\d+)?)\s*(?:[""”″])?)?\s*([NSСЮ]?)\s*[,;\s]+\s*([+-]?\d{1,3})\s*[°\s:]\s*(\d{1,2}(?:[.,]\d+)?)\s*(?:['’′\s:]\s*(\d{1,2}(?:[.,]\d+)?)\s*(?:[""”″])?)?\s*([EWВЗ]?)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Dictionary<char, char> EnToRuMap = BuildLayoutMap(
        "qwertyuiop[]asdfghjkl;'zxcvbnm,.`",
        "йцукенгшщзхъфывапролджэячсмитьбюё");

    private static readonly Dictionary<char, char> RuToEnMap = BuildLayoutMap(
        "йцукенгшщзхъфывапролджэячсмитьбюё",
        "qwertyuiop[]asdfghjkl;'zxcvbnm,.`");

    private static Dictionary<char, char> BuildLayoutMap(string from, string to)
    {
        var map = new Dictionary<char, char>(from.Length);
        for (var i = 0; i < Math.Min(from.Length, to.Length); i++)
        {
            map[from[i]] = to[i];
        }
        return map;
    }

    private static readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, List<MapSearchResult> Results)> OnlineCache =
        new(StringComparer.OrdinalIgnoreCase);

    private static string NormalizeToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var span = value.AsSpan().Trim();
        var sb = new StringBuilder(span.Length);
        var prevSpace = false;
        foreach (var rawCh in span)
        {
            if (char.IsWhiteSpace(rawCh))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
                continue;
            }
            var ch = char.ToLowerInvariant(rawCh);
            if (ch == 'ё') ch = 'е';
            sb.Append(ch);
            prevSpace = false;
        }
        if (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
        return sb.ToString();
    }

    private static string FlipKeyboardLayout(string normalized)
    {
        if (string.IsNullOrEmpty(normalized)) return string.Empty;
        var hasLatin = false;
        var hasCyrillic = false;
        foreach (var ch in normalized)
        {
            if (ch is >= 'a' and <= 'z') { hasLatin = true; break; }
            if (ch is >= 'а' and <= 'я') { hasCyrillic = true; break; }
        }
        if (!hasLatin && !hasCyrillic) return string.Empty;

        var map = hasLatin ? EnToRuMap : RuToEnMap;
        var sb = new StringBuilder(normalized.Length);
        var changed = false;
        foreach (var ch in normalized)
        {
            if (map.TryGetValue(ch, out var mapped))
            {
                sb.Append(mapped);
                changed = true;
            }
            else
            {
                sb.Append(ch);
            }
        }
        if (!changed) return string.Empty;
        return sb.ToString().Replace('ё', 'е');
    }

    private static string[] SplitTokens(string normalized) =>
        normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static int DamerauLevenshteinBounded(ReadOnlySpan<char> a, ReadOnlySpan<char> b, int maxDist)
    {
        if (Math.Abs(a.Length - b.Length) > maxDist) return maxDist + 1;
        if (a.SequenceEqual(b)) return 0;

        var n = a.Length;
        var m = b.Length;
        if (n == 0) return m;
        if (m == 0) return n;

        var prev2 = new int[m + 1];
        var prev = new int[m + 1];
        var curr = new int[m + 1];

        for (var j = 0; j <= m; j++) prev[j] = j;

        for (var i = 1; i <= n; i++)
        {
            curr[0] = i;
            var rowMin = curr[0];
            for (var j = 1; j <= m; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var val = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                {
                    val = Math.Min(val, prev2[j - 2] + 1);
                }
                curr[j] = val;
                if (val < rowMin) rowMin = val;
            }
            if (rowMin > maxDist) return maxDist + 1;
            (prev2, prev, curr) = (prev, curr, prev2);
        }
        return prev[m];
    }

    private static bool TryFuzzyMatchToken(string token, string candidateText, out int penalty)
    {
        penalty = 0;
        if (token.Length < 4 || string.IsNullOrEmpty(candidateText)) return false;
        var maxDist = token.Length >= 7 ? 2 : 1;
        var words = candidateText.Split([' ', '-', ',', '.', '(', ')', '/'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var w in words)
        {
            if (w.Length < 3) continue;
            // Prefix fuzzy or full word fuzzy
            var target = w.Length > token.Length + 2 ? w[..Math.Min(w.Length, token.Length + 1)] : w;
            var d = DamerauLevenshteinBounded(token, target, maxDist);
            if (d <= maxDist)
            {
                penalty = d * 18;
                return true;
            }
        }
        return false;
    }

    public static (double lat, double lon)? ParseCoordinateSearch(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return null;
        var trimmed = query.Trim();

        var m = CoordRegex.Match(trimmed);
        if (m.Success)
        {
            if (double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) &&
                double.TryParse(m.Groups[3].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon))
            {
                var latHem = m.Groups[2].Value.ToUpperInvariant();
                var lonHem = m.Groups[4].Value.ToUpperInvariant();
                if (latHem is "S" or "Ю") lat = -Math.Abs(lat);
                if (lonHem is "W" or "З") lon = -Math.Abs(lon);

                if (GeoMath.IsValidCoordinate(lat, lon))
                    return (Math.Round(lat, 6), Math.Round(lon, 6));
            }
        }

        // Parse DMS (55°45'20"N 37°37'02"E) and DDM (55°45.33'N 37°37.03'E)
        var dms = DmsCoordRegex.Match(trimmed);
        if (dms.Success)
        {
            static bool TryParseDmsPart(string degS, string minS, string secS, string hemS, bool isLon, out double degOut)
            {
                degOut = 0;
                if (!int.TryParse(degS, NumberStyles.Integer, CultureInfo.InvariantCulture, out var deg)) return false;
                if (!double.TryParse(minS.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var min)) return false;
                var sec = 0.0;
                if (!string.IsNullOrEmpty(secS) &&
                    !double.TryParse(secS.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out sec))
                {
                    return false;
                }

                if (min < 0 || min >= 60.0 || sec < 0 || sec >= 60.0) return false;
                var sign = deg < 0 ? -1.0 : 1.0;
                var val = Math.Abs(deg) + min / 60.0 + sec / 3600.0;
                val *= sign;

                var hem = hemS.ToUpperInvariant();
                if ((!isLon && hem is "S" or "Ю") || (isLon && hem is "W" or "З")) val = -Math.Abs(val);
                else if ((!isLon && hem is "N" or "С") || (isLon && hem is "E" or "В")) val = Math.Abs(val);

                var maxAbs = isLon ? 180.0 : 90.0;
                if (Math.Abs(val) > maxAbs) return false;
                degOut = val;
                return true;
            }

            if (TryParseDmsPart(dms.Groups[1].Value, dms.Groups[2].Value, dms.Groups[3].Value, dms.Groups[4].Value, isLon: false, out var dLat) &&
                TryParseDmsPart(dms.Groups[5].Value, dms.Groups[6].Value, dms.Groups[7].Value, dms.Groups[8].Value, isLon: true, out var dLon) &&
                GeoMath.IsValidCoordinate(dLat, dLon))
            {
                return (Math.Round(dLat, 6), Math.Round(dLon, 6));
            }
        }

        return null;
    }

    public static List<MapSearchResult> SearchOffline(string query, IReadOnlyList<UrbexObject> objects, int limit = 8)
    {
        var normalized = NormalizeToken(query);
        var results = new List<MapSearchResult>(Math.Min(16, Math.Max(1, limit)));

        if (string.IsNullOrEmpty(normalized))
        {
            return DefaultPopularCities.Take(Math.Min(limit, 5)).ToList();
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

        var flipped = FlipKeyboardLayout(normalized);
        var queryVariants = string.IsNullOrEmpty(flipped) || flipped == normalized
            ? new[] { (Query: normalized, Tokens: SplitTokens(normalized), Penalty: 0) }
            : new[]
            {
                (Query: normalized, Tokens: SplitTokens(normalized), Penalty: 0),
                (Query: flipped, Tokens: SplitTokens(flipped), Penalty: 14),
            };

        var scoredObjects = new List<(int score, MapSearchResult item)>();
        foreach (var obj in objects)
        {
            var titleNorm = NormalizeToken(obj.Title);
            var subNorm = NormalizeToken(obj.Subtype ?? string.Empty);
            var catLabel = Catalogs.Catalogs.CategoryLabels.TryGetValue(obj.Category, out var lbl) ? lbl : obj.Category;
            var catNorm = NormalizeToken(catLabel);
            var descNorm = NormalizeToken(obj.Description);
            var accessNorm = NormalizeToken(obj.AccessNotes);

            var bestScore = 0;
            foreach (var qv in queryVariants)
            {
                var q = qv.Query;
                var score = 0;
                if (titleNorm == q) score = 128;
                else if (titleNorm.StartsWith(q, StringComparison.Ordinal)) score = 108;
                else if (titleNorm.Contains(q, StringComparison.Ordinal)) score = 88;
                else if (subNorm.Contains(q, StringComparison.Ordinal) || catNorm.Contains(q, StringComparison.Ordinal)) score = 68;
                else if (descNorm.Contains(q, StringComparison.Ordinal) || accessNorm.Contains(q, StringComparison.Ordinal)) score = 56;
                else if (qv.Tokens.Length >= 2)
                {
                    var allMatched = true;
                    var tokScoreSum = 0;
                    foreach (var tok in qv.Tokens)
                    {
                        if (titleNorm.Contains(tok, StringComparison.Ordinal)) tokScoreSum += 26;
                        else if (subNorm.Contains(tok, StringComparison.Ordinal) || catNorm.Contains(tok, StringComparison.Ordinal)) tokScoreSum += 18;
                        else if (descNorm.Contains(tok, StringComparison.Ordinal) || accessNorm.Contains(tok, StringComparison.Ordinal)) tokScoreSum += 12;
                        else
                        {
                            allMatched = false;
                            break;
                        }
                    }
                    if (allMatched)
                    {
                        score = Math.Min(96, 46 + tokScoreSum);
                    }
                }

                if (score == 0 && TryFuzzyMatchToken(q, titleNorm, out var fPen))
                {
                    score = Math.Max(42, 76 - fPen);
                }

                score = Math.Max(0, score - qv.Penalty);
                if (score > bestScore) bestScore = score;
            }

            if (bestScore > 0)
            {
                scoredObjects.Add((bestScore, new MapSearchResult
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
        foreach (var entry in CityIndex)
        {
            var bestScore = 0;
            foreach (var qv in queryVariants)
            {
                var q = qv.Query;
                var score = 0;
                if (entry.NameNorm == q || Array.IndexOf(entry.AliasesNorm, q) >= 0) score = 132;
                else if (entry.NameNorm.StartsWith(q, StringComparison.Ordinal) || entry.AliasesNorm.Any(a => a.StartsWith(q, StringComparison.Ordinal))) score = 108;
                else if (entry.NameNorm.Contains(q, StringComparison.Ordinal) || entry.AliasesNorm.Any(a => a.Contains(q, StringComparison.Ordinal))) score = 84;
                else if (entry.RegionNorm.Contains(q, StringComparison.Ordinal)) score = 52;
                else
                {
                    foreach (var term in entry.SearchTerms)
                    {
                        if (TryFuzzyMatchToken(q, term, out var fPen))
                        {
                            score = Math.Max(48, 86 - fPen);
                            break;
                        }
                    }
                }

                score = Math.Max(0, score - qv.Penalty);
                if (score > bestScore) bestScore = score;
            }

            if (bestScore > 0)
            {
                var popBonus = entry.City.PopularRank < 99 ? 6 - entry.City.PopularRank : 0;
                scoredCities.Add((bestScore + popBonus, new MapSearchResult
                {
                    Id = $"city-{entry.City.Id}",
                    Title = entry.City.Name,
                    Subtitle = entry.City.Region,
                    Lat = entry.City.Lat,
                    Lon = entry.City.Lon,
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
                Math.Abs(existing.Lat - remote.Lat) <= 0.25 &&
                Math.Abs(existing.Lon - remote.Lon) <= 0.45 &&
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

        var cacheKey = NormalizeToken(trimmed);
        var nowUtc = DateTime.UtcNow;
        if (OnlineCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresUtc > nowUtc)
        {
            return new List<MapSearchResult>(cached.Results);
        }

        var url = $"https://nominatim.openstreetmap.org/search?format=jsonv2&accept-language=ru&limit=6&q={Uri.EscapeDataString(trimmed)}";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("UrbexT-Desktop", "1.0"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            using var res = await http.SendAsync(req, ct).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return [];
            var body = await res.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var parsed = ParseNominatimJson(body);
            if (parsed.Count > 0)
            {
                if (OnlineCache.Count > 250) OnlineCache.Clear();
                OnlineCache[cacheKey] = (nowUtc.AddMinutes(10), parsed);
            }
            return new List<MapSearchResult>(parsed);
        }
        catch
        {
            return [];
        }
    }
}
