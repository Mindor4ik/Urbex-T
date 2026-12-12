using System.Text.Json;
using UrbexT.Core.Data;
using UrbexT.Core.Models;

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
                if (rec is not null && !string.IsNullOrWhiteSpace(rec.Meta.Id))
                    Workspaces.Add(rec);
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

    private void EnsureValidIndex()
    {
        var ids = new HashSet<string>(Workspaces.Select(w => w.Meta.Id), StringComparer.Ordinal);
        if (!ids.Contains(Index.ActiveDbId))
            Index.ActiveDbId = Workspaces[0].Meta.Id;

        Index.MountedDbIds = Index.MountedDbIds.Where(ids.Contains).Distinct(StringComparer.Ordinal).ToList();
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
