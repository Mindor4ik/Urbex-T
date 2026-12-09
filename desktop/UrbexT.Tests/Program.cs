using UrbexT.Core.Catalogs;
using UrbexT.Core.Data;
using UrbexT.Core.Geo;
using UrbexT.Core.Models;
using UrbexT.Core.Radio;
using UrbexT.Core.Recon;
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

    ("SatelliteAnalyzer: detects abandoned rusted/overgrown factory over forest & uniform roof", () =>
    {
        const int w = 256, h = 256;
        var bgra = new byte[w * h * 4];
        var rng = new Random(42);

        // Fill background with dense forest canopy
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                var n = rng.Next(-6, 7);
                bgra[i] = (byte)Math.Clamp(40 + n, 0, 255);     // B
                bgra[i + 1] = (byte)Math.Clamp(98 + n, 0, 255); // G
                bgra[i + 2] = (byte)Math.Clamp(38 + n, 0, 255); // R
                bgra[i + 3] = 255;
            }
        }

        // Draw a clean active uniform warehouse roof at top-left (16..80, 16..64)
        for (var y = 16; y < 64; y++)
        {
            for (var x = 16; x < 80; x++)
            {
                var i = (y * w + x) * 4;
                bgra[i] = 192; bgra[i + 1] = 194; bgra[i + 2] = 196;
            }
        }

        // Draw an abandoned dilapidated factory at bottom-right (136..232, 136..216):
        // rusted metal, broken dark roof voids, weathered concrete beams, and encroaching scrub
        for (var y = 136; y < 216; y++)
        {
            for (var x = 136; x < 232; x++)
            {
                var i = (y * w + x) * 4;
                var cellPattern = ((x / 8) + (y / 8)) % 4;
                byte r, g, b;
                if (cellPattern == 0) { r = 152; g = 74; b = 46; }       // rust roof
                else if (cellPattern == 1) { r = 28; g = 30; b = 29; }   // collapsed dark bay
                else if (cellPattern == 2) { r = 150; g = 148; b = 140; } // weathered concrete
                else { r = 46; g = 114; b = 44; }                        // encroaching vegetation

                bgra[i] = b; bgra[i + 1] = g; bgra[i + 2] = r;
            }
        }

        var patch = new ReconTilePatch(100, 200, w, h, bgra);
        var opts = new ReconScanOptions
        {
            Profile = "all",
            ScanZoom = 16,
            GridTilesSize = 1,
            MinConfidence = 48,
            ExcludeKnownObjects = false,
        };
        var res = SatelliteAnalyzer.AnalyzeTileMosaic([patch], 100, 200, 1, 16, opts);
        AssertTrue(res.Candidates.Count >= 1, $"Expected >=1 candidate, got {res.Candidates.Count}");

        var top = res.Candidates[0];
        // Top candidate center should be inside the abandoned factory region (bottom-right quadrant)
        AssertTrue(top.CropX >= 60 && top.CropY >= 60, $"Top candidate should target factory, crop=({top.CropX},{top.CropY})");
        AssertTrue(top.SignalRust > 0.15 && top.SignalDecay > 0.30, $"Expected rust & decay signals, rust={top.SignalRust}, decay={top.SignalDecay}");
        AssertEqual(top.Polygon.Count, 4, "Candidate polygon");

        var tpl = SatelliteAnalyzer.CandidateToTemplateObject(top, "!a48f20c1", "data:image/png;base64,AAA");
        AssertEqual(tpl.Status, "unverified", "Template status");
        AssertTrue(tpl.PhotoUrl == "data:image/png;base64,AAA", "Template photo attached");

        // Exclusion within 75m suppresses known site
        var known = new List<UrbexObject> { new() { Id = "k1", Lat = top.Lat, Lon = top.Lon } };
        opts.ExcludeKnownObjects = true;
        var resExcluded = SatelliteAnalyzer.AnalyzeTileMosaic([patch], 100, 200, 1, 16, opts, known);
        AssertTrue(!resExcluded.Candidates.Any(c => GeoMath.HaversineDistanceM(c.Lat, c.Lon, top.Lat, top.Lon) < 75), "Known exclusion");
    }),

    ("SatelliteAnalyzer: OSM Overpass parsing & confidence cross-check", () =>
    {
        var q = SatelliteAnalyzer.BuildOverpassQuery(57.10, 65.50, 57.15, 65.58);
        AssertTrue(q.Contains("brownfield") && q.Contains("abandoned"), "Overpass query");

        var json = """
        {
          "elements": [
            { "type": "way", "id": 1, "center": { "lat": 57.1200, "lon": 65.5400 }, "tags": { "name": "Старый кирпичный завод", "landuse": "brownfield", "abandoned": "yes" } },
            { "type": "way", "id": 2, "center": { "lat": 57.1300, "lon": 65.5500 }, "tags": { "name": "Школа №5", "building": "school" } }
          ]
        }
        """;
        var hints = SatelliteAnalyzer.ParseOverpassJson(json);
        AssertEqual(hints.Count, 2, "Parsed OSM hints");
        AssertTrue(hints[0].IsAbandonedOrRuins && !hints[1].IsAbandonedOrRuins && hints[1].IsActiveCivicOrResidential, "OSM classification");

        var cands = new List<ReconCandidate>
        {
            new() { Id = "c1", Lat = 57.1201, Lon = 65.5401, ConfidencePercent = 62 },
            new() { Id = "c2", Lat = 57.1300, Lon = 65.5501, ConfidencePercent = 62 },
        };
        SatelliteAnalyzer.ApplyOsmCrossCheck(cands, hints);
        AssertEqual(cands[0].ConfidencePercent, 80, "Abandoned OSM boost +18");
        AssertTrue(cands[0].OsmBoosted, "OsmBoosted flag");
        AssertEqual(cands[1].ConfidencePercent, 44, "Active school OSM penalty -18");
    }),

    ("AppSettings: experimental recon flags default false and roundtrip .urbexdb", () =>
    {
        var seed = SeedData.CreateSeedPayload(1000);
        AssertTrue(!seed.Settings.ExperimentalReconEnabled, "ExperimentalReconEnabled default false");
        AssertTrue(!seed.Settings.ExperimentalReconNoticeDismissed, "ExperimentalReconNoticeDismissed default false");

        seed.Settings.ExperimentalReconEnabled = true;
        seed.Settings.ExperimentalReconNoticeDismissed = true;
        var json = UrbexDbCodec.SerializeUrbexDb(seed, "!a48f20c1", 2000);
        var parsed = UrbexDbCodec.ParseAndVerify(json);
        AssertTrue(parsed.Ok && parsed.Bundle is not null, "Roundtrip parse");
        AssertTrue(parsed.Bundle!.Payload.Settings.ExperimentalReconEnabled, "ExperimentalReconEnabled persisted");
        AssertTrue(parsed.Bundle.Payload.Settings.ExperimentalReconNoticeDismissed, "ExperimentalReconNoticeDismissed persisted");
    }),

    ("SatelliteAnalyzer: rejects vivid modern blue roof and straight road vs ruins", () =>
    {
        const int w = 256, h = 256;
        var bgra = new byte[w * h * 4];
        var rng = new Random(99);

        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                var n = rng.Next(-5, 6);
                bgra[i] = (byte)Math.Clamp(42 + n, 0, 255);
                bgra[i + 1] = (byte)Math.Clamp(96 + n, 0, 255);
                bgra[i + 2] = (byte)Math.Clamp(39 + n, 0, 255);
                bgra[i + 3] = 255;
            }
        }

        // Straight asphalt highway near top (y = 24..42)
        for (var y = 24; y < 42; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                var isEdgeLine = y == 24 || y == 41;
                bgra[i] = isEdgeLine ? (byte)170 : (byte)76;
                bgra[i + 1] = isEdgeLine ? (byte)172 : (byte)76;
                bgra[i + 2] = isEdgeLine ? (byte)174 : (byte)78;
            }
        }

        // Vivid synthetic blue modern warehouse roof (x=24..88, y=72..120)
        for (var y = 72; y < 120; y++)
        {
            for (var x = 24; x < 88; x++)
            {
                var i = (y * w + x) * 4;
                bgra[i] = 216; bgra[i + 1] = 112; bgra[i + 2] = 28;
            }
        }

        // Ruined rusty factory in bottom-right (x=140..228, y=140..220)
        for (var y = 140; y < 220; y++)
        {
            for (var x = 140; x < 228; x++)
            {
                var i = (y * w + x) * 4;
                var pat = ((x / 6) + (y / 6)) % 4;
                if (pat == 0) { bgra[i] = 44; bgra[i + 1] = 74; bgra[i + 2] = 154; }       // rust
                else if (pat == 1) { bgra[i] = 26; bgra[i + 1] = 28; bgra[i + 2] = 28; }  // dark void
                else if (pat == 2) { bgra[i] = 142; bgra[i + 1] = 150; bgra[i + 2] = 152; } // concrete
                else { bgra[i] = 44; bgra[i + 1] = 112; bgra[i + 2] = 42; }               // scrub
            }
        }

        const int tileX = 44697;
        const int tileY = 20027;
        var patch = new ReconTilePatch(tileX, tileY, w, h, bgra);
        var opts = new ReconScanOptions
        {
            Profile = "all",
            ScanZoom = 16,
            GridTilesSize = 1,
            MinConfidence = 48,
            ExcludeKnownObjects = false,
        };
        var res = SatelliteAnalyzer.AnalyzeTileMosaic([patch], tileX, tileY, 1, 16, opts);
        AssertTrue(res.Candidates.Count >= 1, $"Expected >=1 candidate, got {res.Candidates.Count}");
        var top = res.Candidates[0];
        AssertTrue(top.CropX >= 70 && top.CropY >= 70, $"Top detection should target bottom-right ruins, crop=({top.CropX},{top.CropY})");
        var blueLat = GeoMath.TileYToLat(tileY + 96.0 / 256.0, 16);
        var blueLon = GeoMath.TileXToLon(tileX + 56.0 / 256.0, 16);
        AssertTrue(!res.Candidates.Any(c => GeoMath.HaversineDistanceM(c.Lat, c.Lon, blueLat, blueLon) < 40),
            "Vivid modern blue roof should not be flagged as abandoned");
    }),

    ("SatelliteAnalyzer: handles Z15 large 9x9 tile mosaic & courtyard bridge", () =>
    {
        const int w = 256, h = 256;
        const int grid = 9;
        var forest = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var bi = i * 4;
            forest[bi] = 40; forest[bi + 1] = 95; forest[bi + 2] = 38; forest[bi + 3] = 255;
        }

        var centerBgra = (byte[])forest.Clone();
        for (var y = 64; y < 192; y++)
        {
            for (var x = 64; x < 192; x++)
            {
                var bi = (y * w + x) * 4;
                if (x >= 120 && x < 136)
                {
                    // Shadowed narrow courtyard separating two ruined wings
                    centerBgra[bi] = 34; centerBgra[bi + 1] = 40; centerBgra[bi + 2] = 38;
                }
                else
                {
                    var pat = ((x / 6) + (y / 6)) % 3;
                    if (pat == 0) { centerBgra[bi] = 45; centerBgra[bi + 1] = 75; centerBgra[bi + 2] = 152; }
                    else if (pat == 1) { centerBgra[bi] = 26; centerBgra[bi + 1] = 27; centerBgra[bi + 2] = 27; }
                    else { centerBgra[bi] = 148; centerBgra[bi + 1] = 152; centerBgra[bi + 2] = 154; }
                }
            }
        }

        const int baseTileX = 22348;
        const int baseTileY = 10013;
        var patches = new List<ReconTilePatch>(grid * grid);
        for (var ty = 0; ty < grid; ty++)
        {
            for (var tx = 0; tx < grid; tx++)
            {
                var buf = (tx == 4 && ty == 4) ? centerBgra : forest;
                patches.Add(new ReconTilePatch(baseTileX + tx, baseTileY + ty, w, h, buf));
            }
        }

        var opts = new ReconScanOptions
        {
            Profile = "all",
            ScanZoom = 15,
            GridTilesSize = grid,
            MinConfidence = 48,
            ExcludeKnownObjects = false,
        };
        var res = SatelliteAnalyzer.AnalyzeTileMosaic(patches, baseTileX, baseTileY, grid, 15, opts);
        AssertEqual(res.AnalyzedTilesCount, 81, "81 tiles analyzed");
        AssertEqual(res.GridTilesSize, 9, "Grid 9x9");
        AssertEqual(res.ScanZoom, 15, "ScanZoom Z15");
        AssertTrue(res.CoverageWidthM > 3500, $"Wide Z15 coverage expected, got {res.CoverageWidthM}");
        AssertTrue(res.Candidates.Count >= 1, $"Expected ruin candidate in 9x9 Z15 sector, got {res.Candidates.Count}");
    }),

    ("SatelliteAnalyzer: detects Esri placeholder tiles & extracts crisp Z17->Z18 quadrants", () =>
    {
        var defaultOpts = new ReconScanOptions();
        AssertEqual(defaultOpts.ScanZoom, 18, "Default ScanZoom is max quality Z18");

        // Flat bright grey placeholder tile ("Map data not yet available")
        var placeholder = new byte[256 * 256 * 4];
        for (var i = 0; i < 256 * 256; i++)
        {
            var bi = i * 4;
            placeholder[bi] = 204; placeholder[bi + 1] = 204; placeholder[bi + 2] = 204; placeholder[bi + 3] = 255;
        }
        // Small centered text pixels
        for (var y = 120; y < 136; y++)
        {
            for (var x = 80; x < 176; x++)
            {
                var bi = (y * 256 + x) * 4;
                placeholder[bi] = 120; placeholder[bi + 1] = 120; placeholder[bi + 2] = 120;
            }
        }
        AssertTrue(SatelliteAnalyzer.IsPlaceholderTileBgra(placeholder, 256, 256), "Uniform grey watermark tile detected as placeholder");

        // Build Z17 parent tile with distinct bottom-right quadrant color (subX=1, subY=1)
        var parent = new byte[256 * 256 * 4];
        for (var y = 0; y < 256; y++)
        {
            for (var x = 0; x < 256; x++)
            {
                var bi = (y * 256 + x) * 4;
                var inBr = x >= 128 && y >= 128;
                parent[bi] = inBr ? (byte)45 : (byte)40;
                parent[bi + 1] = inBr ? (byte)80 : (byte)95;
                parent[bi + 2] = inBr ? (byte)165 : (byte)38;
                parent[bi + 3] = 255;
            }
        }
        AssertTrue(!SatelliteAnalyzer.IsPlaceholderTileBgra(parent, 256, 256), "Real multi-quadrant tile not flagged as placeholder");

        var subBr = SatelliteAnalyzer.ExtractSubTileUpscaledBgra(parent, 256, 256, 1, 1, 1);
        AssertEqual(subBr.Length, 256 * 256 * 4, "Upscaled tile size 256x256 BGRA");
        // Center of extracted bottom-right tile should retain exact rust-red pixel values
        var centerIdx = (128 * 256 + 128) * 4;
        AssertTrue(subBr[centerIdx + 2] >= 160 && subBr[centerIdx + 1] <= 85, "Upscaled quadrant matches BR pixel color");
    }),

    ("SatelliteAnalyzer: builds fresh Google & ArcGIS tile URLs and defaults", () =>
    {
        var opts = new ReconScanOptions();
        AssertEqual(opts.SatelliteSource, "google", "Default source google");
        AssertTrue(opts.PreferFreshImagery, "PreferFreshImagery default true");
        AssertEqual(SatelliteAnalyzer.SatelliteSources.Count, 2, "SatelliteSources count");

        var gUrl = SatelliteAnalyzer.BuildSatelliteTileUrl("google", 18, 178543, 81920);
        AssertTrue(gUrl.Contains(".google.com/vt/lyrs=s") && gUrl.Contains("z=18"), gUrl);

        var aUrl = SatelliteAnalyzer.BuildSatelliteTileUrl("arcgis", 18, 178543, 81920);
        AssertTrue(aUrl.Contains("arcgisonline.com") && aUrl.Contains("/tile/18/81920/178543"), aUrl);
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
