using System.Globalization;
using System.Text;
using System.Text.Json;
using UrbexT.Core.Catalogs;
using UrbexT.Core.Data;
using UrbexT.Core.Models;
using UrbexT.Core.Radio;

namespace UrbexT.Core.Storage;

public sealed record ParseUrbexDbResult(
    bool Ok,
    UrbexDbBundle? Bundle,
    List<string> Warnings,
    string? Error,
    string? ErrorCode);

public sealed record MergeStats(int Added, int Updated, int Skipped);
public sealed record MergeResult(UrbexDbPayload Payload, MergeStats Stats);

public static class UrbexDbCodec
{
    public const string FormatId = "urbex-t-db";
    public const string CurrentVersion = "1.0.0";

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Deterministic 64-bit FNV-1a + DJB2 dual-hash matching JS computePayloadChecksum(payload).
    /// </summary>
    public static string ComputePayloadChecksum(UrbexDbPayload payload)
    {
        var canonical = JsonSerializer.Serialize(payload, CompactJson);
        unchecked
        {
            uint h1 = 0x811c9dc5u;
            uint h2 = 5381u;
            foreach (var ch in canonical)
            {
                uint code = ch;
                h1 ^= code;
                h1 *= 0x01000193u;
                h2 = (h2 * 33u) ^ code;
            }
            return $"uxdb-{h1:x8}{h2:x8}";
        }
    }

    public static UrbexDbBundle CreateBundle(UrbexDbPayload payload, string deviceNodeId, long? exportedAt = null)
    {
        var ts = exportedAt ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var sanitized = SanitizeForExport(payload);
        var checksum = ComputePayloadChecksum(sanitized);
        return new UrbexDbBundle
        {
            Manifest = new UrbexDbManifest
            {
                Format = FormatId,
                Version = CurrentVersion,
                ExportedAt = ts,
                DeviceNodeId = string.IsNullOrWhiteSpace(deviceNodeId) ? sanitized.Profile.NodeId : deviceNodeId,
                Checksum = checksum,
                Counts = new UrbexDbCounts
                {
                    Objects = sanitized.Objects.Count,
                    MeshMessages = sanitized.MeshMessages.Count,
                    BaseArticles = sanitized.BaseArticles.Count,
                    ArchiveItems = sanitized.ArchiveItems.Count,
                },
            },
            Payload = sanitized,
        };
    }

    public static string SerializeUrbexDb(UrbexDbPayload payload, string deviceNodeId, long? exportedAt = null)
    {
        var bundle = CreateBundle(payload, deviceNodeId, exportedAt);
        return JsonSerializer.Serialize(bundle, PrettyJson);
    }

    public static UrbexDbPayload SanitizeForExport(UrbexDbPayload src)
    {
        var cloneJson = JsonSerializer.Serialize(src, CompactJson);
        var copy = JsonSerializer.Deserialize<UrbexDbPayload>(cloneJson, CompactJson) ?? new UrbexDbPayload();
        if (copy.Settings.CloudSync is not null)
        {
            copy.Settings.CloudSync.AuthToken = string.Empty;
            copy.Settings.CloudSync.EncryptionPassphrase = string.Empty;
        }
        return copy;
    }

    public static string StripJsonComments(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return string.Empty;
        var start = raw[0] == '\uFEFF' ? 1 : 0;
        var sb = new StringBuilder(raw.Length);
        var inString = false;
        var escaped = false;

        for (var i = start; i < raw.Length;)
        {
            var ch = raw[i];
            var next = i + 1 < raw.Length ? raw[i + 1] : '\0';

            if (inString)
            {
                sb.Append(ch);
                if (escaped) escaped = false;
                else if (ch == '\\') escaped = true;
                else if (ch == '"') inString = false;
                i++;
                continue;
            }

            if (ch == '"')
            {
                inString = true;
                sb.Append(ch);
                i++;
                continue;
            }

            if (ch == '/' && next == '/')
            {
                i += 2;
                while (i < raw.Length && raw[i] != '\n' && raw[i] != '\r') i++;
                continue;
            }

            if (ch == '/' && next == '*')
            {
                i += 2;
                while (i < raw.Length)
                {
                    if (raw[i] == '*' && i + 1 < raw.Length && raw[i + 1] == '/')
                    {
                        i += 2;
                        break;
                    }
                    if (raw[i] == '\n') sb.Append('\n');
                    i++;
                }
                continue;
            }

            sb.Append(ch);
            i++;
        }

        return sb.ToString();
    }

