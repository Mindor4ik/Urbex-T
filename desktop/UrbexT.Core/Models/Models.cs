using System.Text.Json.Serialization;

namespace UrbexT.Core.Models;

public sealed class GeoPoint
{
    [JsonPropertyName("lat")]
    public double Lat { get; set; }

    [JsonPropertyName("lon")]
    public double Lon { get; set; }
}

public sealed class ObjectParam
{
    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    [JsonPropertyName("value")]
    public string Value { get; set; } = string.Empty;
}

public sealed class UrbexObject
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; set; } = "industrial";

    [JsonPropertyName("subtype")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Subtype { get; set; }

    [JsonPropertyName("icon")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Icon { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = "unverified";

    [JsonPropertyName("buildingState")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BuildingState { get; set; }

    [JsonPropertyName("lat")]
    public double Lat { get; set; }

    [JsonPropertyName("lon")]
    public double Lon { get; set; }

    [JsonPropertyName("elevationM")]
    public int ElevationM { get; set; }

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("accessNotes")]
    public string AccessNotes { get; set; } = string.Empty;

    [JsonPropertyName("hazards")]
    public List<string> Hazards { get; set; } = new();

    [JsonPropertyName("photoUrl")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PhotoUrl { get; set; }

    [JsonPropertyName("photos")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Photos { get; set; }

    [JsonPropertyName("securityLevel")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SecurityLevel { get; set; } = "none";

    [JsonPropertyName("entryDifficulty")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EntryDifficulty { get; set; } = "moderate";

    [JsonPropertyName("floorsOrDepth")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FloorsOrDepth { get; set; }

    [JsonPropertyName("customParams")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<ObjectParam>? CustomParams { get; set; }

    [JsonPropertyName("zone")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<GeoPoint>? Zone { get; set; }

    [JsonPropertyName("zoneColor")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ZoneColor { get; set; }

    [JsonPropertyName("zoneStyle")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ZoneStyle { get; set; }

    [JsonPropertyName("zonePattern")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ZonePattern { get; set; }

    [JsonPropertyName("zoneHatched")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ZoneHatched { get; set; }

    [JsonPropertyName("createdAt")]
    public long CreatedAt { get; set; }

    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }

    [JsonPropertyName("authorNodeId")]
    public string AuthorNodeId { get; set; } = "!a48f20c1";
}

public sealed class MeshMessage
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("channelId")]
    public string ChannelId { get; set; } = "ch-primary";

    [JsonPropertyName("senderNodeId")]
    public string SenderNodeId { get; set; } = "!a48f20c1";

    [JsonPropertyName("senderCallsign")]
    public string SenderCallsign { get; set; } = "Узел";

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "text";

    [JsonPropertyName("body")]
    public string Body { get; set; } = string.Empty;

    [JsonPropertyName("lat")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Lat { get; set; }

    [JsonPropertyName("lon")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Lon { get; set; }

    [JsonPropertyName("timestamp")]
    public long Timestamp { get; set; }

    [JsonPropertyName("hopLimit")]
    public int HopLimit { get; set; } = 3;

    [JsonPropertyName("acknowledged")]
    public bool Acknowledged { get; set; }

    [JsonPropertyName("frameHex")]
    public string FrameHex { get; set; } = string.Empty;
}

public sealed class BaseArticle
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("section")]
    public string Section { get; set; } = "field_note";

    [JsonPropertyName("summary")]
    public string Summary { get; set; } = string.Empty;

    [JsonPropertyName("content")]
    public string Content { get; set; } = string.Empty;

    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }

    [JsonPropertyName("pinned")]
    public bool Pinned { get; set; }
}

public sealed class ArchiveItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; set; } = "note";

    [JsonPropertyName("objectId")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ObjectId { get; set; }

    [JsonPropertyName("mimeType")]
    public string MimeType { get; set; } = "text/plain";

    [JsonPropertyName("sizeBytes")]
    public long SizeBytes { get; set; }

    [JsonPropertyName("dataUrl")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DataUrl { get; set; }

    [JsonPropertyName("textContent")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TextContent { get; set; }

    [JsonPropertyName("notes")]
    public string Notes { get; set; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public long CreatedAt { get; set; }

    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }
}

public sealed class UserProfile
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "local";

    [JsonPropertyName("callsign")]
    public string Callsign { get; set; } = "Сокол-1";

    [JsonPropertyName("nodeId")]
    public string NodeId { get; set; } = "!a48f20c1";

    [JsonPropertyName("role")]
    public string Role { get; set; } = "scout";

    [JsonPropertyName("emergencyContact")]
    public string EmergencyContact { get; set; } = string.Empty;

    [JsonPropertyName("bio")]
    public string Bio { get; set; } = string.Empty;

    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }
}

public sealed class OfflineMapSector
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("centerLat")]
    public double CenterLat { get; set; }

    [JsonPropertyName("centerLon")]
    public double CenterLon { get; set; }

    [JsonPropertyName("radiusKm")]
    public double RadiusKm { get; set; }

    [JsonPropertyName("zoomMin")]
    public int ZoomMin { get; set; } = 11;

    [JsonPropertyName("zoomMax")]
    public int ZoomMax { get; set; } = 17;

    [JsonPropertyName("sizeMb")]
    public double SizeMb { get; set; }

    [JsonPropertyName("cachedAt")]
    public long CachedAt { get; set; }
}

public sealed class RadioChannelPreset
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("rxFreqMhz")]
    public string RxFreqMhz { get; set; } = "446.00625";

    [JsonPropertyName("txFreqMhz")]
    public string TxFreqMhz { get; set; } = "446.00625";

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "NFM";

    [JsonPropertyName("bandwidthKhz")]
    public string BandwidthKhz { get; set; } = "12.5";

    [JsonPropertyName("toneMode")]
    public string ToneMode { get; set; } = "NONE";

    [JsonPropertyName("rxTone")]
    public string RxTone { get; set; } = "88.5";

    [JsonPropertyName("txTone")]
    public string TxTone { get; set; } = "88.5";

    [JsonPropertyName("squelchLevel")]
    public int SquelchLevel { get; set; } = 3;

    [JsonPropertyName("powerLevel")]
    public string PowerLevel { get; set; } = "MID";

    [JsonPropertyName("encryptionType")]
    public string EncryptionType { get; set; } = "NONE";

    [JsonPropertyName("encryptionKey")]
    public string EncryptionKey { get; set; } = string.Empty;

    [JsonPropertyName("txInhibit")]
    public bool TxInhibit { get; set; }

    [JsonPropertyName("notes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Notes { get; set; }

    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }
}

public sealed class CloudSyncConfig
{
    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; }

    [JsonPropertyName("provider")]
    public string Provider { get; set; } = "none";

    [JsonPropertyName("autoSyncOnChange")]
    public bool AutoSyncOnChange { get; set; }

    [JsonPropertyName("autoSyncIntervalMin")]
    public int AutoSyncIntervalMin { get; set; } = 15;

    [JsonPropertyName("wifiOnly")]
    public bool WifiOnly { get; set; } = true;

    [JsonPropertyName("encryptBeforeUpload")]
    public bool EncryptBeforeUpload { get; set; } = true;

    [JsonPropertyName("encryptionPassphrase")]
    public string EncryptionPassphrase { get; set; } = string.Empty;

    [JsonPropertyName("conflictStrategy")]
    public string ConflictStrategy { get; set; } = "keep_newer";

    [JsonPropertyName("remoteEndpoint")]
    public string RemoteEndpoint { get; set; } = string.Empty;

    [JsonPropertyName("authToken")]
    public string AuthToken { get; set; } = string.Empty;

    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("gistId")]
    public string GistId { get; set; } = string.Empty;

    [JsonPropertyName("remoteFileName")]
    public string RemoteFileName { get; set; } = "urbex-t-sync.urbexdb";

    [JsonPropertyName("lastSyncAt")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? LastSyncAt { get; set; }

    [JsonPropertyName("lastSyncStatus")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastSyncStatus { get; set; }

    [JsonPropertyName("lastSyncMessage")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LastSyncMessage { get; set; }
}

public sealed class AppSettings
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "primary";

    [JsonPropertyName("powerProfile")]
    public string PowerProfile { get; set; } = "balanced";

    [JsonPropertyName("gpsIntervalMs")]
    public int GpsIntervalMs { get; set; } = 10_000;

    [JsonPropertyName("coordinateFormat")]
    public string CoordinateFormat { get; set; } = "dd";

    [JsonPropertyName("imageCacheLimitMb")]
    public int ImageCacheLimitMb { get; set; } = 128;

    [JsonPropertyName("pageSize")]
    public int PageSize { get; set; } = 16;

    [JsonPropertyName("meshEnabled")]
    public bool MeshEnabled { get; set; }

    [JsonPropertyName("radioChannelsTabEnabled")]
    public bool RadioChannelsTabEnabled { get; set; } = true;

    [JsonPropertyName("mapLayer")]
    public string MapLayer { get; set; } = "satellite";

    [JsonPropertyName("autoSyncOnMesh")]
    public bool AutoSyncOnMesh { get; set; }

    [JsonPropertyName("lowMemoryMode")]
    public bool LowMemoryMode { get; set; }

    [JsonPropertyName("showObjectZones")]
    public bool ShowObjectZones { get; set; } = true;

    [JsonPropertyName("showObjectLabels")]
    public bool ShowObjectLabels { get; set; } = true;

    [JsonPropertyName("showMapGrid")]
    public bool ShowMapGrid { get; set; } = true;

    [JsonPropertyName("showCompassHud")]
    public bool ShowCompassHud { get; set; } = true;

    [JsonPropertyName("mapLoadAnimationEnabled")]
    public bool MapLoadAnimationEnabled { get; set; } = true;

    [JsonPropertyName("defaultObjectsView")]
    public string DefaultObjectsView { get; set; } = "cards";

    [JsonPropertyName("autoCenterGps")]
    public bool AutoCenterGps { get; set; }

    [JsonPropertyName("keepScreenAwake")]
    public bool KeepScreenAwake { get; set; }

    [JsonPropertyName("defaultZoneRadiusM")]
    public int DefaultZoneRadiusM { get; set; } = 80;

    [JsonPropertyName("hazardProximityAlertM")]
    public int HazardProximityAlertM { get; set; } = 150;

    [JsonPropertyName("confirmBeforeDelete")]
    public bool ConfirmBeforeDelete { get; set; } = true;

    [JsonPropertyName("hapticFeedback")]
    public bool HapticFeedback { get; set; } = true;

    [JsonPropertyName("maskCoordinatesOnScreen")]
    public bool MaskCoordinatesOnScreen { get; set; }

    [JsonPropertyName("pdaModeEnabled")]
    public bool PdaModeEnabled { get; set; }

    [JsonPropertyName("pdaOrientation")]
    public string PdaOrientation { get; set; } = "landscape";

    [JsonPropertyName("editorEnabled")]
    public bool EditorEnabled { get; set; } = true;

    [JsonPropertyName("radioChannels")]
    public List<RadioChannelPreset> RadioChannels { get; set; } = new();

    [JsonPropertyName("cloudSync")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CloudSyncConfig? CloudSync { get; set; }

    [JsonPropertyName("offlineSectors")]
    public List<OfflineMapSector> OfflineSectors { get; set; } = new();

    [JsonPropertyName("uiScalePercent")]
    public int UiScalePercent { get; set; } = 100;

    [JsonPropertyName("sidebarCollapseEnabled")]
    public bool SidebarCollapseEnabled { get; set; } = true;

    [JsonPropertyName("experimentalReconEnabled")]
    public bool ExperimentalReconEnabled { get; set; }

    [JsonPropertyName("experimentalReconNoticeDismissed")]
    public bool ExperimentalReconNoticeDismissed { get; set; }

    [JsonPropertyName("experimentalModelBuilderEnabled")]
    public bool ExperimentalModelBuilderEnabled { get; set; }

    [JsonPropertyName("reconDisableAiInScan")]
    public bool ReconDisableAiInScan { get; set; }

    [JsonPropertyName("reconRelaxedCvMode")]
    public bool ReconRelaxedCvMode { get; set; }

    [JsonPropertyName("reconDetectionMode")]
    public string ReconDetectionMode { get; set; } = "cv"; // cv | broad_cv_ai | ai_dense

    [JsonPropertyName("reconBroadAiBlendWeightPercent")]
    public int ReconBroadAiBlendWeightPercent { get; set; } = 58;

    [JsonPropertyName("reconDenseAiBlendWeightPercent")]
    public int ReconDenseAiBlendWeightPercent { get; set; } = 82;

    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }
}

public sealed class UrbexDbCounts
{
    [JsonPropertyName("objects")]
    public int Objects { get; set; }

    [JsonPropertyName("meshMessages")]
    public int MeshMessages { get; set; }

    [JsonPropertyName("baseArticles")]
    public int BaseArticles { get; set; }

    [JsonPropertyName("archiveItems")]
    public int ArchiveItems { get; set; }
}

public sealed class UrbexDbManifest
{
    [JsonPropertyName("format")]
    public string Format { get; set; } = "urbex-t-db";

    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";

    [JsonPropertyName("exportedAt")]
    public long ExportedAt { get; set; }

    [JsonPropertyName("deviceNodeId")]
    public string DeviceNodeId { get; set; } = "!a48f20c1";

    [JsonPropertyName("checksum")]
    public string Checksum { get; set; } = string.Empty;

    [JsonPropertyName("counts")]
    public UrbexDbCounts Counts { get; set; } = new();
}

public sealed class UrbexDbPayload
{
    [JsonPropertyName("objects")]
    public List<UrbexObject> Objects { get; set; } = new();

    [JsonPropertyName("meshMessages")]
    public List<MeshMessage> MeshMessages { get; set; } = new();

    [JsonPropertyName("baseArticles")]
    public List<BaseArticle> BaseArticles { get; set; } = new();

    [JsonPropertyName("archiveItems")]
    public List<ArchiveItem> ArchiveItems { get; set; } = new();

    [JsonPropertyName("profile")]
    public UserProfile Profile { get; set; } = new();

    [JsonPropertyName("settings")]
    public AppSettings Settings { get; set; } = new();
}

public sealed class UrbexDbBundle
{
    [JsonPropertyName("manifest")]
    public UrbexDbManifest Manifest { get; set; } = new();

    [JsonPropertyName("payload")]
    public UrbexDbPayload Payload { get; set; } = new();
}

public sealed class DatabaseWorkspaceMeta
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "default";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "Основная база";

    [JsonPropertyName("regionLabel")]
    public string RegionLabel { get; set; } = "Локальный сектор";

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("createdAt")]
    public long CreatedAt { get; set; }

    [JsonPropertyName("updatedAt")]
    public long UpdatedAt { get; set; }
}

public sealed class DatabaseWorkspaceRecord
{
    [JsonPropertyName("meta")]
    public DatabaseWorkspaceMeta Meta { get; set; } = new();

    [JsonPropertyName("payload")]
    public UrbexDbPayload Payload { get; set; } = new();
}

public sealed class MapSearchResult
{
    public string Id { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public double Lat { get; set; }
    public double Lon { get; set; }
    public string Kind { get; set; } = "place"; // coord | object | city | place
    public string Source { get; set; } = "local"; // local | online
    public int ZoomLevel { get; set; } = 14;
    public string? ObjectId { get; set; }
}
