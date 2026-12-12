using System.Text.Json;
using UrbexT.Core.Data;
using UrbexT.Core.Models;
using UrbexT.Core.Radio;

namespace UrbexT.Core.Storage;

public sealed class WorkspaceStateIndex
{
    public string ActiveDbId { get; set; } = "default";
    public List<string> MountedDbIds { get; set; } = ["default"];
}

public sealed class WorkspaceStore
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _baseDir;
    private readonly string _workspacesDir;
    private readonly string _indexPath;
    private readonly string _tilesDir;

    public WorkspaceStateIndex Index { get; private set; } = new();
    public List<DatabaseWorkspaceRecord> Workspaces { get; } = new();

    public WorkspaceStore(string? baseDirectory = null)
    {
        _baseDir = baseDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "UrbexT");
        _workspacesDir = Path.Combine(_baseDir, "workspaces");
        _indexPath = Path.Combine(_baseDir, "workspace-index.json");
        _tilesDir = Path.Combine(_baseDir, "tiles");
    }

    public string TilesDirectory => _tilesDir;

    public void Initialize()
    {
        Directory.CreateDirectory(_baseDir);
        Directory.CreateDirectory(_workspacesDir);
        Directory.CreateDirectory(_tilesDir);

        Workspaces.Clear();
        foreach (var file in Directory.GetFiles(_workspacesDir, "*.json").OrderBy(f => f))
        {
            try
            {
                var raw = File.ReadAllText(file);
                var rec = JsonSerializer.Deserialize<DatabaseWorkspaceRecord>(raw, JsonOpts);
                if (rec is not null && rec.Meta is not null && !string.IsNullOrWhiteSpace(rec.Meta.Id))
                {
                    NormalizeWorkspaceRecord(rec);
                    Workspaces.Add(rec);
                }
            }
            catch
            {
                // Skip unreadable workspace file cleanly
            }
        }

        if (Workspaces.Count == 0)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var def = new DatabaseWorkspaceRecord
            {
                Meta = new DatabaseWorkspaceMeta
                {
                    Id = "default",
                    Name = "Основной сектор",
                    RegionLabel = "Локальная база ПК",
                    Description = "Базовый сектор Urbex-T",
                    CreatedAt = now,
                    UpdatedAt = now,
                },
                Payload = SeedData.CreateSeedPayload(now),
            };
            NormalizeWorkspaceRecord(def);
            Workspaces.Add(def);
            SaveWorkspace(def);
        }

        if (File.Exists(_indexPath))
        {
            try
            {
                var idx = JsonSerializer.Deserialize<WorkspaceStateIndex>(File.ReadAllText(_indexPath), JsonOpts);
                if (idx is not null) Index = idx;
            }
            catch
            {
                Index = new WorkspaceStateIndex();
            }
        }

        EnsureValidIndex();
    }

    private static void NormalizeWorkspaceRecord(DatabaseWorkspaceRecord rec)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        rec.Meta ??= new DatabaseWorkspaceMeta();
        if (string.IsNullOrWhiteSpace(rec.Meta.Id)) rec.Meta.Id = "default";
        if (string.IsNullOrWhiteSpace(rec.Meta.Name)) rec.Meta.Name = "Основной сектор";
        rec.Meta.RegionLabel ??= "Локальная база ПК";
        rec.Meta.Description ??= string.Empty;
        if (rec.Meta.CreatedAt <= 0) rec.Meta.CreatedAt = now;
        if (rec.Meta.UpdatedAt <= 0) rec.Meta.UpdatedAt = now;

        rec.Payload ??= new UrbexDbPayload();
        rec.Payload.Objects ??= [];
        rec.Payload.BaseArticles ??= [];
        rec.Payload.ArchiveItems ??= [];
        rec.Payload.MeshMessages ??= [];
        rec.Payload.Profile ??= new UserProfile();
        if (string.IsNullOrWhiteSpace(rec.Payload.Profile.Id)) rec.Payload.Profile.Id = "local";
        if (string.IsNullOrWhiteSpace(rec.Payload.Profile.NodeId)) rec.Payload.Profile.NodeId = "!a48f20c1";
        if (string.IsNullOrWhiteSpace(rec.Payload.Profile.Callsign)) rec.Payload.Profile.Callsign = "Сокол-1";
        if (string.IsNullOrWhiteSpace(rec.Payload.Profile.Role)) rec.Payload.Profile.Role = "scout";
        rec.Payload.Profile.EmergencyContact ??= string.Empty;
        rec.Payload.Profile.Bio ??= string.Empty;

        rec.Payload.Settings ??= new AppSettings();
        var s = rec.Payload.Settings;
        if (string.IsNullOrWhiteSpace(s.Id)) s.Id = "primary";
        if (s.RadioChannels is null || s.RadioChannels.Count == 0)
            s.RadioChannels = RadioTools.CreateDefaultChannels(now);
        s.OfflineSectors ??= [];
        if (s.UiScalePercent < 75 || s.UiScalePercent > 160) s.UiScalePercent = 100;
        if (s.PageSize <= 0) s.PageSize = 16;
        if (s.ImageCacheLimitMb <= 0) s.ImageCacheLimitMb = 128;
        if (s.GpsIntervalMs <= 0) s.GpsIntervalMs = 10_000;
        if (s.DefaultZoneRadiusM <= 0) s.DefaultZoneRadiusM = 80;
        if (s.HazardProximityAlertM <= 0) s.HazardProximityAlertM = 150;

        var fmt = (s.CoordinateFormat ?? string.Empty).Trim().ToLowerInvariant();
        s.CoordinateFormat = fmt is "dd" or "dms" or "utm" ? fmt : "dd";

        var layer = (s.MapLayer ?? string.Empty).Trim().ToLowerInvariant().Replace('-', '_');
        s.MapLayer = layer is "satellite" or "offline_vector" ? layer : "satellite";

        var defView = (s.DefaultObjectsView ?? string.Empty).Trim().ToLowerInvariant();
        s.DefaultObjectsView = defView is "list" or "compact" or "cards" ? defView : "cards";

        var orient = (s.PdaOrientation ?? string.Empty).Trim().ToLowerInvariant();
        s.PdaOrientation = orient is "auto" or "portrait" or "landscape" ? orient : "landscape";

        var normPower = (s.PowerProfile ?? string.Empty).Trim().ToLowerInvariant();
        s.PowerProfile = normPower switch
        {
            "low_power" => "eco",
            "high_accuracy" => "precision",
            "eco" or "balanced" or "precision" or "manual" => normPower,
            _ => "balanced",
        };
    }

    private void EnsureValidIndex()
    {
        var ids = new HashSet<string>(Workspaces.Select(w => w.Meta.Id), StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(Index.ActiveDbId) || !ids.Contains(Index.ActiveDbId))
            Index.ActiveDbId = Workspaces[0].Meta.Id;

        Index.MountedDbIds = (Index.MountedDbIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id) && ids.Contains(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (!Index.MountedDbIds.Contains(Index.ActiveDbId))
            Index.MountedDbIds.Insert(0, Index.ActiveDbId);

        SaveIndex();
    }

    public DatabaseWorkspaceRecord ActiveWorkspace =>
        Workspaces.FirstOrDefault(w => w.Meta.Id == Index.ActiveDbId) ?? Workspaces[0];

    public List<UrbexObject> GetMountedObjects()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<UrbexObject>();
        foreach (var id in Index.MountedDbIds)
        {
            var ws = Workspaces.FirstOrDefault(w => w.Meta.Id == id);
            if (ws is null) continue;
            foreach (var obj in ws.Payload.Objects)
            {
                if (seen.Add(obj.Id)) list.Add(obj);
            }
        }
        return list;
    }

    public void SaveActiveWorkspace()
    {
        ActiveWorkspace.Meta.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        SaveWorkspace(ActiveWorkspace);
    }

    public void SwitchWorkspace(string dbId)
    {
        if (!Workspaces.Any(w => w.Meta.Id == dbId)) return;
        Index.ActiveDbId = dbId;
        if (!Index.MountedDbIds.Contains(dbId))
            Index.MountedDbIds = [dbId];
        SaveIndex();
    }

    public void ToggleMountWorkspace(string dbId)
    {
        if (!Workspaces.Any(w => w.Meta.Id == dbId) || dbId == Index.ActiveDbId) return;
        if (Index.MountedDbIds.Contains(dbId)) Index.MountedDbIds.Remove(dbId);
        else Index.MountedDbIds.Add(dbId);
        SaveIndex();
    }

    public DatabaseWorkspaceRecord CreateWorkspace(string name, string regionLabel, UrbexDbPayload? initialPayload = null)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var id = $"db-{now:x}";
        var ws = new DatabaseWorkspaceRecord
        {
            Meta = new DatabaseWorkspaceMeta
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(name) ? "Новый сектор" : name.Trim(),
                RegionLabel = string.IsNullOrWhiteSpace(regionLabel) ? "Локальный сектор" : regionLabel.Trim(),
                CreatedAt = now,
                UpdatedAt = now,
            },
            Payload = initialPayload ?? new UrbexDbPayload
            {
                Profile = CloneJson(ActiveWorkspace.Payload.Profile),
                Settings = CloneJson(ActiveWorkspace.Payload.Settings),
            },
        };
        Workspaces.Add(ws);
        SaveWorkspace(ws);
        SwitchWorkspace(id);
        return ws;
    }

    private static T CloneJson<T>(T value) where T : new() =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, JsonOpts), JsonOpts) ?? new T();

    public bool DeleteWorkspace(string dbId)
    {
        if (Workspaces.Count <= 1) return false;
        var ws = Workspaces.FirstOrDefault(w => w.Meta.Id == dbId);
        if (ws is null) return false;
        Workspaces.Remove(ws);
        var path = GetWorkspaceFilePath(dbId);
        if (File.Exists(path)) File.Delete(path);
        EnsureValidIndex();
        return true;
    }

    private void SaveWorkspace(DatabaseWorkspaceRecord ws)
    {
        try
        {
            var target = GetWorkspaceFilePath(ws.Meta.Id);
            var tmp = target + $".{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(ws, JsonOpts));
            File.Move(tmp, target, overwrite: true);
        }
        catch
        {
            // Avoid aborting UI if another instance or AV briefly locks target file
        }
    }

    private void SaveIndex()
    {
        try
        {
            var tmp = _indexPath + $".{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Index, JsonOpts));
            File.Move(tmp, _indexPath, overwrite: true);
        }
        catch
        {
            // Avoid aborting startup if workspace index is momentarily locked
        }
    }

    private string GetWorkspaceFilePath(string dbId)
    {
        var safe = string.Concat(dbId.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));
        if (string.IsNullOrEmpty(safe)) safe = "default";
        return Path.Combine(_workspacesDir, $"{safe}.json");
    }
}
