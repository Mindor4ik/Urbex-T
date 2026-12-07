using UrbexT.Core.Catalogs;
using UrbexT.Core.Data;
using UrbexT.Core.Geo;
using UrbexT.Core.Models;
using UrbexT.Core.Radio;
using UrbexT.Core.Search;
using UrbexT.Core.Storage;

static void AssertTrue(bool cond, string message)
{
    if (!cond) throw new Exception($"ASSERTION FAILED: {message}");
}

static void AssertEqual<T>(T actual, T expected, string message)
{
    if (!EqualityComparer<T>.Default.Equals(actual, expected))
        throw new Exception($"ASSERTION FAILED: {message}. Expected='{expected}', Actual='{actual}'");
}

var tests = new List<(string Name, Action Run)>
{
    ("GeoMath: coordinates DD/DMS/UTM & OPSEC mask", () =>
    {
        var dd = GeoMath.FormatCoordinates(55.75124, 37.61842, "dd");
        AssertTrue(dd.Contains("55.75124° N") && dd.Contains("37.61842° E"), dd);

        var dms = GeoMath.FormatCoordinates(55.75124, 37.61842, "dms");
        AssertTrue(dms.Contains("55°45'"), dms);

        var utm = GeoMath.FormatCoordinates(55.75124, 37.61842, "utm");
        AssertTrue(utm.StartsWith("37"), utm);

        AssertEqual(GeoMath.FormatCoordinates(55.75, 37.61, "dd", maskOnScreen: true), "••.•••••° · ••.•••••° [OPSEC]", "OPSEC mask");
    }),

    ("GeoMath: Mercator screen<->latlon roundtrip & Haversine", () =>
    {
        var (sx, sy) = GeoMath.LatLonToScreen(55.7554, 37.6248, 55.7512, 37.6184, 15, 1200, 800);
        var (lat, lon) = GeoMath.ScreenToLatLon(sx, sy, 55.7512, 37.6184, 15, 1200, 800);
        AssertTrue(Math.Abs(lat - 55.7554) < 0.0001, $"Lat roundtrip {lat}");
        AssertTrue(Math.Abs(lon - 37.6248) < 0.0001, $"Lon roundtrip {lon}");

        var d = GeoMath.HaversineDistanceM(55.7512, 37.6184, 55.7554, 37.6248);
        AssertTrue(d > 500 && d < 700, $"Distance {d}");
    }),

    ("GeoMath: polygon area, perimeter & circle zone generation", () =>
    {
        var circle = GeoMath.BuildZoneCircle(55.75, 37.62, 100, 20);
        AssertEqual(circle.Count, 20, "Circle points");
        var area = GeoMath.ComputePolygonAreaM2(circle);
        AssertTrue(area > 28000 && area < 33000, $"Circle area {area}");
        AssertTrue(GeoMath.ComputePolygonPerimeterM(circle) > 580, "Circle perimeter");
    }),

    ("Catalogs: 16 building states, 96 icons, 16 styles, 15 patterns", () =>
    {
        AssertEqual(Catalogs.BuildingStates.Count, 16, "BuildingStates count");
        AssertEqual(Catalogs.ObjectIcons.Count, 96, "ObjectIcons count");
        AssertEqual(Catalogs.ZoneStyleOrder.Count, 16, "ZoneStyles count");
        AssertEqual(Catalogs.ZonePatternOrder.Count, 15, "ZonePatterns count");
        AssertEqual(Catalogs.NormalizeBuildingState("mothballed"), "mothballed", "Normalize buildingState");
        AssertEqual(Catalogs.NormalizeZoneStyle("double"), "double_line", "Legacy double style");
        AssertEqual(Catalogs.NormalizeZonePattern(null, legacyHatched: true), "hatch", "Legacy zoneHatched");
    }),

    ("UrbexDbCodec: roundtrip serialize & verify checksum", () =>
    {
        var seed = SeedData.CreateSeedPayload(1795000000000L);
        var json = UrbexDbCodec.SerializeUrbexDb(seed, "!a48f20c1", 1795000000000L);
        var res = UrbexDbCodec.ParseAndVerify(json);
        AssertTrue(res.Ok && res.Bundle is not null, res.Error ?? "parse failed");
        AssertEqual(res.Warnings.Count, 0, "Zero warnings on clean roundtrip");
        AssertEqual(res.Bundle!.Payload.Objects.Count, seed.Objects.Count, "Object count");
        AssertEqual(res.Bundle!.Payload.Settings.OfflineSectors[0].CachedAt, seed.Settings.OfflineSectors[0].CachedAt, "OfflineSectors timestamp preserved");
        AssertEqual(res.Bundle!.Payload.Settings.UiScalePercent, 100, "UiScalePercent roundtrip");
        AssertEqual(res.Bundle!.Payload.Settings.SidebarCollapseEnabled, true, "SidebarCollapseEnabled roundtrip");
    }),

    ("UrbexDbCodec: tolerates cross-version checksums, comments & Android fields", () =>
    {
        var legacy = """
        // Comment preserved outside strings: https://example.com/a
        {
          "manifest": {
            "format": "urbex-t-db",
            "version": "2.0.0",
            "checksum": "uxdb-oldversion123",
            "counts": { "objects": 99 }
          },
          "payload": {
            "objects": [
              {
                "title": "Объект Android",
                "lat": 57.1522,
                "lon": 65.5272,
                "elevationM": 76.4,
                "buildingState": "under_demolition",
                "photoUri": "data:image/jpeg;base64,ABC",
                "zoneHatched": true
              }
            ]
          }
        }
        """;
        var res = UrbexDbCodec.ParseAndVerify(legacy);
        AssertTrue(res.Ok && res.Bundle is not null, res.Error ?? "legacy failed");
        var obj = res.Bundle!.Payload.Objects[0];
        AssertEqual(obj.BuildingState, "under_demolition", "BuildingState");
        AssertEqual(obj.PhotoUrl, "data:image/jpeg;base64,ABC", "photoUri compat");
        AssertEqual(obj.ZonePattern, "hatch", "zoneHatched compat");
        AssertEqual(res.Bundle.Manifest.Counts.Objects, 1, "Manifest count corrected");
    }),

    ("UrbexDbCodec: merges payloads cleanly with keep_newer", () =>
    {
        var a = SeedData.CreateSeedPayload(1000);
        var b = SeedData.CreateSeedPayload(2000);
        b.Objects[0].Title = "Обновлено";
        b.Objects[0].UpdatedAt = 5000;
        b.Objects.Add(new UrbexObject { Id = "obj-extra", Title = "Новая точка", Lat = 55.1, Lon = 37.1, CreatedAt = 3000, UpdatedAt = 3000 });
        var merged = UrbexDbCodec.MergePayloads(a, b, "keep_newer");
        AssertTrue(merged.Stats.Added >= 1 && merged.Stats.Updated >= 1, "Merge stats");
        AssertTrue(merged.Payload.Objects.Any(o => o.Title == "Обновлено"), "Updated title");
        AssertTrue(merged.Payload.Objects.Any(o => o.Id == "obj-extra"), "Added object");
    }),

    ("MapSearchEngine: searches coords, Cyrillic aliases & Nominatim", () =>
    {
        var objs = SeedData.CreateSeedPayload().Objects;
        var resCoord = MapSearchEngine.SearchOffline("57.1522, 65.5272", objs);
        AssertEqual(resCoord[0].Kind, "coord", "Coord first");

        var resCity = MapSearchEngine.SearchOffline("Тюмень", objs);
        AssertTrue(resCity.Any(r => r.Title == "Тюмень"), "Offline city Tyumen");

        var resObj = MapSearchEngine.SearchOffline("Градирня", objs);
        AssertTrue(resObj.Any(r => r.Kind == "object"), "Object match");

        var osm = MapSearchEngine.ParseNominatimJson("""[{"place_id":1,"lat":"57.15","lon":"65.53","name":"ЦУМ","display_name":"ЦУМ, Тюмень, Россия","addresstype":"building"}]""");
        AssertEqual(osm.Count, 1, "Nominatim parse");
    }),

    ("RadioTools: normalizes frequency & generates CHIRP CSV", () =>
    {
        AssertEqual(RadioTools.NormalizeFrequencyMhz("446,00625"), "446.00625", "Freq norm");
        AssertTrue(RadioTools.NormalizeFrequencyMhz("9999") is null, "Out of range");
        var csv = RadioTools.ExportChirpCsv(RadioTools.CreateDefaultChannels(1000));
        AssertTrue(csv.Contains("Location,Name,Frequency") && csv.Contains("446.00625"), "CSV export");
    }),

    ("WorkspaceStore: persists workspaces atomically on disk", () =>
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"urbext-test-{Guid.NewGuid():N}");
        try
        {
            var store = new WorkspaceStore(tmpDir);
            store.Initialize();
            AssertEqual(store.Workspaces.Count, 1, "Seed workspace");
            var created = store.CreateWorkspace("Тюмень", "Тюменская обл.");
            AssertEqual(store.Workspaces.Count, 2, "Created workspace");
            AssertEqual(store.ActiveWorkspace.Meta.Id, created.Meta.Id, "Active switched");

            var reload = new WorkspaceStore(tmpDir);
            reload.Initialize();
            AssertEqual(reload.Workspaces.Count, 2, "Persisted count");
            AssertTrue(reload.DeleteWorkspace("default"), "Delete non-active");
            AssertEqual(reload.Workspaces.Count, 1, "Remaining count");
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }),
};

var passed = 0;
foreach (var (name, run) in tests)
{
    run();
    passed++;
    Console.WriteLine($"[PASS] {name}");
}
Console.WriteLine($"All {passed}/{tests.Count} C# core unit tests passed.");