    public static ParseUrbexDbResult ParseAndVerify(string raw)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(StripJsonComments(raw), new JsonDocumentOptions { AllowTrailingCommas = true });
        }
        catch
        {
            return new ParseUrbexDbResult(false, null, [], "Файл повреждён: невалидный формат JSON внутри .urbexdb.", "INVALID_JSON");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("manifest", out var manifestEl) || manifestEl.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("payload", out var payloadEl) || payloadEl.ValueKind != JsonValueKind.Object)
            {
                return new ParseUrbexDbResult(false, null, [], "Некорректная структура контейнера .urbexdb.", "INVALID_SCHEMA");
            }

            var format = GetString(manifestEl, "format");
            if (!string.Equals(format, FormatId, StringComparison.Ordinal))
            {
                return new ParseUrbexDbResult(false, null, [], "Отсутствует заголовок формата urbex-t-db.", "INVALID_SCHEMA");
            }

            var version = GetString(manifestEl, "version") ?? "1.0.0";
            var major = version.Split('.')[0];
            if (major is not ("1" or "2"))
            {
                return new ParseUrbexDbResult(false, null, [], $"Неподдерживаемая версия формата: {version}.", "UNSUPPORTED_VERSION");
            }

            if (!payloadEl.TryGetProperty("objects", out var objectsEl) || objectsEl.ValueKind != JsonValueKind.Array)
            {
                return new ParseUrbexDbResult(false, null, [], "В контейнере .urbexdb отсутствует массив payload.objects.", "INVALID_SCHEMA");
            }

            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var fallback = SeedData.CreateSeedPayload(now);

            var normalizedPayload = new UrbexDbPayload
            {
                Objects = NormalizeObjects(objectsEl, now),
                MeshMessages = payloadEl.TryGetProperty("meshMessages", out var meshEl) && meshEl.ValueKind == JsonValueKind.Array
                    ? NormalizeMeshMessages(meshEl, now) : [],
                BaseArticles = payloadEl.TryGetProperty("baseArticles", out var baseEl) && baseEl.ValueKind == JsonValueKind.Array
                    ? NormalizeBaseArticles(baseEl, now) : [],
                ArchiveItems = payloadEl.TryGetProperty("archiveItems", out var archEl) && archEl.ValueKind == JsonValueKind.Array
                    ? NormalizeArchive(archEl, now) : [],
                Profile = payloadEl.TryGetProperty("profile", out var profEl) && profEl.ValueKind == JsonValueKind.Object
                    ? NormalizeProfile(profEl, fallback.Profile, now) : fallback.Profile,
                Settings = payloadEl.TryGetProperty("settings", out var setEl) && setEl.ValueKind == JsonValueKind.Object
                    ? NormalizeSettings(setEl, fallback.Settings, now) : fallback.Settings,
            };

            var warnings = new List<string>();
            var rawChecksum = (GetString(manifestEl, "checksum") ?? string.Empty).Trim();
            var isManual = string.IsNullOrEmpty(rawChecksum) ||
                string.Equals(rawChecksum, "manual", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rawChecksum, "auto", StringComparison.OrdinalIgnoreCase);

            UrbexDbPayload? rawDeserialized = null;
            try
            {
                rawDeserialized = JsonSerializer.Deserialize<UrbexDbPayload>(payloadEl.GetRawText(), CompactJson);
            }
            catch
            {
                // Hand-authored or legacy payloads with loose field types fall back to normalized checksum comparison.
            }

            var matchesRawChecksum = !isManual && rawDeserialized is not null &&
                string.Equals(rawChecksum, ComputePayloadChecksum(rawDeserialized), StringComparison.Ordinal);
            var normalizedChecksum = ComputePayloadChecksum(normalizedPayload);
            var matchesNormalizedChecksum = !isManual &&
                string.Equals(rawChecksum, normalizedChecksum, StringComparison.Ordinal);

            if (isManual)
            {
                warnings.Add("Импорт ручного шаблона .urbexdb (контрольная сумма пересчитана автоматически).");
            }
            else if (!matchesRawChecksum && !matchesNormalizedChecksum)
            {
                warnings.Add("Контрольная сумма файла отличается от текущей схемы (база из другой версии или изменён файл) — данные нормализованы и хэш пересчитан автоматически.");
            }

            var deviceNodeId = GetString(manifestEl, "deviceNodeId") ?? normalizedPayload.Profile.NodeId;
            var exportedAt = GetLong(manifestEl, "exportedAt") ?? now;
            var bundle = CreateBundle(normalizedPayload, deviceNodeId, exportedAt);
            bundle.Manifest.Version = version;

            return new ParseUrbexDbResult(true, bundle, warnings, null, null);
        }
    }

    public static MergeResult MergePayloads(UrbexDbPayload current, UrbexDbPayload incoming, string strategy)
    {
        var strat = (strategy ?? "keep_newer").Trim().ToLowerInvariant();
        var (objs, oA, oU, oS) = MergeById(current.Objects, incoming.Objects, x => x.Id, x => x.UpdatedAt, strat);
        var (mesh, mA, mU, mS) = MergeById(current.MeshMessages, incoming.MeshMessages, x => x.Id, x => x.Timestamp, strat);
        var (arts, bA, bU, bS) = MergeById(current.BaseArticles, incoming.BaseArticles, x => x.Id, x => x.UpdatedAt, strat);
        var (arch, aA, aU, aS) = MergeById(current.ArchiveItems, incoming.ArchiveItems, x => x.Id, x => x.UpdatedAt, strat);

        var useIncomingProf = strat == "overwrite" || (strat == "keep_newer" && incoming.Profile.UpdatedAt > current.Profile.UpdatedAt);
        var useIncomingSet = strat == "overwrite" || (strat == "keep_newer" && incoming.Settings.UpdatedAt > current.Settings.UpdatedAt);
        var settings = useIncomingSet ? incoming.Settings : current.Settings;
        settings.CloudSync = current.Settings.CloudSync ?? settings.CloudSync;

        return new MergeResult(
            new UrbexDbPayload
            {
                Objects = objs,
                MeshMessages = mesh.OrderBy(m => m.Timestamp).ToList(),
                BaseArticles = arts,
                ArchiveItems = arch,
                Profile = useIncomingProf ? incoming.Profile : current.Profile,
                Settings = settings,
            },
            new MergeStats(oA + mA + bA + aA, oU + mU + bU + aU, oS + mS + bS + aS));
    }

    private static (List<T> merged, int added, int updated, int skipped) MergeById<T>(
        IReadOnlyList<T> existing,
        IReadOnlyList<T> incoming,
        Func<T, string> getId,
        Func<T, long> getTs,
        string strategy)
    {
        var map = new Dictionary<string, T>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var item in existing)
        {
            var id = getId(item);
            if (!map.ContainsKey(id)) order.Add(id);
            map[id] = item;
        }

        int added = 0, updated = 0, skipped = 0;
        foreach (var inc in incoming)
        {
            var id = getId(inc);
            if (!map.TryGetValue(id, out var prev))
            {
                map[id] = inc;
                order.Add(id);
                added++;
                continue;
            }
            if (strategy == "skip_existing") skipped++;
            else if (strategy == "overwrite") { map[id] = inc; updated++; }
            else
            {
                if (getTs(inc) > getTs(prev)) { map[id] = inc; updated++; }
                else skipped++;
            }
        }
        return (order.Select(id => map[id]).ToList(), added, updated, skipped);
    }

    private static List<UrbexObject> NormalizeObjects(JsonElement arr, long now)
    {
        var list = new List<UrbexObject>();
        var idx = 0;
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) { idx++; continue; }
            var title = GetString(el, "title")?.Trim();
            var lat = GetDouble(el, "lat");
            var lon = GetDouble(el, "lon");
            if (string.IsNullOrEmpty(title) || lat is null || lon is null || !double.IsFinite(lat.Value) || !double.IsFinite(lon.Value))
            {
                idx++;
                continue;
            }

            var photos = ExtractPhotoList(el);
            var rawZoneStyle = GetString(el, "zoneStyle");
            var rawZonePattern = GetString(el, "zonePattern");
            var legacyHatched = GetBool(el, "zoneHatched");
            var zonePts = ExtractZone(el);
            var hasZone = zonePts is { Count: >= 3 };

            string? zonePattern = null;
            bool? zoneHatched = null;
            if (rawZonePattern is not null || legacyHatched is not null || hasZone)
            {
                zonePattern = Catalogs.Catalogs.NormalizeZonePattern(rawZonePattern, legacyHatched ?? false);
                zoneHatched = zonePattern is not ("none" or "no_fill");
            }

            string? zoneStyle = null;
            if (rawZoneStyle is not null || hasZone)
            {
                zoneStyle = Catalogs.Catalogs.NormalizeZoneStyle(rawZoneStyle);
            }

            var sec = (GetString(el, "securityLevel") ?? "none").Trim().ToLowerInvariant();
            if (sec is not ("none" or "low" or "medium" or "high")) sec = "none";

            var diff = (GetString(el, "entryDifficulty") ?? "moderate").Trim().ToLowerInvariant();
            if (diff is not ("easy" or "moderate" or "hard" or "technical")) diff = "moderate";

            list.Add(new UrbexObject
            {
                Id = GetString(el, "id")?.Trim() is { Length: > 0 } id ? id : $"obj-manual-{now}-{idx}",
                Title = title,
                Category = Catalogs.Catalogs.NormalizeCategory(GetString(el, "category")),
                Subtype = GetString(el, "subtype")?.Trim() is { Length: > 0 } st ? st : null,
                Icon = Catalogs.Catalogs.NormalizeIcon(GetString(el, "icon")),
                Status = Catalogs.Catalogs.NormalizeStatus(GetString(el, "status")),
                BuildingState = Catalogs.Catalogs.NormalizeBuildingState(GetString(el, "buildingState")),
                Lat = lat.Value,
                Lon = lon.Value,
                ElevationM = (int)Math.Round(GetDouble(el, "elevationM") ?? 0),
                Description = GetString(el, "description")?.Trim() is { Length: > 0 } desc ? desc : "Импортированный объект.",
                AccessNotes = GetString(el, "accessNotes")?.Trim() is { Length: > 0 } acc ? acc : "Подходы уточняются на местности.",
                Hazards = ExtractStringArray(el, "hazards"),
                PhotoUrl = photos.FirstOrDefault(),
                Photos = photos.Count > 0 ? photos : null,
                SecurityLevel = sec,
                EntryDifficulty = diff,
                FloorsOrDepth = GetString(el, "floorsOrDepth")?.Trim() is { Length: > 0 } fd ? fd : null,
                CustomParams = ExtractParams(el),
                Zone = hasZone ? zonePts : null,
                ZoneColor = Catalogs.Catalogs.NormalizeZoneColor(GetString(el, "zoneColor")),
                ZoneStyle = zoneStyle,
                ZonePattern = zonePattern,
                ZoneHatched = zoneHatched,
                CreatedAt = GetLong(el, "createdAt") ?? now,
                UpdatedAt = GetLong(el, "updatedAt") ?? now,
                AuthorNodeId = GetString(el, "authorNodeId")?.Trim() is { Length: > 0 } node ? node : "!manual00",
            });
            idx++;
        }
        return list;
    }

    private static List<string> ExtractPhotoList(JsonElement el)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        void Add(string? s)
        {
            var t = s?.Trim();
            if (!string.IsNullOrEmpty(t) && seen.Add(t)) list.Add(t);
        }
        Add(GetString(el, "photoUrl") ?? GetString(el, "photoUri"));
        foreach (var prop in new[] { "photos", "photoUrls", "photoUris" })
        {
            foreach (var item in ExtractStringArray(el, prop)) Add(item);
        }
        return list;
    }

    private static List<GeoPoint>? ExtractZone(JsonElement el)
    {
        if (!el.TryGetProperty("zone", out var zEl) || zEl.ValueKind != JsonValueKind.Array) return null;
        var pts = new List<GeoPoint>();
        foreach (var pt in zEl.EnumerateArray())
        {
            if (pt.ValueKind != JsonValueKind.Object) continue;
            var lat = GetDouble(pt, "lat");
            var lon = GetDouble(pt, "lon");
            if (lat is not null && lon is not null && double.IsFinite(lat.Value) && double.IsFinite(lon.Value))
                pts.Add(new GeoPoint { Lat = lat.Value, Lon = lon.Value });
        }
        return pts;
    }

    private static List<ObjectParam> ExtractParams(JsonElement el)
    {
        var list = new List<ObjectParam>();
        if (!el.TryGetProperty("customParams", out var pEl) || pEl.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in pEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var k = GetString(item, "key");
            var v = GetString(item, "value");
            if (k is not null && v is not null) list.Add(new ObjectParam { Key = k, Value = v });
        }
        return list;
    }

    private static List<MeshMessage> NormalizeMeshMessages(JsonElement arr, long now)
    {
        var list = new List<MeshMessage>();
        var idx = 0;
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) { idx++; continue; }
            var body = GetString(el, "body");
            if (body is null) { idx++; continue; }
            var kind = (GetString(el, "kind") ?? "text").Trim().ToLowerInvariant();
            if (kind is not ("text" or "position" or "sos")) kind = "text";

            list.Add(new MeshMessage
            {
                Id = GetString(el, "id")?.Trim() is { Length: > 0 } id ? id : $"msg-manual-{now}-{idx}",
                ChannelId = GetString(el, "channelId")?.Trim() is { Length: > 0 } ch ? ch : "ch-primary",
                SenderNodeId = GetString(el, "senderNodeId")?.Trim() is { Length: > 0 } sn ? sn : "!unknown",
                SenderCallsign = GetString(el, "senderCallsign")?.Trim() is { Length: > 0 } cs ? cs : "Узел",
                Kind = kind,
                Body = body,
                Lat = GetDouble(el, "lat"),
                Lon = GetDouble(el, "lon"),
                Timestamp = GetLong(el, "timestamp") ?? now,
                HopLimit = (int)(GetLong(el, "hopLimit") ?? 3),
                Acknowledged = GetBool(el, "acknowledged") ?? false,
                FrameHex = GetString(el, "frameHex") ?? string.Empty,
            });
            idx++;
        }
        return list;
    }

    private static List<BaseArticle> NormalizeBaseArticles(JsonElement arr, long now)
    {
        var list = new List<BaseArticle>();
        var idx = 0;
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) { idx++; continue; }
            var title = GetString(el, "title")?.Trim();
            if (string.IsNullOrEmpty(title)) { idx++; continue; }
            var sec = (GetString(el, "section") ?? "field_note").Trim().ToLowerInvariant().Replace('-', '_');
            if (sec is not ("safety" or "navigation" or "comms" or "architecture" or "field_note")) sec = "field_note";

            list.Add(new BaseArticle
            {
                Id = GetString(el, "id")?.Trim() is { Length: > 0 } id ? id : $"art-manual-{now}-{idx}",
                Title = title,
                Section = sec,
                Summary = GetString(el, "summary") ?? string.Empty,
                Content = GetString(el, "content") ?? string.Empty,
                UpdatedAt = GetLong(el, "updatedAt") ?? now,
                Pinned = GetBool(el, "pinned") ?? false,
            });
            idx++;
        }
        return list;
    }

    private static List<ArchiveItem> NormalizeArchive(JsonElement arr, long now)
    {
        var list = new List<ArchiveItem>();
        var idx = 0;
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind != JsonValueKind.Object) { idx++; continue; }
            var title = GetString(el, "title")?.Trim();
            if (string.IsNullOrEmpty(title)) { idx++; continue; }
            var type = (GetString(el, "type") ?? "note").Trim().ToLowerInvariant();
            if (type is not ("photo" or "video" or "audio" or "note" or "document")) type = "note";

            list.Add(new ArchiveItem
            {
                Id = GetString(el, "id")?.Trim() is { Length: > 0 } id ? id : $"arch-manual-{now}-{idx}",
                Title = title,
                Type = type,
                ObjectId = GetString(el, "objectId")?.Trim() is { Length: > 0 } oid ? oid : null,
                MimeType = GetString(el, "mimeType")?.Trim() is { Length: > 0 } mm ? mm : "text/plain",
                SizeBytes = GetLong(el, "sizeBytes") ?? 0,
                DataUrl = GetString(el, "dataUrl") ?? GetString(el, "contentUri"),
                TextContent = GetString(el, "textContent"),
                Notes = GetString(el, "notes") ?? string.Empty,
                CreatedAt = GetLong(el, "createdAt") ?? now,
                UpdatedAt = GetLong(el, "updatedAt") ?? now,
            });
            idx++;
        }
        return list;
    }

    private static UserProfile NormalizeProfile(JsonElement el, UserProfile fallback, long now)
    {
        var role = (GetString(el, "role") ?? fallback.Role).Trim().ToLowerInvariant();
        if (role is not ("scout" or "cartographer" or "comms" or "archivist")) role = "scout";

        return new UserProfile
        {
            Id = GetString(el, "id")?.Trim() is { Length: > 0 } id ? id : fallback.Id,
            Callsign = GetString(el, "callsign")?.Trim() is { Length: > 0 } cs ? cs : fallback.Callsign,
            NodeId = GetString(el, "nodeId")?.Trim() is { Length: > 0 } nid ? nid : fallback.NodeId,
            Role = role,
            EmergencyContact = GetString(el, "emergencyContact") ?? string.Empty,
            Bio = GetString(el, "bio") ?? string.Empty,
            UpdatedAt = GetLong(el, "updatedAt") ?? now,
        };
    }

    private static AppSettings NormalizeSettings(JsonElement el, AppSettings fallback, long now)
    {
        var rawPower = (GetString(el, "powerProfile") ?? fallback.PowerProfile).Trim().ToLowerInvariant();
        var power = rawPower switch
        {
            "low_power" => "eco",
            "high_accuracy" => "precision",
            "eco" or "balanced" or "precision" or "manual" => rawPower,
            _ => "balanced",
        };

        var fmt = (GetString(el, "coordinateFormat") ?? fallback.CoordinateFormat).Trim().ToLowerInvariant();
        if (fmt is not ("dd" or "dms" or "utm")) fmt = "dd";

        var layer = (GetString(el, "mapLayer") ?? fallback.MapLayer).Trim().ToLowerInvariant().Replace('-', '_');
        if (layer is not ("satellite" or "offline_vector")) layer = "satellite";

        var defaultObjView = (GetString(el, "defaultObjectsView") ?? fallback.DefaultObjectsView).Trim().ToLowerInvariant();
        if (defaultObjView is not ("list" or "compact" or "cards")) defaultObjView = "cards";

        var pdaOrientation = (GetString(el, "pdaOrientation") ?? fallback.PdaOrientation).Trim().ToLowerInvariant();
        if (pdaOrientation is not ("auto" or "portrait" or "landscape")) pdaOrientation = "landscape";

        var radio = el.TryGetProperty("radioChannels", out var rEl) && rEl.ValueKind == JsonValueKind.Array
            ? JsonSerializer.Deserialize<List<RadioChannelPreset>>(rEl.GetRawText(), CompactJson) ?? []
            : [];
        if (radio.Count == 0) radio = RadioTools.CreateDefaultChannels(now);

        var cloudSync = el.TryGetProperty("cloudSync", out var csEl) && csEl.ValueKind == JsonValueKind.Object
            ? NormalizeCloudSync(csEl)
            : fallback.CloudSync;

        var offlineSectors = el.TryGetProperty("offlineSectors", out var osEl) && osEl.ValueKind == JsonValueKind.Array
            ? JsonSerializer.Deserialize<List<OfflineMapSector>>(osEl.GetRawText(), CompactJson) ?? []
            : fallback.OfflineSectors;

        var uiScale = Math.Clamp((int)(GetLong(el, "uiScalePercent") ?? fallback.UiScalePercent), 75, 160);

        return new AppSettings
        {
            Id = "primary",
            PowerProfile = power,
            GpsIntervalMs = (int)(GetLong(el, "gpsIntervalMs") ?? fallback.GpsIntervalMs),
            CoordinateFormat = fmt,
            ImageCacheLimitMb = (int)(GetLong(el, "imageCacheLimitMb") ?? fallback.ImageCacheLimitMb),
            PageSize = (int)(GetLong(el, "pageSize") ?? fallback.PageSize),
            MeshEnabled = GetBool(el, "meshEnabled") ?? fallback.MeshEnabled,
            RadioChannelsTabEnabled = GetBool(el, "radioChannelsTabEnabled") ?? fallback.RadioChannelsTabEnabled,
            MapLayer = layer,
            AutoSyncOnMesh = GetBool(el, "autoSyncOnMesh") ?? fallback.AutoSyncOnMesh,
            LowMemoryMode = GetBool(el, "lowMemoryMode") ?? fallback.LowMemoryMode,
            ShowObjectZones = GetBool(el, "showObjectZones") ?? fallback.ShowObjectZones,
            ShowObjectLabels = GetBool(el, "showObjectLabels") ?? fallback.ShowObjectLabels,
            ShowMapGrid = GetBool(el, "showMapGrid") ?? fallback.ShowMapGrid,
            ShowCompassHud = GetBool(el, "showCompassHud") ?? fallback.ShowCompassHud,
            MapLoadAnimationEnabled = GetBool(el, "mapLoadAnimationEnabled") ?? fallback.MapLoadAnimationEnabled,
            DefaultObjectsView = defaultObjView,
            AutoCenterGps = GetBool(el, "autoCenterGps") ?? fallback.AutoCenterGps,
            KeepScreenAwake = GetBool(el, "keepScreenAwake") ?? fallback.KeepScreenAwake,
            DefaultZoneRadiusM = (int)(GetLong(el, "defaultZoneRadiusM") ?? fallback.DefaultZoneRadiusM),
            HazardProximityAlertM = (int)(GetLong(el, "hazardProximityAlertM") ?? fallback.HazardProximityAlertM),
            ConfirmBeforeDelete = GetBool(el, "confirmBeforeDelete") ?? fallback.ConfirmBeforeDelete,
            HapticFeedback = GetBool(el, "hapticFeedback") ?? fallback.HapticFeedback,
            MaskCoordinatesOnScreen = GetBool(el, "maskCoordinatesOnScreen") ?? fallback.MaskCoordinatesOnScreen,
            PdaModeEnabled = GetBool(el, "pdaModeEnabled") ?? fallback.PdaModeEnabled,
            PdaOrientation = pdaOrientation,
            EditorEnabled = GetBool(el, "editorEnabled") ?? fallback.EditorEnabled,
            RadioChannels = radio,
            CloudSync = cloudSync,
            OfflineSectors = offlineSectors,
            UiScalePercent = uiScale,
            SidebarCollapseEnabled = GetBool(el, "sidebarCollapseEnabled") ?? fallback.SidebarCollapseEnabled,
            ExperimentalReconEnabled = GetBool(el, "experimentalReconEnabled") ?? fallback.ExperimentalReconEnabled,
            ExperimentalReconNoticeDismissed = GetBool(el, "experimentalReconNoticeDismissed") ?? fallback.ExperimentalReconNoticeDismissed,
            ExperimentalModelBuilderEnabled = GetBool(el, "experimentalModelBuilderEnabled") ?? fallback.ExperimentalModelBuilderEnabled,
            ReconDisableAiInScan = GetBool(el, "reconDisableAiInScan") ?? fallback.ReconDisableAiInScan,
            ReconRelaxedCvMode = GetBool(el, "reconRelaxedCvMode") ?? fallback.ReconRelaxedCvMode,
            ReconDetectionMode = NormalizeReconDetectionMode(
                GetString(el, "reconDetectionMode"),
                GetBool(el, "reconDisableAiInScan") ?? fallback.ReconDisableAiInScan,
                GetBool(el, "reconRelaxedCvMode") ?? fallback.ReconRelaxedCvMode),
            ReconBroadAiBlendWeightPercent = NormalizeAiWeightPercent(
                GetLong(el, "reconBroadAiBlendWeightPercent"), fallback.ReconBroadAiBlendWeightPercent, 10, 95, 58),
            ReconDenseAiBlendWeightPercent = NormalizeAiWeightPercent(
                GetLong(el, "reconDenseAiBlendWeightPercent"), fallback.ReconDenseAiBlendWeightPercent, 20, 98, 82),
            UpdatedAt = GetLong(el, "updatedAt") ?? now,
        };
    }

    private static int NormalizeAiWeightPercent(long? raw, int fallback, int min, int max, int defaultValue)
    {
        if (!raw.HasValue || raw.Value <= 0)
            return fallback > 0 ? Math.Clamp(fallback, min, max) : defaultValue;
        return Math.Clamp((int)raw.Value, min, max);
    }

    private static string NormalizeReconDetectionMode(string? raw, bool disableAi, bool relaxedCv)
    {
        var norm = (raw ?? string.Empty).Trim().ToLowerInvariant();
        if (norm is "cv" or "broad_cv_ai" or "ai_dense")
            return norm;
        return (!disableAi && relaxedCv) ? "broad_cv_ai" : "cv";
    }

    private static CloudSyncConfig NormalizeCloudSync(JsonElement el)
    {
        var provider = (GetString(el, "provider") ?? "none").Trim().ToLowerInvariant();
        if (provider is not ("none" or "github_gist" or "webdav" or "custom_http")) provider = "none";

        var conflict = (GetString(el, "conflictStrategy") ?? "keep_newer").Trim().ToLowerInvariant();
        if (conflict is not ("keep_newer" or "overwrite" or "skip_existing")) conflict = "keep_newer";

        var lastStatus = GetString(el, "lastSyncStatus")?.Trim().ToLowerInvariant();

        return new CloudSyncConfig
        {
            Enabled = GetBool(el, "enabled") ?? false,
            Provider = provider,
            AutoSyncOnChange = GetBool(el, "autoSyncOnChange") ?? false,
            AutoSyncIntervalMin = (int)(GetLong(el, "autoSyncIntervalMin") ?? 15),
            WifiOnly = GetBool(el, "wifiOnly") ?? true,
            EncryptBeforeUpload = GetBool(el, "encryptBeforeUpload") ?? true,
            EncryptionPassphrase = GetString(el, "encryptionPassphrase") ?? string.Empty,
            ConflictStrategy = conflict,
            RemoteEndpoint = GetString(el, "remoteEndpoint") ?? string.Empty,
            AuthToken = GetString(el, "authToken") ?? string.Empty,
            Username = GetString(el, "username") ?? string.Empty,
            GistId = GetString(el, "gistId") ?? string.Empty,
            RemoteFileName = GetString(el, "remoteFileName")?.Trim() is { Length: > 0 } rfn ? rfn : "urbex-t-sync.urbexdb",
            LastSyncAt = GetLong(el, "lastSyncAt"),
            LastSyncStatus = lastStatus,
            LastSyncMessage = GetString(el, "lastSyncMessage"),
        };
    }

    private static List<string> ExtractStringArray(JsonElement obj, string prop)
    {
        var list = new List<string>();
        if (!obj.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var s = item.GetString();
                if (s is not null) list.Add(s);
            }
        }
        return list;
    }

    private static string? GetString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static bool? GetBool(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }

    private static double? GetDouble(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var d)) return d;
        if (el.ValueKind == JsonValueKind.String &&
            double.TryParse(el.GetString()?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return null;
    }

    private static long? GetLong(JsonElement obj, string prop)
    {
        if (!obj.TryGetProperty(prop, out var el)) return null;
        if (el.ValueKind == JsonValueKind.Number)
        {
            if (el.TryGetInt64(out var l)) return l;
            if (el.TryGetDouble(out var num) && double.IsFinite(num)) return (long)Math.Round(num);
            return null;
        }
        var d = GetDouble(obj, prop);
        return d is not null && double.IsFinite(d.Value) ? (long)Math.Round(d.Value) : null;
    }
}
