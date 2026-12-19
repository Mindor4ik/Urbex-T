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
        AssertTrue(cands[0].ConfidencePercent >= 78 && cands[0].OsmBoosted, $"Expected calibrated abandoned OSM boost >=78, got {cands[0].ConfidencePercent}");
        AssertTrue(cands[1].ConfidencePercent <= 46, $"Expected calibrated urban school OSM penalty <=46, got {cands[1].ConfidencePercent}");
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

    ("SatelliteAnalyzer: rejects fence with bushes & canopy shadows at Z18", () =>
    {
        const int w = 256, h = 256;
        var bgra = new byte[w * h * 4];
        var rng = new Random(77);

        // Dense grass/bushes background with dark foliage shadows
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                var isCanopyShadow = ((x / 5 + y / 4) % 3) == 0;
                if (isCanopyShadow)
                {
                    bgra[bi] = 28; bgra[bi + 1] = 52; bgra[bi + 2] = 26; // green-tinted bush shadow
                }
                else
                {
                    var n = rng.Next(-6, 7);
                    bgra[bi] = (byte)Math.Clamp(38 + n, 0, 255);
                    bgra[bi + 1] = (byte)Math.Clamp(102 + n, 0, 255);
                    bgra[bi + 2] = (byte)Math.Clamp(36 + n, 0, 255);
                }
                bgra[bi + 3] = 255;
            }
        }

        // Long bright grey/concrete fence with posts & adjacent dark shadow strip across y = 124..128
        for (var y = 124; y <= 128; y++)
        {
            for (var x = 24; x < 232; x++)
            {
                var bi = (y * w + x) * 4;
                if (y <= 125)
                {
                    bgra[bi] = 175; bgra[bi + 1] = 178; bgra[bi + 2] = 180; // sunlit fence rail
                }
                else
                {
                    bgra[bi] = 26; bgra[bi + 1] = 28; bgra[bi + 2] = 26;    // fence ground shadow
                }
            }
        }

        var patch = new ReconTilePatch(178788, 80108, w, h, bgra);
        var opts = new ReconScanOptions
        {
            Profile = "all",
            ScanZoom = 18,
            GridTilesSize = 1,
            MinConfidence = 50,
            ExcludeKnownObjects = false,
        };
        var res = SatelliteAnalyzer.AnalyzeTileMosaic([patch], 178788, 80108, 1, 18, opts);
        AssertEqual(res.Candidates.Count, 0, $"Fence with bushes produced {res.Candidates.Count} false positives");
    }),

    ("SatelliteAnalyzer: macro 192/256 grid config, chunked seam analysis & Z18 ROI windows", () =>
    {
        AssertTrue(!SatelliteAnalyzer.IsMacroSectorGrid(25), "25x25 uses direct Z18");
        AssertTrue(SatelliteAnalyzer.IsMacroSectorGrid(192), "192x192 uses macro+Z18");
        var (ovZ192, side192) = SatelliteAnalyzer.GetMacroOverviewConfig(192);
        AssertEqual(ovZ192, 15, "Overview zoom Z15");
        AssertEqual(side192, 24, "192 Z18-equiv maps to 24x24 Z15");

        var (_, side256) = SatelliteAnalyzer.GetMacroOverviewConfig(256);
        AssertEqual(side256, 32, "256 Z18-equiv maps to 32x32 Z15");

        // Test Z18 chunked 14x14 grid with abandoned complex straddling chunk seam (tx=8/9)
        const int w = 256, h = 256, grid = 14;
        var forest = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var bi = i * 4;
            forest[bi] = 40; forest[bi + 1] = 96; forest[bi + 2] = 38; forest[bi + 3] = 255;
        }

        var leftTile = (byte[])forest.Clone();
        var rightTile = (byte[])forest.Clone();
        void PaintRuins(byte[] buf, int x0, int x1)
        {
            for (var y = 80; y < 176; y++)
            {
                for (var x = x0; x < x1; x++)
                {
                    var bi = (y * w + x) * 4;
                    var pat = ((x / 6) + (y / 6)) % 4;
                    if (pat == 0) { buf[bi] = 44; buf[bi + 1] = 74; buf[bi + 2] = 154; }
                    else if (pat == 1) { buf[bi] = 26; buf[bi + 1] = 28; buf[bi + 2] = 28; }
                    else if (pat == 2) { buf[bi] = 148; buf[bi + 1] = 150; buf[bi + 2] = 152; }
                    else { buf[bi] = 44; buf[bi + 1] = 112; buf[bi + 2] = 42; }
                }
            }
        }
        PaintRuins(leftTile, 192, 256);
        PaintRuins(rightTile, 0, 64);

        const int baseTx = 178780, baseTy = 80100;
        var tileDict = new Dictionary<(int tx, int ty), byte[]>(grid * grid);
        for (var ty = 0; ty < grid; ty++)
        {
            for (var tx = 0; tx < grid; tx++)
            {
                var buf = (ty == 6 && tx == 7) ? leftTile : ((ty == 6 && tx == 8) ? rightTile : forest);
                tileDict[(baseTx + tx, baseTy + ty)] = buf;
            }
        }

        var chunkOpts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = grid, MinConfidence = 52, ExcludeKnownObjects = false };
        var res = SatelliteAnalyzer.AnalyzeLargeTileGrid(tileDict, baseTx, baseTy, grid, grid, 18, chunkOpts);
        AssertTrue(res.Candidates.Count >= 1, $"Expected >=1 candidate across chunked 14x14 Z18 grid, got {res.Candidates.Count}");

        var cand = res.Candidates[0];
        var crop = SatelliteAnalyzer.ExtractTilePatchCrop(tileDict, baseTx, baseTy, grid, grid, cand.CropX, cand.CropY, cand.CropW, cand.CropH);
        AssertTrue(crop is not null && crop.Value.Bgra.Length == cand.CropW * cand.CropH * 4, "Extracted Z18 chunk crop");

        var win = SatelliteAnalyzer.GetTargetZ18Window(cand, 1);
        AssertTrue(win.maxTx >= win.minTx && (win.maxTx - win.minTx + 1) <= 5, "Bounded Z18 ROI window width");
        AssertTrue(win.maxTy >= win.minTy && (win.maxTy - win.minTy + 1) <= 5, "Bounded Z18 ROI window height");
    }),

    ("SatelliteAnalyzer: rejects pond water shoreline, dry autumn soil & diagonal fence, detects 45-deg ruins", () =>
    {
        const int w = 256, h = 256;
        var terrain = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                if (x < 96 && y < 96)
                {
                    // Dark pond water with sand shoreline gradient (must not look like collapsed roof void)
                    var isShore = x >= 82 || y >= 82;
                    terrain[bi] = isShore ? (byte)132 : (byte)64;
                    terrain[bi + 1] = isShore ? (byte)138 : (byte)52;
                    terrain[bi + 2] = isShore ? (byte)144 : (byte)34;
                }
                else
                {
                    // Dry autumn dirt / grass field (must not trigger false oxidized rust)
                    terrain[bi] = 74; terrain[bi + 1] = 104; terrain[bi + 2] = 126;
                }
                terrain[bi + 3] = 255;
            }
        }

        // Draw diagonal 1D concrete fence rail + shadow across bottom-right
        for (var d = 40; d < 220; d++)
        {
            var x = d;
            var y = d;
            if (x >= 2 && x < w - 2 && y >= 2 && y < h - 2)
            {
                for (var dy = -1; dy <= 1; dy++)
                {
                    var bi = ((y + dy) * w + x) * 4;
                    if (dy <= 0) { terrain[bi] = 176; terrain[bi + 1] = 178; terrain[bi + 2] = 180; }
                    else { terrain[bi] = 24; terrain[bi + 1] = 26; terrain[bi + 2] = 25; }
                }
            }
        }

        var noisePatch = new ReconTilePatch(178788, 80108, w, h, terrain);
        var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 52, ExcludeKnownObjects = false };
        var cleanRes = SatelliteAnalyzer.AnalyzeTileMosaic([noisePatch], 178788, 80108, 1, 18, opts);
        AssertEqual(cleanRes.Candidates.Count, 0, $"Water/soil/diagonal fence yielded {cleanRes.Candidates.Count} false hits");

        // Now paint a 45-degree rotated abandoned concrete & rusted complex (span ~80px rotated diamond)
        var diagBgra = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var bi = i * 4;
            diagBgra[bi] = 40; diagBgra[bi + 1] = 96; diagBgra[bi + 2] = 38; diagBgra[bi + 3] = 255;
        }
        for (var y = 40; y < 216; y++)
        {
            for (var x = 40; x < 216; x++)
            {
                var u = (x - 128) + (y - 128);
                var v = (x - 128) - (y - 128);
                if (Math.Abs(u) <= 58 && Math.Abs(v) <= 44)
                {
                    var bi = (y * w + x) * 4;
                    var pat = ((Math.Abs(u) / 8) + (Math.Abs(v) / 8)) % 4;
                    if (pat == 0) { diagBgra[bi] = 44; diagBgra[bi + 1] = 74; diagBgra[bi + 2] = 156; }
                    else if (pat == 1) { diagBgra[bi] = 24; diagBgra[bi + 1] = 26; diagBgra[bi + 2] = 26; }
                    else if (pat == 2) { diagBgra[bi] = 148; diagBgra[bi + 1] = 150; diagBgra[bi + 2] = 152; }
                    else { diagBgra[bi] = 42; diagBgra[bi + 1] = 110; diagBgra[bi + 2] = 40; }
                }
            }
        }

        var diagRes = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(178788, 80108, w, h, diagBgra)], 178788, 80108, 1, 18, opts);
        AssertTrue(diagRes.Candidates.Count >= 1, $"Expected 45-deg rotated ruins to be detected, got {diagRes.Candidates.Count}");

        // Dual-source verification: matching alternate tile boosts confidence, empty forest tile penalizes
        var targetCand = diagRes.Candidates[0];
        var altConfirm = new Dictionary<(int, int), byte[]> { [(178788, 80108)] = diagBgra };
        var vOk = SatelliteAnalyzer.VerifyCandidateOnAlternateSource(targetCand, altConfirm, 178788, 80108, 1, 1, 18, opts);
        AssertTrue(vOk.Confirmed && vOk.ConfidenceDelta > 0, $"Expected dual-source confirmation, delta={vOk.ConfidenceDelta}");

        var altForest = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var bi = i * 4;
            altForest[bi] = 40; altForest[bi + 1] = 98; altForest[bi + 2] = 38; altForest[bi + 3] = 255;
        }
        var altReject = new Dictionary<(int, int), byte[]> { [(178788, 80108)] = altForest };
        var vNo = SatelliteAnalyzer.VerifyCandidateOnAlternateSource(targetCand, altReject, 178788, 80108, 1, 1, 18, opts);
        AssertTrue(!vNo.Confirmed && vNo.ConfidenceDelta < 0, $"Expected dual-source penalty on clean forest, delta={vNo.ConfidenceDelta}");

        // Verify candidate BoxRel bounds lie cleanly within normalized [0, 1] crop space
        AssertTrue(targetCand.BoxRelX is >= 0.04 and <= 0.86, $"BoxRelX out of range: {targetCand.BoxRelX}");
        AssertTrue(targetCand.BoxRelY is >= 0.04 and <= 0.86, $"BoxRelY out of range: {targetCand.BoxRelY}");
        AssertTrue(targetCand.BoxRelW is >= 0.10 and <= 0.92 && targetCand.BoxRelX + targetCand.BoxRelW <= 0.97, "BoxRelW out of range");
        AssertTrue(targetCand.BoxRelH is >= 0.10 and <= 0.92 && targetCand.BoxRelY + targetCand.BoxRelH <= 0.97, "BoxRelH out of range");
    }),

    ("SatelliteAnalyzer: suppresses uniform suburban sprawl & plowed field furrows", () =>
    {
        const int w = 256, h = 256;
        var suburb = new byte[w * h * 4];
        // Dense grid of identical intact grey/dark-slate suburban houses separated by lawns
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                var inHouse = (x % 32) is >= 4 and <= 20 && (y % 32) is >= 4 and <= 20;
                if (inHouse)
                {
                    suburb[bi] = 148; suburb[bi + 1] = 150; suburb[bi + 2] = 152;
                }
                else
                {
                    suburb[bi] = 44; suburb[bi + 1] = 104; suburb[bi + 2] = 42;
                }
                suburb[bi + 3] = 255;
            }
        }
        var strictOpts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 60, ExcludeKnownObjects = false };
        var subRes = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(178788, 80108, w, h, suburb)], 178788, 80108, 1, 18, strictOpts);
        AssertEqual(subRes.Candidates.Count, 0, $"Uniform suburban grid produced {subRes.Candidates.Count} false hits");

        // Parallel horizontal plowed field furrows with zero 2D corners
        var field = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            var isFurrow = (y % 6) < 2;
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                field[bi] = isFurrow ? (byte)52 : (byte)96;
                field[bi + 1] = isFurrow ? (byte)64 : (byte)112;
                field[bi + 2] = isFurrow ? (byte)76 : (byte)128;
                field[bi + 3] = 255;
            }
        }
        var fieldRes = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(178788, 80108, w, h, field)], 178788, 80108, 1, 18, strictOpts);
        AssertEqual(fieldRes.Candidates.Count, 0, $"Plowed field furrows produced {fieldRes.Candidates.Count} false hits");
    }),

    ("SatelliteAnalyzer: detects realistic JPEG-blurred concrete/tar ruins without synthetic rust & rejects intact HVAC roof", () =>
    {
        const int w = 256, h = 256;
        static byte[] BlurOnce(byte[] src, int bw, int bh)
        {
            var outBuf = (byte[])src.Clone();
            for (var y = 1; y < bh - 1; y++)
            {
                for (var x = 1; x < bw - 1; x++)
                {
                    for (var c = 0; c < 3; c++)
                    {
                        var sum = src[(y * bw + x) * 4 + c] * 4
                            + src[((y - 1) * bw + x) * 4 + c]
                            + src[((y + 1) * bw + x) * 4 + c]
                            + src[(y * bw + x - 1) * 4 + c]
                            + src[(y * bw + x + 1) * 4 + c];
                        outBuf[(y * bw + x) * 4 + c] = (byte)(sum >> 3);
                    }
                }
            }
            return outBuf;
        }

        // Weathered tar/concrete factory with dark roof holes + partial weeds (NO synthetic bright red rust)
        var rng = new Random(101);
        var factory = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var n = rng.Next(-7, 8);
            var bi = i * 4;
            factory[bi] = (byte)Math.Clamp(86 + n, 0, 255);
            factory[bi + 1] = (byte)Math.Clamp(94 + n, 0, 255);
            factory[bi + 2] = (byte)Math.Clamp(92 + n, 0, 255);
            factory[bi + 3] = 255;
        }
        for (var y = 68; y < 156; y++)
        {
            for (var x = 72; x < 184; x++)
            {
                var bi = (y * w + x) * 4;
                var n = rng.Next(-8, 9);
                var isRib = (x % 14) < 2;
                factory[bi] = (byte)Math.Clamp((isRib ? 122 : 92) + n, 0, 255);
                factory[bi + 1] = (byte)Math.Clamp((isRib ? 128 : 98) + n, 0, 255);
                factory[bi + 2] = (byte)Math.Clamp((isRib ? 134 : 104) + n, 0, 255);
            }
        }
        foreach (var (hx, hy, hw, hh) in new[] { (86, 82, 22, 18), (132, 92, 26, 20), (104, 120, 24, 18) })
        {
            for (var y = hy; y < hy + hh; y++)
            {
                for (var x = hx; x < hx + hw; x++)
                {
                    var bi = (y * w + x) * 4;
                    var n = rng.Next(-5, 6);
                    factory[bi] = (byte)Math.Clamp(38 + n, 0, 255);
                    factory[bi + 1] = (byte)Math.Clamp(42 + n, 0, 255);
                    factory[bi + 2] = (byte)Math.Clamp(44 + n, 0, 255);
                }
            }
        }
        for (var y = 110; y < 140; y++)
        {
            for (var x = 145; x < 175; x++)
            {
                if ((x + y) % 3 == 0) continue;
                var bi = (y * w + x) * 4;
                factory[bi] = 48; factory[bi + 1] = 88; factory[bi + 2] = 56;
            }
        }
        for (var y = 156; y < 162; y++)
        {
            for (var x = 74; x < 186; x++)
            {
                var bi = (y * w + x) * 4;
                factory[bi] = 34; factory[bi + 1] = 38; factory[bi + 2] = 38;
            }
        }

        var strictOpts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 60, ExcludeKnownObjects = false };
        var facRes = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(178788, 80108, w, h, BlurOnce(factory, w, h))], 178788, 80108, 1, 18, strictOpts);
        AssertTrue(facRes.Candidates.Count >= 1 && facRes.Candidates[0].ConfidencePercent >= 65,
            $"Expected realistic concrete/tar factory to be detected >=65%, got count={facRes.Candidates.Count}");

        // Active intact flat modern apartment/mall roof with small HVAC boxes should remain suppressed
        var apt = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var bi = i * 4;
            var n = rng.Next(-4, 5);
            apt[bi] = (byte)Math.Clamp(76 + n, 0, 255);
            apt[bi + 1] = (byte)Math.Clamp(82 + n, 0, 255);
            apt[bi + 2] = (byte)Math.Clamp(78 + n, 0, 255);
            apt[bi + 3] = 255;
        }
        for (var y = 96; y < 144; y++)
        {
            for (var x = 64; x < 192; x++)
            {
                var bi = (y * w + x) * 4;
                var n = rng.Next(-3, 4);
                apt[bi] = (byte)Math.Clamp(168 + n, 0, 255);
                apt[bi + 1] = (byte)Math.Clamp(170 + n, 0, 255);
                apt[bi + 2] = (byte)Math.Clamp(172 + n, 0, 255);
            }
        }
        foreach (var hx in new[] { 84, 124, 164 })
        {
            for (var y = 114; y < 118; y++)
            {
                for (var x = hx; x < hx + 4; x++)
                {
                    var bi = (y * w + x) * 4;
                    apt[bi] = 56; apt[bi + 1] = 58; apt[bi + 2] = 60;
                }
            }
        }
        var aptRes = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(178788, 80108, w, h, BlurOnce(apt, w, h))], 178788, 80108, 1, 18, strictOpts);
        AssertEqual(aptRes.Candidates.Count, 0, $"Active flat HVAC roof produced {aptRes.Candidates.Count} false hits");
    }),

    ("SatelliteAnalyzer: 32x32 large macro grid scan bounds heatmap cells cleanly", () =>
    {
        const int w = 256, h = 256;
        var forestTile = new byte[w * h * 4];
        var ruinTile = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var bi = i * 4;
            forestTile[bi] = 36; forestTile[bi + 1] = 92; forestTile[bi + 2] = 38; forestTile[bi + 3] = 255;
            ruinTile[bi] = 36; ruinTile[bi + 1] = 92; ruinTile[bi + 2] = 38; ruinTile[bi + 3] = 255;
        }
        for (var y = 64; y < 192; y++)
        {
            for (var x = 64; x < 192; x++)
            {
                var bi = (y * w + x) * 4;
                var pat = ((x / 8) + (y / 8)) % 3;
                if (pat == 0) { ruinTile[bi] = 148; ruinTile[bi + 1] = 146; ruinTile[bi + 2] = 142; }
                else if (pat == 1) { ruinTile[bi] = 28; ruinTile[bi + 1] = 30; ruinTile[bi + 2] = 32; }
                else { ruinTile[bi] = 44; ruinTile[bi + 1] = 74; ruinTile[bi + 2] = 146; }
            }
        }

        const int minTx = 19800, minTy = 10200, side = 32;
        var map = new Dictionary<(int tx, int ty), byte[]>(side * side);
        for (var ty = 0; ty < side; ty++)
        {
            for (var tx = 0; tx < side; tx++)
            {
                var isRuin = (tx % 6 == 2 && ty % 6 == 2);
                map[(minTx + tx, minTy + ty)] = isRuin ? ruinTile : forestTile;
            }
        }

        var macroOpts = new ReconScanOptions { Profile = "all", ScanZoom = 15, GridTilesSize = 32, MinConfidence = 36, ExcludeKnownObjects = false };
        var res = SatelliteAnalyzer.AnalyzeLargeTileGrid(map, minTx, minTy, side, side, 15, macroOpts, maxCandidates: 64);
        AssertTrue(res.Candidates.Count >= 1 && res.Candidates.Count <= 64, $"Expected bounded macro candidates, got {res.Candidates.Count}");
        AssertTrue(res.HeatmapCells.Count <= SatelliteAnalyzer.MaxHeatmapCells, $"Expected bounded heatmap <= {SatelliteAnalyzer.MaxHeatmapCells}, got {res.HeatmapCells.Count}");
    }),
    ("24. Edge-aligned macro candidate never throws Math.Clamp float precision ArgumentException", () =>
    {
        const int tileW = 256, tileH = 256;
        var edgeTile = new byte[tileW * tileH * 4];
        for (var y = 0; y < tileH; y++)
        {
            for (var x = 0; x < tileW; x++)
            {
                var bi = (y * tileW + x) * 4;
                var inEdgeStructure = x >= 216 && y >= 216;
                if (inEdgeStructure)
                {
                    var pat = ((x / 8) + (y / 8)) % 3;
                    if (pat == 0) { edgeTile[bi] = 150; edgeTile[bi + 1] = 148; edgeTile[bi + 2] = 144; }
                    else if (pat == 1) { edgeTile[bi] = 28; edgeTile[bi + 1] = 30; edgeTile[bi + 2] = 32; }
                    else { edgeTile[bi] = 44; edgeTile[bi + 1] = 74; edgeTile[bi + 2] = 148; }
                }
                else
                {
                    edgeTile[bi] = 38; edgeTile[bi + 1] = 94; edgeTile[bi + 2] = 38;
                }
                edgeTile[bi + 3] = 255;
            }
        }
        var edgeRes = SatelliteAnalyzer.AnalyzeTileMosaicRect(
            [new ReconTilePatch(100, 100, tileW, tileH, edgeTile)],
            100, 100, 1, 1, 16,
            new ReconScanOptions { Profile = "all", ScanZoom = 16, GridTilesSize = 1, MinConfidence = 30, ExcludeKnownObjects = false });
        foreach (var c in edgeRes.Candidates)
        {
            AssertTrue(c.BoxRelX >= 0.04 && c.BoxRelX <= 0.82, $"Expected BoxRelX in range, got {c.BoxRelX}");
            AssertTrue(c.BoxRelW >= 0.10 && c.BoxRelX + c.BoxRelW <= 0.97, $"Expected BoxRelX+W bounded, got {c.BoxRelX + c.BoxRelW}");
        }
    }),
    ("25. Overpass prefix tags (abandoned:*, disused:*) & rural house leniency vs dense city", () =>
    {
        var query = SatelliteAnalyzer.BuildOverpassQuery(56.10, 60.10, 56.20, 60.20);
        AssertTrue(query.Contains("out center tags 1500;"), "Expected Overpass limit 1500");
        AssertTrue(query.Contains("abandoned|disused|ruins"), "Expected prefix regex query for colon tags");

        var json = """
        {
          "elements": [
            { "type": "way", "id": 10, "center": { "lat": 56.1100, "lon": 60.1100 }, "tags": { "name": "Старый коровник", "abandoned:building": "farm_auxiliary" } },
            { "type": "way", "id": 11, "center": { "lat": 56.1200, "lon": 60.1200 }, "tags": { "building": "house" } },
            { "type": "way", "id": 12, "center": { "lat": 56.1500, "lon": 60.1500 }, "tags": { "building": "apartments" } },
            { "type": "way", "id": 13, "center": { "lat": 56.1505, "lon": 60.1505 }, "tags": { "building": "school" } },
            { "type": "way", "id": 14, "center": { "lat": 56.1510, "lon": 60.1510 }, "tags": { "building": "house" } },
            { "type": "way", "id": 15, "center": { "lat": 56.1512, "lon": 60.1512 }, "tags": { "building": "commercial" } },
            { "type": "way", "id": 16, "center": { "lat": 56.1515, "lon": 60.1515 }, "tags": { "building": "office" } }
          ]
        }
        """;
        var hints = SatelliteAnalyzer.ParseOverpassJson(json);
        AssertEqual(hints.Count, 7, "Parsed 7 OSM elements");
        AssertTrue(hints[0].IsAbandonedOrRuins, "abandoned:building prefix should count as abandoned");
        AssertTrue(!hints[1].IsDenseUrbanCivic && hints[1].IsActiveCivicOrResidential, "Standalone rural house should not be dense urban");
        AssertTrue(hints[2].IsDenseUrbanCivic, "Apartments flagged as dense urban civic");

        var ruralCand = new ReconCandidate { Id = "r1", Lat = 56.1201, Lon = 60.1201, ConfidencePercent = 64 };
        var urbanCand = new ReconCandidate { Id = "u1", Lat = 56.1501, Lon = 60.1501, ConfidencePercent = 64 };
        var abCand = new ReconCandidate { Id = "a1", Lat = 56.1101, Lon = 60.1101, ConfidencePercent = 64 };
        SatelliteAnalyzer.ApplyOsmCrossCheck([abCand, ruralCand, urbanCand], hints);

        AssertTrue(abCand.OsmBoosted && abCand.ConfidencePercent >= 80, $"Abandoned prefix tag boost={abCand.ConfidencePercent}");
        AssertTrue(ruralCand.ConfidencePercent >= 58, $"Rural isolated house penalty should be gentle (-4 logit), got {ruralCand.ConfidencePercent}");
        AssertTrue(urbanCand.ConfidencePercent <= 48, $"Dense urban civic cluster penalty should be strong (-18 logit), got {urbanCand.ConfidencePercent}");
    }),
    ("26. Winter snow cover suppresses false hits while dark underexposed ruins still normalize & detect", () =>
    {
        const int w = 256, h = 256;
        var snowTile = new byte[w * h * 4];
        var rng = new Random(17);
        // Snowy winter landscape + dark snow-capped barns (bright neutral L >= 200, low chroma)
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                var inRoof = x is >= 64 and < 176 && y is >= 64 and < 144;
                var v = inRoof ? 228 + rng.Next(-6, 7) : 206 + rng.Next(-8, 9);
                snowTile[bi] = (byte)Math.Clamp(v + 4, 0, 255);
                snowTile[bi + 1] = (byte)Math.Clamp(v, 0, 255);
                snowTile[bi + 2] = (byte)Math.Clamp(v - 4, 0, 255);
                snowTile[bi + 3] = 255;
            }
        }
        var winterOpts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 50, ExcludeKnownObjects = false };
        var winterRes = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(100, 100, w, h, snowTile)], 100, 100, 1, 18, winterOpts);
        AssertTrue(winterRes.SnowCoverageFrac > 0.65 && winterRes.IsWinterScene, $"Expected winter snow scene flag, frac={winterRes.SnowCoverageFrac}");
        AssertEqual(winterRes.Candidates.Count, 0, $"Snowy winter roofs produced {winterRes.Candidates.Count} false hits");

        // Underexposed dim evening scene (all pixel values compressed into low range ~35..135)
        var dimTile = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                dimTile[bi] = 32; dimTile[bi + 1] = 68; dimTile[bi + 2] = 30; dimTile[bi + 3] = 255;
            }
        }
        for (var y = 72; y < 184; y++)
        {
            for (var x = 72; x < 184; x++)
            {
                var bi = (y * w + x) * 4;
                var pat = ((x / 8) + (y / 8)) % 4;
                if (pat == 0) { dimTile[bi] = 34; dimTile[bi + 1] = 52; dimTile[bi + 2] = 104; }       // dim rust
                else if (pat == 1) { dimTile[bi] = 18; dimTile[bi + 1] = 20; dimTile[bi + 2] = 20; }   // collapsed bay
                else if (pat == 2) { dimTile[bi] = 98; dimTile[bi + 1] = 102; dimTile[bi + 2] = 104; } // dim concrete
                else { dimTile[bi] = 32; dimTile[bi + 1] = 74; dimTile[bi + 2] = 32; }                 // encroaching scrub
            }
        }
        var dimRes = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(100, 100, w, h, dimTile)], 100, 100, 1, 18, winterOpts);
        AssertTrue(dimRes.Candidates.Count >= 1, $"Expected P5-P95 luminance stretch to detect dim ruins, got {dimRes.Candidates.Count}");
    }),
    ("27. Upscaled fallback tile propagation sets UsedUpscaledFallback and lowers calibrated score", () =>
    {
        const int w = 256, h = 256;
        var ruins = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                if (x is >= 64 and < 192 && y is >= 64 and < 192)
                {
                    var pat = ((x / 8) + (y / 8)) % 3;
                    if (pat == 0) { ruins[bi] = 44; ruins[bi + 1] = 74; ruins[bi + 2] = 152; }
                    else if (pat == 1) { ruins[bi] = 24; ruins[bi + 1] = 26; ruins[bi + 2] = 26; }
                    else { ruins[bi] = 150; ruins[bi + 1] = 152; ruins[bi + 2] = 154; }
                }
                else
                {
                    ruins[bi] = 40; ruins[bi + 1] = 96; ruins[bi + 2] = 38;
                }
                ruins[bi + 3] = 255;
            }
        }
        var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 42, ExcludeKnownObjects = false };
        var crispRes = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(100, 100, w, h, ruins, IsUpscaled: false)], 100, 100, 1, 18, opts);
        var upscaledRes = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(100, 100, w, h, ruins, IsUpscaled: true)], 100, 100, 1, 18, opts);
        AssertTrue(crispRes.Candidates.Count >= 1 && upscaledRes.Candidates.Count >= 1, "Both crisp and upscaled patches yield candidate");
        AssertTrue(!crispRes.Candidates[0].UsedUpscaledFallback, "Crisp patch should not set UsedUpscaledFallback");
        AssertTrue(upscaledRes.Candidates[0].UsedUpscaledFallback, "Upscaled patch should propagate UsedUpscaledFallback");
        AssertTrue(crispRes.Candidates[0].ConfidencePercent >= upscaledRes.Candidates[0].ConfidencePercent,
            $"Upscaled damping expected: crisp={crispRes.Candidates[0].ConfidencePercent}, up={upscaledRes.Candidates[0].ConfidencePercent}");
    }),
    ("28. Esri Wayback config parsing & multi-date VerifyCandidateAcrossTime dynamics", () =>
    {
        var refNow = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero);
        var waybackJson = """
        {
          "1001": { "releaseNum": 1001, "releaseDateLabel": "2018-04-12", "itemURL": "https://wayback.maptiles.arcgis.com/arcgis/rest/services/World_Imagery/WMTS/1.0.0/default028mm/MapServer/tile/1001/{level}/{row}/{col}" },
          "2021": { "releaseNum": 2021, "releaseDateLabel": "2021-05-20", "itemURL": "https://wayback.maptiles.arcgis.com/arcgis/rest/services/World_Imagery/WMTS/1.0.0/default028mm/MapServer/tile/2021/{level}/{row}/{col}" },
          "9099": { "releaseNum": 9099, "releaseDateLabel": "2025-11-10", "itemURL": "https://wayback.maptiles.arcgis.com/arcgis/rest/services/World_Imagery/WMTS/1.0.0/default028mm/MapServer/tile/9099/{level}/{row}/{col}" }
        }
        """;
        var picked = SatelliteAnalyzer.ParseWaybackConfigJson(waybackJson, targetYearsAgo: 5, referenceNow: refNow);
        AssertTrue(picked is not null && picked.ReleaseNum == 2021, $"Expected 2021 Wayback release ~5yr prior, got {picked?.ReleaseNum}");
        var url = SatelliteAnalyzer.BuildWaybackTileUrl(picked!, 18, 178543, 81920);
        AssertTrue(url.Contains("/tile/2021/18/81920/178543"), $"Unexpected Wayback tile URL: {url}");

        // Progressive ruin collapse vs historical intact warehouse
        const int w = 256, h = 256, tx = 178788, ty = 80108;
        var latC = GeoMath.TileYToLat(ty + 0.5, 18);
        var lonC = GeoMath.TileXToLon(tx + 0.5, 18);
        var currCand = new ReconCandidate
        {
            Id = "c-decay",
            Lat = latC,
            Lon = lonC,
            ConfidencePercent = 66,
            SignalEdges = 0.50,
            SignalDecay = 0.62,
            SignalRust = 0.28,
            SignalOvergrowth = 0.24,
        };

        var oldIntact = new byte[w * h * 4];
        var oldForest = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                oldForest[bi] = 38; oldForest[bi + 1] = 98; oldForest[bi + 2] = 36; oldForest[bi + 3] = 255;
                if (x is >= 72 and < 184 && y is >= 72 and < 184)
                {
                    oldIntact[bi] = 178; oldIntact[bi + 1] = 180; oldIntact[bi + 2] = 182; oldIntact[bi + 3] = 255;
                }
                else
                {
                    oldIntact[bi] = 38; oldIntact[bi + 1] = 96; oldIntact[bi + 2] = 38; oldIntact[bi + 3] = 255;
                }
            }
        }
        var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 50 };
        var resProgress = SatelliteAnalyzer.VerifyCandidateAcrossTime(
            currCand, new Dictionary<(int, int), byte[]> { [(tx, ty)] = oldIntact }, tx, ty, 1, 1, 18, opts, picked!.ReleaseDateLabel);
        AssertTrue(resProgress.Confirmed && resProgress.ConfidenceDelta > 0, $"Expected positive temporal confirmation for decay progression, delta={resProgress.ConfidenceDelta}");

        var freshBuildCand = new ReconCandidate
        {
            Id = "c-new",
            Lat = latC,
            Lon = lonC,
            ConfidencePercent = 58,
            SignalEdges = 0.45,
            SignalDecay = 0.22,
            SignalRust = 0.04,
            SignalOvergrowth = 0.08,
        };
        var resNewBuild = SatelliteAnalyzer.VerifyCandidateAcrossTime(
            freshBuildCand, new Dictionary<(int, int), byte[]> { [(tx, ty)] = oldForest }, tx, ty, 1, 1, 18, opts, picked!.ReleaseDateLabel);
        AssertTrue(!resNewBuild.Confirmed && resNewBuild.ConfidenceDelta < 0, $"Expected penalty for brand-new building over empty historical forest, delta={resNewBuild.ConfidenceDelta}");
    }),
    ("29. Stage 2 ONNX log-odds score fusion & calibration", () =>
    {
        var boosted = SatelliteAnalyzer.BlendHeuristicAndModelScore(0.55, 0.92);
        var suppressed = SatelliteAnalyzer.BlendHeuristicAndModelScore(0.62, 0.10);
        AssertTrue(boosted > 0.78 && boosted < 0.98, $"Expected boosted fused score, got {boosted}");
        AssertTrue(suppressed < 0.36 && suppressed > 0.04, $"Expected suppressed fused score, got {suppressed}");
    }),
    ("30. ReconDatasetStore records labeled PNG+JSON samples & calibrates optimal threshold", () =>
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"urbext-dataset-test-{Guid.NewGuid():N}");
        try
        {
            var store = new ReconDatasetStore(tmpRoot);
            var opts = new ReconScanOptions { Profile = "industrial", SatelliteSource = "google", ScanZoom = 18 };
            var fakePng = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82, 0, 0, 0, 1, 0, 0, 0, 1, 8, 6, 0, 0, 0, 31, 21, 196, 137, 0, 0 };

            foreach (var conf in new[] { 72, 76, 81, 88 })
            {
                store.RecordFeedback(new ReconCandidate { Id = $"p{conf}", Title = "Цех", ConfidencePercent = conf, RawHeuristicScore = conf / 100.0 }, true, opts, 0.01, fakePng);
            }
            foreach (var conf in new[] { 42, 48, 52, 57 })
            {
                store.RecordFeedback(new ReconCandidate { Id = $"n{conf}", Title = "Склад", ConfidencePercent = conf, RawHeuristicScore = conf / 100.0 }, false, opts, 0.02, fakePng);
            }

            var summary = store.GetSummary();
            AssertEqual(summary.PositiveCount, 4, "4 positive samples");
            AssertEqual(summary.NegativeCount, 4, "4 negative samples");

            var all = store.LoadAllSamples();
            AssertEqual(all.Count, 8, "Loaded 8 dataset samples");
            AssertTrue(all.All(s => !string.IsNullOrEmpty(s.CropFileName) && File.Exists(Path.Combine(store.DatasetDirectory, s.Label == 1 ? "positive" : "negative", s.CropFileName!))),
                "All PNG crop files exist on disk");

            var cal = ReconDatasetStore.CalibrateOptimalThreshold(all);
            AssertTrue(cal.BestThreshold is >= 58 and <= 72, $"Optimal threshold {cal.BestThreshold} should separate positives/negatives");
            AssertTrue(cal.BestF1 >= 0.99, $"Expected F1=1.0 on separated set, got {cal.BestF1}");
        }
        finally
        {
            if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, recursive: true);
        }
    }),
    ("31. Sunlit overgrown Soviet concrete in forest is detected while dirt trails are suppressed", () =>
    {
        const int w = 256, h = 256;
        var buildingTile = new byte[w * h * 4];
        var trailTile = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                var canopyG = (byte)(86 + ((x * 7 + y * 11) & 15));
                var canopyB = (byte)(36 + ((x + y) & 5));
                var canopyR = (byte)(34 + ((x * 3 + y) & 7));

                // Forest trail tile: curved warm brown dirt path through dense canopy
                var cx = 128 + 30.0 * Math.Sin(y * 0.045);
                var onTrail = Math.Abs(x - cx) < 9.5;
                if (onTrail)
                {
                    var varN = (byte)((x * 5 + y * 3) % 14);
                    trailTile[bi] = (byte)(86 + varN);
                    trailTile[bi + 1] = (byte)(118 + varN);
                    trailTile[bi + 2] = (byte)(146 + varN);
                }
                else
                {
                    trailTile[bi] = canopyB;
                    trailTile[bi + 1] = canopyG;
                    trailTile[bi + 2] = canopyR;
                }
                trailTile[bi + 3] = 255;

                // Building tile: sunlit grey Soviet panel block with seams, dark cavities, and canopy encroachment
                if (x is >= 72 and < 184 && y is >= 80 and < 176)
                {
                    var seam = (x % 18 == 0) || (y % 18 == 0);
                    var moss = ((x * 13 + y * 7) % 19 == 0);
                    if (seam)
                    {
                        buildingTile[bi] = 44; buildingTile[bi + 1] = 48; buildingTile[bi + 2] = 46;
                    }
                    else if (moss)
                    {
                        buildingTile[bi] = 42; buildingTile[bi + 1] = 98; buildingTile[bi + 2] = 44;
                    }
                    else
                    {
                        var l = (byte)(186 + ((x + y) % 24));
                        buildingTile[bi] = l; buildingTile[bi + 1] = l; buildingTile[bi + 2] = (byte)(l - 2);
                    }
                }
                else
                {
                    buildingTile[bi] = canopyB;
                    buildingTile[bi + 1] = canopyG;
                    buildingTile[bi + 2] = canopyR;
                }
                buildingTile[bi + 3] = 255;
            }
        }

        var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 60, ExcludeKnownObjects = false };
        var bldgRes = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(100, 100, w, h, buildingTile)], 100, 100, 1, 18, opts);
        var trailRes = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(102, 100, w, h, trailTile)], 102, 100, 1, 18, opts);

        AssertTrue(bldgRes.Candidates.Count >= 1, $"Expected sunlit overgrown concrete block in forest to be detected, got {bldgRes.Candidates.Count}");
        AssertTrue(trailRes.Candidates.Count == 0, $"Expected curved dirt trail in forest to be ignored, got {trailRes.Candidates.Count}");
    }),
    ("32. AnalyzeLargeTileGrid reports monotonic chunk bounds and counts via onChunkProgress", () =>
    {
        const int w = 256, h = 256;
        var forest = new byte[w * h * 4];
        var ruin = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                forest[bi] = 36; forest[bi + 1] = 94; forest[bi + 2] = 36; forest[bi + 3] = 255;
                if (x is >= 64 and < 192 && y is >= 64 and < 192)
                {
                    var pat = ((x / 8) + (y / 8)) % 3;
                    if (pat == 0) { ruin[bi] = 44; ruin[bi + 1] = 74; ruin[bi + 2] = 152; }
                    else if (pat == 1) { ruin[bi] = 28; ruin[bi + 1] = 30; ruin[bi + 2] = 30; }
                    else { ruin[bi] = 160; ruin[bi + 1] = 162; ruin[bi + 2] = 164; }
                }
                else
                {
                    ruin[bi] = 36; ruin[bi + 1] = 94; ruin[bi + 2] = 36;
                }
                ruin[bi + 3] = 255;
            }
        }

        const int minTx = 1000, minTy = 2000, grid = 14;
        var tileDict = new Dictionary<(int tx, int ty), byte[]>(grid * grid);
        for (var ty = minTy; ty < minTy + grid; ty++)
        {
            for (var tx = minTx; tx < minTx + grid; tx++)
            {
                var isRuin = (tx == minTx + 2 && ty == minTy + 2);
                tileDict[(tx, ty)] = isRuin ? ruin : forest;
            }
        }

        var callbacks = new List<(int Tx, int Ty, int Cols, int Rows, int Cur, int Total)>();
        var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = grid, MinConfidence = 50, ExcludeKnownObjects = false };
        var res = SatelliteAnalyzer.AnalyzeLargeTileGrid(
            tileDict, minTx, minTy, grid, grid, 18, opts,
            onChunkProgress: (cTx, cTy, cCols, cRows, idx, total) => callbacks.Add((cTx, cTy, cCols, cRows, idx, total)));

        AssertEqual(callbacks.Count, 4, "14x14 grid with 10x10 chunk size should report 4 chunks");
        AssertTrue(callbacks.Select((c, i) => c.Cur == i + 1 && c.Total == 4).All(ok => ok), "Chunk progress indices must be 1..4 of 4");
        AssertTrue(callbacks.All(c => c.Tx >= minTx && c.Ty >= minTy && c.Tx + c.Cols <= minTx + grid && c.Ty + c.Rows <= minTy + grid),
            "All chunk bounds must stay within 14x14 grid");
        AssertTrue(callbacks[^1].Tx + callbacks[^1].Cols == minTx + grid && callbacks[^1].Ty + callbacks[^1].Rows == minTy + grid,
            "Last chunk must reach bottom-right corner of 14x14 grid");
        AssertTrue(res.Candidates.Count >= 1, "Ruin inside chunked sector should still be detected");
    }),
    ("33. ReconScanExporter: strips AI scores/reasons and writes pure non-AI JSON, Markdown, and photos", () =>
    {
        var rawScore = 0.62;
        var purePct = SatelliteAnalyzer.Score01ToPercent(SatelliteAnalyzer.CalibrateScore01(rawScore), 10, 96);
        var cand = new ReconCandidate
        {
            Id = "recon-test01",
            Index = 1,
            Title = "Заросшая промплощадка / руины",
            Category = "industrial",
            IconId = "factory",
            ConfidencePercent = 91, // AI-blended score that MUST be ignored in non-AI export
            NonAiConfidencePercent = purePct,
            RawHeuristicScore = rawScore,
            MlModelScore = 0.94,
            Lat = 57.152200,
            Lon = 65.527200,
            LatMin = 57.151900,
            LatMax = 57.152500,
            LonMin = 65.526700,
            LonMax = 65.527700,
            EstimatedAreaM2 = 1850,
            EstimatedWidthM = 45,
            EstimatedLengthM = 41,
            SignalEdges = 0.51,
            SignalRust = 0.34,
            SignalOvergrowth = 0.42,
            SignalDecay = 0.63,
            Reasons =
            [
                "Нейросеть Stage 2 (ONNX): 94%",
                "Пробоины / фрагментация кровли",
                "Следы коррозии / ржавчина",
            ],
            OsmNote = "OSM подтверждает (35 м): Цех 4 [abandoned=yes]",
            OsmBoosted = true,
            CropX = 64,
            CropY = 128,
            CropW = 160,
            CropH = 160,
        };
        var scanRes = new SatelliteScanResult
        {
            CenterLat = 57.152200,
            CenterLon = 65.527200,
            ScanZoom = 18,
            GridTilesSize = 15,
            MosaicWidthPx = 3840,
            MosaicHeightPx = 3840,
            AnalyzedTilesCount = 225,
            ElapsedMs = 842,
            CoverageWidthM = 1240,
            CoverageHeightM = 1240,
            MaxCellScore = 0.84,
            SnowCoverageFrac = 0.04,
            Candidates = [cand],
        };
        var opts = new ReconScanOptions
        {
            Profile = "all",
            SatelliteSource = "google",
            ScanZoom = 18,
            GridTilesSize = 15,
            MinConfidence = 60,
        };

        var fakeCleanPng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3 };
        var fakeFramedPng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 4, 5, 6 };

        var tmpDir = Path.Combine(Path.GetTempPath(), $"urbext-export-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            var summary = ReconScanExporter.ExportBundleToDirectory(
                tmpDir,
                new ReconScanExportRequest(
                    scanRes,
                    opts,
                    "Сектор 15×15 · Z18",
                    [new ReconScanExportPhotoInput(cand.Id, fakeCleanPng, fakeFramedPng)],
                    new DateTimeOffset(2026, 12, 11, 14, 30, 0, TimeSpan.Zero)));

            AssertEqual(summary.CandidateCount, 1, "Export candidate count");
            AssertEqual(summary.CleanPhotoCount, 1, "Clean photo count");
            AssertEqual(summary.FramedPhotoCount, 1, "Framed photo count");
            AssertTrue(File.Exists(summary.JsonPath), "report.json exists");
            AssertTrue(File.Exists(summary.MarkdownPath), "REPORT.md exists");

            var jsonText = File.ReadAllText(summary.JsonPath);
            AssertTrue(jsonText.Contains("\"mode\": \"non_ai_cv_only\""), "Mode must be non_ai_cv_only");
            AssertTrue(jsonText.Contains("\"aiExcluded\": true"), "aiExcluded flag");
            AssertTrue(!jsonText.Contains("ONNX", StringComparison.OrdinalIgnoreCase), "No ONNX mentions in exported JSON");
            AssertTrue(!jsonText.Contains("91", StringComparison.OrdinalIgnoreCase) || !jsonText.Contains("\"mlModelScore\""), "No mlModelScore in JSON");

            using var doc = System.Text.Json.JsonDocument.Parse(jsonText);
            var exportedCand = doc.RootElement.GetProperty("candidates")[0];
            AssertEqual(exportedCand.GetProperty("nonAiConfidencePercent").GetInt32(), purePct, "NonAiConfidencePercent matches pure CV");
            AssertEqual(exportedCand.GetProperty("rawCvConfidencePercent").GetInt32(), purePct, "RawCvConfidencePercent matches raw heuristic");
            var reasonsArr = exportedCand.GetProperty("reasonsCvOnly");
            AssertEqual(reasonsArr.GetArrayLength(), 2, "ONNX reason stripped cleanly");

            var mdText = File.ReadAllText(summary.MarkdownPath);
            AssertTrue(mdText.Contains("photos/01_industrial_clean.png"), "Markdown references clean photo");
            AssertTrue(mdText.Contains("photos/01_industrial_framed.png"), "Markdown references framed photo");
            AssertTrue(!mdText.Contains("Нейросеть"), "No neural network reason in Markdown");
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }),
    ("34. NonAiConfidencePercent preserves pure CV through OSM adjustment", () =>
    {
        var cand = new ReconCandidate
        {
            Id = "recon-osm-nonai",
            ConfidencePercent = 58,
            NonAiConfidencePercent = 58,
            RawHeuristicScore = 0.56,
            Lat = 57.1522,
            Lon = 65.5272,
        };
        var hints = new List<OsmFeatureHint>
        {
            new("Старый склад", 57.1523, 65.5273, IsAbandonedOrRuins: true, IsActiveCivicOrResidential: false, "abandoned=yes"),
        };
        SatelliteAnalyzer.ApplyOsmCrossCheck([cand], hints);
        AssertTrue(cand.OsmBoosted, "OSM boosted");
        AssertEqual(cand.NonAiConfidencePercent ?? 0, cand.ConfidencePercent, "NonAiConfidencePercent keeps OSM adjustment without AI");
    }),
    ("35. Rejects cool-teal circular bushes on pale sand clearings and calm murky canal shoreline", () =>
    {
        const int w = 256, h = 256;
        var buf = new byte[w * h * 4];
        var rng = new Random(35);

        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                if (y < 54)
                {
                    buf[bi] = 110; buf[bi + 1] = 122; buf[bi + 2] = 82;
                }
                else
                {
                    var n = rng.Next(-4, 5);
                    buf[bi] = (byte)Math.Clamp(126 + n, 0, 255);
                    buf[bi + 1] = (byte)Math.Clamp(128 + n, 0, 255);
                    buf[bi + 2] = (byte)Math.Clamp(130 + n, 0, 255);
                }
                buf[bi + 3] = 255;
            }
        }

        for (var by = 72; by < h - 12; by += 18)
        {
            for (var bx = 12 + ((by / 18) % 2) * 8; bx < w - 12; bx += 18)
            {
                for (var dy = -5; dy <= 10; dy++)
                {
                    for (var dx = -6; dx <= 6; dx++)
                    {
                        var px = bx + dx;
                        var py = by + dy;
                        if (px < 0 || px >= w || py < 54 || py >= h) continue;
                        var bi = (py * w + px) * 4;
                        if (dx * dx + dy * dy <= 22)
                        {
                            buf[bi] = 66; buf[bi + 1] = 96; buf[bi + 2] = 54;
                        }
                        else if ((dx + 2) * (dx + 2) + (dy - 6) * (dy - 6) <= 14)
                        {
                            buf[bi] = 34; buf[bi + 1] = 46; buf[bi + 2] = 30;
                        }
                    }
                }
            }
        }

        var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 60, ExcludeKnownObjects = false };
        var res = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(178788, 80108, w, h, buf)], 178788, 80108, 1, 18, opts);
        AssertEqual(res.Candidates.Count, 0, $"Sand/bushes/canal produced {res.Candidates.Count} false hits");
    }),
    ("36. Rejects active logistics yard with crimson roof, blue semis, orange pallets, and white parking stripes", () =>
    {
        const int w = 256, h = 256;
        var buf = new byte[w * h * 4];
        var rng = new Random(36);

        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                var n = rng.Next(-1, 2);
                buf[bi] = (byte)(86 + n);
                buf[bi + 1] = (byte)(88 + n);
                buf[bi + 2] = (byte)(90 + n);
                buf[bi + 3] = 255;

                // Smooth vivid crimson commercial roof
                if (x is >= 24 and < 108 && y is >= 24 and < 92)
                {
                    buf[bi] = 64; buf[bi + 1] = 62; buf[bi + 2] = 186;
                }
                // Bright cobalt-blue semi-trailers
                else if (x is >= 136 and < 196 && (y is >= 34 and < 52 || y is >= 64 and < 82))
                {
                    buf[bi] = 208; buf[bi + 1] = 118; buf[bi + 2] = 44;
                }
                // Vivid orange pallets
                else if (x is >= 148 and < 190 && y is >= 104 and < 140)
                {
                    buf[bi] = 34; buf[bi + 1] = 124; buf[bi + 2] = 212;
                }
                // Crisp white parking stripes
                else if (y is >= 168 and < 216 && (x % 24) < 2 && x is >= 120 and < 224)
                {
                    buf[bi] = 232; buf[bi + 1] = 234; buf[bi + 2] = 236;
                }
            }
        }

        var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 60, ExcludeKnownObjects = false };
        var res = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(178788, 80108, w, h, buf)], 178788, 80108, 1, 18, opts);
        AssertEqual(res.Candidates.Count, 0, $"Active logistics yard produced {res.Candidates.Count} false hits");
    }),
    ("37. Bounds connected ruin growth in large 512x512 multi-wing complex mosaic instead of creating a mega-blob", () =>
    {
        const int tw = 256, th = 256;
        var patches = new List<ReconTilePatch>(4);
        for (var ty = 0; ty < 2; ty++)
        {
            for (var tx = 0; tx < 2; tx++)
            {
                var buf = new byte[tw * th * 4];
                for (var y = 0; y < th; y++)
                {
                    for (var x = 0; x < tw; x++)
                    {
                        var gx = tx * tw + x;
                        var gy = ty * th + y;
                        var bi = (y * tw + x) * 4;
                        if (gx is >= 56 and < 456 && gy is >= 56 and < 456)
                        {
                            var pat = ((gx / 8) + (gy / 8)) % 4;
                            if (pat == 0) { buf[bi] = 44; buf[bi + 1] = 74; buf[bi + 2] = 154; }
                            else if (pat == 1) { buf[bi] = 24; buf[bi + 1] = 26; buf[bi + 2] = 26; }
                            else if (pat == 2) { buf[bi] = 154; buf[bi + 1] = 156; buf[bi + 2] = 158; }
                            else { buf[bi] = 42; buf[bi + 1] = 108; buf[bi + 2] = 42; }
                        }
                        else
                        {
                            buf[bi] = 38; buf[bi + 1] = 92; buf[bi + 2] = 38;
                        }
                        buf[bi + 3] = 255;
                    }
                }
                patches.Add(new ReconTilePatch(178788 + tx, 80108 + ty, tw, th, buf));
            }
        }

        var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 2, MinConfidence = 50, ExcludeKnownObjects = false };
        var res = SatelliteAnalyzer.AnalyzeTileMosaic(patches, 178788, 80108, 2, 18, opts);
        AssertTrue(res.Candidates.Count >= 2, $"Expected multi-wing complex to split into >=2 bounded targets, got {res.Candidates.Count}");
        AssertTrue(res.Candidates.Max(c => c.EstimatedAreaM2) < 25000,
            $"Bounded ruin area must stay < 25000 m2, got {res.Candidates.Max(c => c.EstimatedAreaM2):0}");
    }),
    ("38. Rejects pine forest understory shadows while preserving concrete truss ruins inside cool-teal conifer canopy", () =>
    {
        const int w = 256, h = 256;
        var understory = new byte[w * h * 4];
        var rng = new Random(38);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                if ((x % 14) < 4 && (y % 18) < 12)
                {
                    understory[bi] = 28; understory[bi + 1] = 36; understory[bi + 2] = 34;
                }
                else
                {
                    var n = rng.Next(-3, 4);
                    understory[bi] = (byte)(48 + n);
                    understory[bi + 1] = (byte)(72 + n);
                    understory[bi + 2] = (byte)(88 + n);
                }
                understory[bi + 3] = 255;
            }
        }

        var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 60, ExcludeKnownObjects = false };
        var negRes = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(178788, 80108, w, h, understory)], 178788, 80108, 1, 18, opts);
        AssertEqual(negRes.Candidates.Count, 0, $"Pine forest understory produced {negRes.Candidates.Count} false hits");

        var canopyRuin = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                if (x is >= 74 and < 182 && y is >= 74 and < 182)
                {
                    var pat = ((x / 6) + (y / 6)) % 4;
                    if (pat == 0) { canopyRuin[bi] = 26; canopyRuin[bi + 1] = 28; canopyRuin[bi + 2] = 28; }
                    else if (pat == 1) { canopyRuin[bi] = 162; canopyRuin[bi + 1] = 164; canopyRuin[bi + 2] = 166; }
                    else if (pat == 2) { canopyRuin[bi] = 46; canopyRuin[bi + 1] = 78; canopyRuin[bi + 2] = 158; }
                    else { canopyRuin[bi] = 48; canopyRuin[bi + 1] = 96; canopyRuin[bi + 2] = 46; }
                }
                else
                {
                    var n = rng.Next(-3, 4);
                    canopyRuin[bi] = (byte)(52 + n);
                    canopyRuin[bi + 1] = (byte)(88 + n);
                    canopyRuin[bi + 2] = (byte)(44 + n);
                }
                canopyRuin[bi + 3] = 255;
            }
        }

        var posRes = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(178788, 80108, w, h, canopyRuin)], 178788, 80108, 1, 18, opts);
        AssertTrue(posRes.Candidates.Count >= 1, $"Expected concrete truss ruin in cool-teal pine canopy to be detected, got {posRes.Candidates.Count}");
    }),
    ("39. Continuous zone slider maps [0..100] monotonically to [5..720], preserves area, and picks adaptive pyramid zooms", () =>
    {
        AssertEqual(SatelliteAnalyzer.SliderPosToGridSize(0), SatelliteAnalyzer.MinGridTilesSize, "Slider 0 -> min 5 tiles");
        AssertEqual(SatelliteAnalyzer.SliderPosToGridSize(100), SatelliteAnalyzer.MaxGridTilesSize, "Slider 100 -> max 720 tiles");
        AssertEqual(SatelliteAnalyzer.MaxGridTilesSize, 720, "MaxGridTilesSize is 720 (~60x60 km at Z18)");
        var prev = 0;
        for (var p = 0; p <= 100; p++)
        {
            var g = SatelliteAnalyzer.SliderPosToGridSize(p);
            AssertTrue(g >= prev, $"Slider must be non-decreasing at pos={p}: {g} < {prev}");
            prev = g;
        }
        var defPos = SatelliteAnalyzer.GridSizeToSliderPos(15);
        AssertEqual(SatelliteAnalyzer.SliderPosToGridSize(defPos), 15, "Default 15 tiles roundtrips via slider");
        AssertEqual(SatelliteAnalyzer.GetEffectiveGridTilesAtZoom(720, 18), 720, "Z18 uses full 720 tiles");
        AssertEqual(SatelliteAnalyzer.GetEffectiveGridTilesAtZoom(720, 17), 360, "Z17 halves tile side to keep area");
        AssertEqual(SatelliteAnalyzer.GetEffectiveGridTilesAtZoom(720, 16), 180, "Z16 quarters tile side to keep area");
        AssertEqual(SatelliteAnalyzer.GetEffectiveGridTilesAtZoom(720, 15), 90, "Z15 eighths tile side to keep area");
        AssertEqual(SatelliteAnalyzer.GetEffectiveGridTilesAtZoom(5, 16), 3, "Small zone clamps >= 3 tiles at Z16");
        AssertEqual(SatelliteAnalyzer.ResolveAdaptiveOverviewZoom(15, true, 18), 18, "Auto mode uses direct Z18 on small zones");
        AssertEqual(SatelliteAnalyzer.ResolveAdaptiveOverviewZoom(80, true, 18), 16, "Auto mode uses Z16 overview on medium zones");
        AssertEqual(SatelliteAnalyzer.ResolveAdaptiveOverviewZoom(720, true, 18), 15, "Auto mode uses Z15 overview on mega zones");
        AssertEqual(SatelliteAnalyzer.ResolveAdaptiveOverviewZoom(720, false, 16), 16, "Manual mode respects explicit zoom");
        var sampleCand = new ReconCandidate
        {
            Id = "ov-1",
            Lat = 55.75,
            Lon = 37.62,
            LatMin = 55.749,
            LatMax = 55.751,
            LonMin = 37.619,
            LonMax = 37.621,
            ConfidencePercent = 72,
            EstimatedAreaM2 = 1200,
        };
        var drillWins = SatelliteAnalyzer.BuildZ18DrillDownWindows([sampleCand], [], 15, 8);
        AssertTrue(drillWins.Count == 1, "BuildZ18DrillDownWindows emits bounded Z18 ROI window");
        AssertTrue((drillWins[0].MaxTx - drillWins[0].MinTx + 1) is >= 3 and <= 4, "Drill-down window width is 3..4 Z18 tiles");
        AssertTrue((drillWins[0].MaxTy - drillWins[0].MinTy + 1) is >= 3 and <= 4, "Drill-down window height is 3..4 Z18 tiles");
    }),
    ("40. BuildSubZoneChunks splits large grids edge-to-edge without overlaps and preserves ruin detection", () =>
    {
        static void AssertExactBorderToBorderPartition(List<SubZoneChunk> chunks, int minTx, int minTy, int cols, int rows)
        {
            long areaSum = 0;
            for (var i = 0; i < chunks.Count; i++)
            {
                var a = chunks[i];
                AssertTrue(a.Cols is >= 6 and <= 10 && a.Rows is >= 6 and <= 10, $"Balanced sub-zone size expected 6..10, got {a.Cols}x{a.Rows}");
                AssertTrue(a.MinTileX >= minTx && a.MinTileX + a.Cols <= minTx + cols, "Chunk X within sector bounds");
                AssertTrue(a.MinTileY >= minTy && a.MinTileY + a.Rows <= minTy + rows, "Chunk Y within sector bounds");
                areaSum += (long)a.Cols * a.Rows;
                for (var j = i + 1; j < chunks.Count; j++)
                {
                    var b = chunks[j];
                    var ox = Math.Min(a.MinTileX + a.Cols, b.MinTileX + b.Cols) - Math.Max(a.MinTileX, b.MinTileX);
                    var oy = Math.Min(a.MinTileY + a.Rows, b.MinTileY + b.Rows) - Math.Max(a.MinTileY, b.MinTileY);
                    AssertTrue(ox <= 0 || oy <= 0, $"Sub-zones {i} and {j} must not overlap");
                }
            }
            AssertEqual(areaSum, (long)cols * rows, "Edge-to-edge sub-zones must cover exact sector area");
        }

        var single = SatelliteAnalyzer.BuildSubZoneChunks(100, 200, 9, 9);
        AssertEqual(single.Count, 1, "9x9 uses single direct zone");

        var medium = SatelliteAnalyzer.BuildSubZoneChunks(100, 200, 15, 15);
        AssertEqual(medium.Count, 4, "15x15 splits into 4 balanced edge-to-edge sub-zones");
        AssertExactBorderToBorderPartition(medium, 100, 200, 15, 15);

        var maxSector = SatelliteAnalyzer.BuildSubZoneChunks(100, 200, 360, 360);
        AssertEqual(maxSector.Count, 1296, "360x360 splits into 36x36 = 1296 edge-to-edge 10x10 sub-zones");
        AssertEqual(maxSector[0].MinTileX, 100, "First chunk starts at minTileX");
        AssertEqual(maxSector[^1].MinTileX + maxSector[^1].Cols, 460, "Last chunk reaches right edge");
        AssertEqual(maxSector[^1].MinTileY + maxSector[^1].Rows, 560, "Last chunk reaches bottom edge");
        AssertTrue(maxSector.All(c => c.Cols == 10 && c.Rows == 10), "All 360x360 chunks are exact 10x10 tiles");
        AssertExactBorderToBorderPartition(maxSector, 100, 200, 360, 360);

        // Accuracy parity: ruin placed inside a chunked 20x20 sector vs isolated 9x9 sector
        const int w = 256, h = 256;
        var forest = new byte[w * h * 4];
        var ruin = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                forest[bi] = 36; forest[bi + 1] = 94; forest[bi + 2] = 36; forest[bi + 3] = 255;
                if (x is >= 64 and < 192 && y is >= 64 and < 192)
                {
                    var pat = ((x / 8) + (y / 8)) % 3;
                    if (pat == 0) { ruin[bi] = 44; ruin[bi + 1] = 74; ruin[bi + 2] = 152; }
                    else if (pat == 1) { ruin[bi] = 28; ruin[bi + 1] = 30; ruin[bi + 2] = 30; }
                    else { ruin[bi] = 160; ruin[bi + 1] = 162; ruin[bi + 2] = 164; }
                }
                else
                {
                    ruin[bi] = 36; ruin[bi + 1] = 94; ruin[bi + 2] = 36;
                }
                ruin[bi + 3] = 255;
            }
        }

        const int txBase = 178700, tyBase = 80100;
        var smallDict = new Dictionary<(int, int), byte[]>(81);
        for (var ty = tyBase; ty < tyBase + 9; ty++)
            for (var tx = txBase; tx < txBase + 9; tx++)
                smallDict[(tx, ty)] = (tx == txBase + 4 && ty == tyBase + 4) ? ruin : forest;

        var bigDict = new Dictionary<(int, int), byte[]>(400);
        for (var ty = tyBase; ty < tyBase + 20; ty++)
            for (var tx = txBase; tx < txBase + 20; tx++)
                bigDict[(tx, ty)] = (tx == txBase + 4 && ty == tyBase + 4) ? ruin : forest;

        var optsSmall = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 9, MinConfidence = 50, ExcludeKnownObjects = false };
        var optsBig = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 20, MinConfidence = 50, ExcludeKnownObjects = false };

        var smallRes = SatelliteAnalyzer.AnalyzeLargeTileGrid(smallDict, txBase, tyBase, 9, 9, 18, optsSmall);
        var bigRes = SatelliteAnalyzer.AnalyzeLargeTileGrid(bigDict, txBase, tyBase, 20, 20, 18, optsBig);
        AssertTrue(smallRes.Candidates.Count >= 1 && bigRes.Candidates.Count >= 1,
            $"Both small ({smallRes.Candidates.Count}) and chunked large ({bigRes.Candidates.Count}) zones must detect the target");
        var distM = GeoMath.HaversineDistanceM(
            smallRes.Candidates[0].Lat, smallRes.Candidates[0].Lon,
            bigRes.Candidates[0].Lat, bigRes.Candidates[0].Lon);
        AssertTrue(distM < 15.0, $"Chunked detection must localize same ruin as small scan (dist={distM:0.0} m)");
    }),
    ("41. Overpass OSM penalizes warehouse, railway yard, and power tower while keeping abandoned ruins boosted", () =>
    {
        var q = SatelliteAnalyzer.BuildOverpassQuery(57.08, 65.70, 57.12, 65.76);
        AssertTrue(q.Contains("warehouse") && q.Contains("railway") && q.Contains("power"), "Overpass query should include warehouse, railway & power");

        var json = """
        {
          "elements": [
            { "type": "way", "id": 101, "center": { "lat": 57.0980, "lon": 65.7195 }, "tags": { "name": "Логистический терминал", "building": "warehouse" } },
            { "type": "way", "id": 102, "center": { "lat": 57.0950, "lon": 65.7240 }, "tags": { "railway": "yard" } },
            { "type": "node", "id": 103, "lat": 57.0920, "lon": 65.7300, "tags": { "power": "tower" } },
            { "type": "way", "id": 104, "center": { "lat": 57.1050, "lon": 65.7100 }, "tags": { "name": "Заброшенный цех", "abandoned:building": "industrial" } }
          ]
        }
        """;
        var hints = SatelliteAnalyzer.ParseOverpassJson(json);
        AssertEqual(hints.Count, 4, "Parsed 4 OSM elements");
        AssertTrue(hints[0].IsActiveCivicOrResidential && hints[0].IsDenseUrbanCivic, "Warehouse flagged as dense active urban/logistics");
        AssertTrue(hints[1].IsActiveInfrastructure && hints[2].IsActiveInfrastructure, "Railway yard & power tower flagged as active infra");
        AssertTrue(hints[3].IsAbandonedOrRuins, "Abandoned industrial building stays abandoned");

        var whCand = new ReconCandidate { Id = "w1", Lat = 57.0981, Lon = 65.7195, ConfidencePercent = 72, NonAiConfidencePercent = 72 };
        var ryCand = new ReconCandidate { Id = "r1", Lat = 57.0951, Lon = 65.7241, ConfidencePercent = 74, NonAiConfidencePercent = 74 };
        var ptCand = new ReconCandidate { Id = "p1", Lat = 57.0921, Lon = 65.7301, ConfidencePercent = 74, NonAiConfidencePercent = 74 };
        var abCand = new ReconCandidate { Id = "a1", Lat = 57.1051, Lon = 65.7101, ConfidencePercent = 66, NonAiConfidencePercent = 66 };
        SatelliteAnalyzer.ApplyOsmCrossCheck([whCand, ryCand, ptCand, abCand], hints);

        AssertTrue(whCand.ConfidencePercent <= 56, $"Active warehouse penalty expected <=56, got {whCand.ConfidencePercent}");
        AssertTrue(ryCand.ConfidencePercent <= 52, $"Active railway yard penalty expected <=52, got {ryCand.ConfidencePercent}");
        AssertTrue(ptCand.ConfidencePercent <= 54, $"Power tower penalty expected <=54, got {ptCand.ConfidencePercent}");
        AssertTrue(abCand.OsmBoosted && abCand.ConfidencePercent >= 80, $"Abandoned industrial should boost >=80, got {abCand.ConfidencePercent}");
    }),
    ("42. Rejects diagonal 45-degree forest dirt road via PCA corridor continuation", () =>
    {
        const int w = 256, h = 256;
        var diagTrack = new byte[w * h * 4];
        var rng = new Random(420);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                var n = rng.Next(-6, 7);
                // Diagonal corridor spanning top-left to bottom-right (~18 px wide pale compacted sandy-gravel track with canopy shadow edges)
                var distFromDiag = Math.Abs(x - y);
                if (distFromDiag <= 7)
                {
                    diagTrack[bi] = (byte)Math.Clamp(132 + n, 0, 255);
                    diagTrack[bi + 1] = (byte)Math.Clamp(142 + n, 0, 255);
                    diagTrack[bi + 2] = (byte)Math.Clamp(152 + n, 0, 255);
                }
                else if (distFromDiag <= 11)
                {
                    diagTrack[bi] = 28; diagTrack[bi + 1] = 36; diagTrack[bi + 2] = 30; // treeline shadow bordering track
                }
                else
                {
                    diagTrack[bi] = (byte)Math.Clamp(40 + n, 0, 255);
                    diagTrack[bi + 1] = (byte)Math.Clamp(96 + n, 0, 255);
                    diagTrack[bi + 2] = (byte)Math.Clamp(38 + n, 0, 255);
                }
                diagTrack[bi + 3] = 255;
            }
        }

        var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 58, ExcludeKnownObjects = false };
        var res = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(178788, 80108, w, h, diagTrack)], 178788, 80108, 1, 18, opts);
        AssertEqual(res.Candidates.Count, 0, $"Diagonal dirt track yielded {res.Candidates.Count} false hits");
    }),
    ("43. Rejects sterile white/grey semi-trailer parking rows and verifies score calibration spread", () =>
    {
        const int w = 256, h = 256;
        var trailerYard = new byte[w * h * 4];
        var rng = new Random(430);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                var n = rng.Next(-2, 3);
                // Smooth asphalt yard base
                trailerYard[bi] = (byte)(84 + n);
                trailerYard[bi + 1] = (byte)(86 + n);
                trailerYard[bi + 2] = (byte)(88 + n);
                trailerYard[bi + 3] = 255;

                // Row of parked white/light-grey semi-trailers separated by narrow 3px dark shadow alleys (triggers 1D holeH/holeV)
                if (y is >= 64 and < 176 && x is >= 56 and < 200)
                {
                    var slot = (x - 56) % 12;
                    if (slot < 9)
                    {
                        trailerYard[bi] = 204; trailerYard[bi + 1] = 206; trailerYard[bi + 2] = 208;
                    }
                    else
                    {
                        trailerYard[bi] = 26; trailerYard[bi + 1] = 28; trailerYard[bi + 2] = 30;
                    }
                }
            }
        }

        var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 60, ExcludeKnownObjects = false };
        var res = SatelliteAnalyzer.AnalyzeTileMosaic([new ReconTilePatch(178788, 80108, w, h, trailerYard)], 178788, 80108, 1, 18, opts);
        AssertEqual(res.Candidates.Count, 0, $"Sterile semi-trailer parking yard yielded {res.Candidates.Count} false hits");

        var lowCal = SatelliteAnalyzer.CalibrateScore01(0.55);
        var highCal = SatelliteAnalyzer.CalibrateScore01(0.92);
        AssertTrue(lowCal < 0.56, $"Borderline raw=0.55 must calibrate below 56%, got {lowCal:P1}");
        AssertTrue(highCal > 0.80 && highCal - lowCal >= 0.28, $"Calibrated spread must separate borderline vs strong ruins ({lowCal:P1} vs {highCal:P1})");
    }),
    ("44. Direct patch-level Wayback change detection catches shifted decay & active truck turnover", () =>
    {
        const int w = 256, h = 256, tx = 178788, ty = 80108;
        var latMin = GeoMath.TileYToLat(ty + 188.0 / 256.0, 18);
        var latMax = GeoMath.TileYToLat(ty + 68.0 / 256.0, 18);
        var lonMin = GeoMath.TileXToLon(tx + 68.0 / 256.0, 18);
        var lonMax = GeoMath.TileXToLon(tx + 188.0 / 256.0, 18);
        var cand = new ReconCandidate
        {
            Id = "t44",
            Lat = (latMin + latMax) / 2.0,
            Lon = (lonMin + lonMax) / 2.0,
            LatMin = latMin,
            LatMax = latMax,
            LonMin = lonMin,
            LonMax = lonMax,
            ConfidencePercent = 72,
            SignalEdges = 0.55,
            SignalDecay = 0.48,
            SignalRust = 0.14,
            SignalOvergrowth = 0.12,
        };
        var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 55 };

        // Scenario A: Active yard turnover (bright trailers shifted stalls across dates -> two-way change -> penalized)
        var histYard = new byte[w * h * 4];
        var currYard = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                histYard[bi] = 86; histYard[bi + 1] = 88; histYard[bi + 2] = 90; histYard[bi + 3] = 255;
                currYard[bi] = 86; currYard[bi + 1] = 88; currYard[bi + 2] = 90; currYard[bi + 3] = 255;
                if (x is >= 72 and < 184 && y is >= 72 and < 184)
                {
                    if ((x == 72 || x == 183 || y == 72 || y == 183))
                    {
                        histYard[bi] = 170; histYard[bi + 1] = 172; histYard[bi + 2] = 174;
                        currYard[bi] = 170; currYard[bi + 1] = 172; currYard[bi + 2] = 174;
                    }
                    // Row A parked on top half in hist, bottom half in curr
                    else if (y is >= 84 and < 114 && ((x - 80) % 18) < 10)
                    {
                        histYard[bi] = 216; histYard[bi + 1] = 218; histYard[bi + 2] = 220;
                    }
                    else if (y is >= 134 and < 164 && ((x - 80) % 18) < 10)
                    {
                        currYard[bi] = 216; currYard[bi + 1] = 218; currYard[bi + 2] = 220;
                    }
                }
            }
        }
        var resTurnover = SatelliteAnalyzer.VerifyCandidateAcrossTime(
            cand,
            new Dictionary<(int, int), byte[]> { [(tx, ty)] = histYard },
            tx, ty, 1, 1, 18, opts, "2021-05-20",
            new Dictionary<(int, int), byte[]> { [(tx, ty)] = currYard });
        AssertTrue(!resTurnover.Confirmed && resTurnover.ConfidenceDelta <= -10,
            $"Active vehicle turnover should penalize >=10, got delta={resTurnover.ConfidenceDelta} ({resTurnover.Note})");

        // Scenario B: Progressive roof collapse + 2px alignment shift between Google & Wayback
        var histIntact = new byte[w * h * 4];
        var currCollapsed = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                histIntact[bi] = 38; histIntact[bi + 1] = 94; histIntact[bi + 2] = 36; histIntact[bi + 3] = 255;
                currCollapsed[bi] = 38; currCollapsed[bi + 1] = 94; currCollapsed[bi + 2] = 36; currCollapsed[bi + 3] = 255;

                // Shifted +2px right in historical snapshot
                var hx = x - 2;
                if (hx is >= 72 and < 184 && y is >= 72 and < 184)
                {
                    histIntact[bi] = 166; histIntact[bi + 1] = 168; histIntact[bi + 2] = 170;
                }
                if (x is >= 72 and < 184 && y is >= 72 and < 184)
                {
                    var collapsedHole = ((x - 72) % 24) is >= 6 and < 16 && ((y - 72) % 24) is >= 6 and < 16;
                    if (collapsedHole)
                    {
                        currCollapsed[bi] = 24; currCollapsed[bi + 1] = 26; currCollapsed[bi + 2] = 26;
                    }
                    else
                    {
                        currCollapsed[bi] = 166; currCollapsed[bi + 1] = 168; currCollapsed[bi + 2] = 170;
                    }
                }
            }
        }
        var resCollapse = SatelliteAnalyzer.VerifyCandidateAcrossTime(
            cand,
            new Dictionary<(int, int), byte[]> { [(tx, ty)] = histIntact },
            tx, ty, 1, 1, 18, opts, "2021-05-20",
            new Dictionary<(int, int), byte[]> { [(tx, ty)] = currCollapsed });
        AssertTrue(resCollapse.Confirmed && resCollapse.ConfidenceDelta >= 10,
            $"Shifted progressive collapse should confirm >=+10, got delta={resCollapse.ConfidenceDelta} ({resCollapse.Note})");
    }),
    ("45. PowerProfile legacy/canonical normalization & WorkspaceStore cloning isolation", () =>
    {
        var basePayload = SeedData.CreateSeedPayload(1_700_000_000_000);
        basePayload.Settings.PowerProfile = "low_power";
        var jsonLow = UrbexDbCodec.SerializeUrbexDb(basePayload, "!a48f20c1");
        var parsedLow = UrbexDbCodec.ParseAndVerify(jsonLow);
        AssertTrue(parsedLow.Ok && parsedLow.Bundle is not null, "Parsed low_power bundle");
        AssertEqual(parsedLow.Bundle!.Payload.Settings.PowerProfile, "eco", "Legacy low_power normalizes to eco");

        basePayload.Settings.PowerProfile = "high_accuracy";
        var parsedHigh = UrbexDbCodec.ParseAndVerify(UrbexDbCodec.SerializeUrbexDb(basePayload, "!a48f20c1"));
        AssertTrue(parsedHigh.Ok && parsedHigh.Bundle is not null, "Parsed high_accuracy bundle");
        AssertEqual(parsedHigh.Bundle!.Payload.Settings.PowerProfile, "precision", "Legacy high_accuracy normalizes to precision");

        basePayload.Settings.PowerProfile = "manual";
        var parsedManual = UrbexDbCodec.ParseAndVerify(UrbexDbCodec.SerializeUrbexDb(basePayload, "!a48f20c1"));
        AssertEqual(parsedManual.Bundle!.Payload.Settings.PowerProfile, "manual", "Canonical manual preserves roundtrip");

        var tmpRoot = Path.Combine(Path.GetTempPath(), $"urbext-ws-iso-{Guid.NewGuid():N}");
        try
        {
            var store = new WorkspaceStore(tmpRoot);
            store.Initialize();
            var first = store.ActiveWorkspace;
            var second = store.CreateWorkspace("Сектор 2", "Восток");
            second.Payload.Settings.PowerProfile = "precision";
            second.Payload.Profile.Callsign = "Беркут-2";
            AssertEqual(first.Payload.Settings.PowerProfile, "balanced", "Mutating new workspace settings must not mutate previous workspace");
            AssertEqual(first.Payload.Profile.Callsign, "Сокол-1", "Mutating new workspace profile must not mutate previous workspace");
        }
        finally
        {
            if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, recursive: true);
        }
    }),
    ("46. WorkspaceStore safely recovers from partial or null-field local JSON files", () =>
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"urbext-ws-null-{Guid.NewGuid():N}");
        var wsDir = Path.Combine(tmpRoot, "workspaces");
        Directory.CreateDirectory(wsDir);
        try
        {
            File.WriteAllText(Path.Combine(wsDir, "legacy.json"), """
            {
              "meta": { "id": "legacy", "name": null, "regionLabel": null },
              "payload": {
                "objects": null,
                "baseArticles": null,
                "archiveItems": null,
                "meshMessages": null,
                "profile": null,
                "settings": { "powerProfile": "low_power", "radioChannels": null, "offlineSectors": null, "uiScalePercent": 0 }
              }
            }
            """);
            File.WriteAllText(Path.Combine(tmpRoot, "workspace-index.json"), """{ "ActiveDbId": null, "MountedDbIds": null }""");

            var store = new WorkspaceStore(tmpRoot);
            store.Initialize();

            AssertEqual(store.ActiveWorkspace.Meta.Id, "legacy", "Recovered workspace id");
            AssertTrue(!string.IsNullOrWhiteSpace(store.ActiveWorkspace.Meta.Name), "Recovered workspace name");
            AssertTrue(store.ActiveWorkspace.Payload.Objects is not null, "Normalized Objects list");
            AssertTrue(store.ActiveWorkspace.Payload.Profile is not null && !string.IsNullOrWhiteSpace(store.ActiveWorkspace.Payload.Profile.NodeId), "Normalized Profile");
            AssertTrue(store.ActiveWorkspace.Payload.Settings.RadioChannels is { Count: > 0 }, "Normalized RadioChannels");
            AssertTrue(store.ActiveWorkspace.Payload.Settings.OfflineSectors is not null, "Normalized OfflineSectors list");
            AssertEqual(store.ActiveWorkspace.Payload.Settings.PowerProfile, "eco", "Legacy low_power normalized to eco");
            AssertEqual(store.ActiveWorkspace.Payload.Settings.UiScalePercent, 100, "Zero UiScalePercent normalized to 100");
            AssertTrue(store.Index.MountedDbIds.Contains("legacy"), "MountedDbIds recovered cleanly");
        }
        finally
        {
            if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, recursive: true);
        }
    }),
    ("47. ReconStructuralVerifier detects rotated contours, forest dead-end trail, entrance void, and suppresses pine shadows", () =>
    {
        const int tw = 256, th = 256, tx0 = 178788, ty0 = 80108, zoom = 18;
        static Dictionary<(int, int), byte[]> BuildGrid(Action<int, int, byte[], int> paint)
        {
            var dict = new Dictionary<(int, int), byte[]>(4);
            for (var ty = 0; ty < 2; ty++)
            {
                for (var tx = 0; tx < 2; tx++)
                {
                    var buf = new byte[tw * th * 4];
                    for (var y = 0; y < th; y++)
                    {
                        for (var x = 0; x < tw; x++)
                        {
                            paint(tx * tw + x, ty * th + y, buf, (y * tw + x) * 4);
                        }
                    }
                    dict[(tx0 + tx, ty0 + ty)] = buf;
                }
            }
            return dict;
        }

        var cLatMin = GeoMath.TileYToLat(ty0 + 282.0 / 256.0, zoom);
        var cLatMax = GeoMath.TileYToLat(ty0 + 230.0 / 256.0, zoom);
        var cLonMin = GeoMath.TileXToLon(tx0 + 230.0 / 256.0, zoom);
        var cLonMax = GeoMath.TileXToLon(tx0 + 282.0 / 256.0, zoom);
        var cand = new ReconCandidate
        {
            Id = "t47",
            Lat = (cLatMin + cLatMax) / 2.0,
            Lon = (cLonMin + cLonMax) / 2.0,
            LatMin = cLatMin,
            LatMax = cLatMax,
            LonMin = cLonMin,
            LonMax = cLonMax,
            ConfidencePercent = 62,
            SignalEdges = 0.50,
            SignalDecay = 0.35,
        };

        var ang = 24.0 * Math.PI / 180.0;
        var cosA = Math.Cos(ang);
        var sinA = Math.Sin(ang);
        var bunkerTiles = BuildGrid((gx, gy, buf, bi) =>
        {
            // Base forest canopy
            buf[bi] = 38; buf[bi + 1] = 94; buf[bi + 2] = 36; buf[bi + 3] = 255;

            // Rotated 24-deg concrete structure centered at (256, 256)
            var dx = gx - 256.0;
            var dy = gy - 256.0;
            var u = dx * cosA + dy * sinA;
            var v = -dx * sinA + dy * cosA;
            if (Math.Abs(u) <= 22.0 && Math.Abs(v) <= 18.0)
            {
                if (gx is >= 246 and < 256 && gy is >= 248 and < 258)
                {
                    // Dark portal void bracketed by concrete
                    buf[bi] = 18; buf[bi + 1] = 20; buf[bi + 2] = 22;
                }
                else
                {
                    buf[bi] = 164; buf[bi + 1] = 166; buf[bi + 2] = 168;
                }
            }
            else if (gx is >= 250 and <= 262 && gy is >= 280 and <= 440)
            {
                // Single-ended dead-end access track leading south into forest
                buf[bi] = 122; buf[bi + 1] = 128; buf[bi + 2] = 132;
            }
        });

        var evDeadEnd = ReconStructuralVerifier.VerifyOnTiles(cand, bunkerTiles, tx0, ty0, 2, 2, zoom, "forest_bunker");
        AssertTrue(evDeadEnd.Rectilinearity >= 0.44, $"Expected rotated orthogonality >= 0.44, got {evDeadEnd.Rectilinearity}");
        AssertTrue(evDeadEnd.DeadEndTrail >= 0.45, $"Expected forest dead-end trail >= 0.45, got {evDeadEnd.DeadEndTrail}");
        AssertTrue(evDeadEnd.EntranceVoid >= 0.45, $"Expected entrance void >= 0.45, got {evDeadEnd.EntranceVoid}");
        AssertTrue(evDeadEnd.ConfidenceDelta >= 8, $"Expected combined structural boost >= +8, got {evDeadEnd.ConfidenceDelta}");
        AssertTrue(ReconStructuralVerifier.ApplyDelta(cand.ConfidencePercent, evDeadEnd.ConfidenceDelta) > cand.ConfidencePercent,
            "ApplyDelta must raise candidate confidence");

        var throughTiles = BuildGrid((gx, gy, buf, bi) =>
        {
            buf[bi] = 38; buf[bi + 1] = 94; buf[bi + 2] = 36; buf[bi + 3] = 255;
            if (gx is >= 250 and <= 262)
            {
                buf[bi] = 122; buf[bi + 1] = 128; buf[bi + 2] = 132;
            }
        });
        var roadCand = new ReconCandidate
        {
            Id = "t47-road",
            Lat = cand.Lat,
            Lon = cand.Lon,
            LatMin = cLatMin,
            LatMax = cLatMax,
            LonMin = GeoMath.TileXToLon(tx0 + 244.0 / 256.0, zoom),
            LonMax = GeoMath.TileXToLon(tx0 + 268.0 / 256.0, zoom),
            ConfidencePercent = 62,
        };
        var evThrough = ReconStructuralVerifier.VerifyOnTiles(roadCand, throughTiles, tx0, ty0, 2, 2, zoom, "forest_bunker");
        AssertEqual(evThrough.DeadEndTrail, 0.0, "Through-road must not score as dead-end trail");
        AssertTrue(evThrough.ConfidenceDelta <= 0, $"Through-road without perimeter should penalize <= 0, got {evThrough.ConfidenceDelta}");

        var shadowTiles = BuildGrid((gx, gy, buf, bi) =>
        {
            buf[bi] = 38; buf[bi + 1] = 94; buf[bi + 2] = 36; buf[bi + 3] = 255;
            if (gx is >= 246 and < 260 && gy is >= 246 and < 260)
            {
                buf[bi] = 26; buf[bi + 1] = 34; buf[bi + 2] = 26;
            }
        });
        var evShadow = ReconStructuralVerifier.VerifyOnTiles(cand, shadowTiles, tx0, ty0, 2, 2, zoom, "forest_bunker");
        AssertTrue(evShadow.EntranceVoid < 0.2, $"Pine shadow in foliage must not trigger EntranceVoid, got {evShadow.EntranceVoid}");
    }),
    ("48. IoU-aware DeduplicateAndRankCandidates preserves distinct adjacent structures while merging overlaps", () =>
    {
        var c1 = new ReconCandidate
        {
            Id = "b1",
            ConfidencePercent = 82,
            EstimatedAreaM2 = 400,
            Lat = 57.150000,
            Lon = 65.500000,
            LatMin = 57.149910,
            LatMax = 57.150090,
            LonMin = 65.499840,
            LonMax = 65.500160,
        };
        // Distinct neighboring hall ~28 m east (< 48 m legacy threshold) with non-overlapping bbox (IoU = 0)
        var c2Adjacent = new ReconCandidate
        {
            Id = "b2-adj",
            ConfidencePercent = 76,
            EstimatedAreaM2 = 380,
            Lat = 57.150000,
            Lon = 65.500463,
            LatMin = 57.149910,
            LatMax = 57.150090,
            LonMin = 65.500300,
            LonMax = 65.500620,
        };
        // Overlapping duplicate shifted ~8 m from b1 (dist < 14 m & high IoU)
        var c3Dup = new ReconCandidate
        {
            Id = "b1-dup",
            ConfidencePercent = 74,
            EstimatedAreaM2 = 360,
            Lat = 57.150020,
            Lon = 65.500110,
            LatMin = 57.149930,
            LatMax = 57.150110,
            LonMin = 65.499950,
            LonMax = 65.500270,
        };
        // Zero-box candidate 30 m north -> falls back to 48 m center distance check
        var c4NoBox = new ReconCandidate
        {
            Id = "nobox-dup",
            ConfidencePercent = 70,
            Lat = 57.150270,
            Lon = 65.500000,
        };

        var distAdj = GeoMath.HaversineDistanceM(c1.Lat, c1.Lon, c2Adjacent.Lat, c2Adjacent.Lon);
        AssertTrue(distAdj is > 22.0 and < 36.0, $"Sanity check adjacent dist ~28m, got {distAdj:0.0}m");

        var ranked = SatelliteAnalyzer.DeduplicateAndRankCandidates([c1, c2Adjacent, c3Dup, c4NoBox], 18, 40);
        AssertEqual(ranked.Count, 2, $"Expected 2 distinct structures preserved, got {ranked.Count}");
        AssertEqual(ranked[0].Id, "b1", "First ranked candidate is b1");
        AssertEqual(ranked[1].Id, "b2-adj", "Adjacent non-overlapping candidate b2-adj is preserved");
    }),
    ("49. VerifyCandidateAcrossTime registers +6 px shifted Wayback snapshot beyond old +-4 px cap", () =>
    {
        const int w = 256, h = 256, tx = 178788, ty = 80108;
        var latMin = GeoMath.TileYToLat(ty + 188.0 / 256.0, 18);
        var latMax = GeoMath.TileYToLat(ty + 68.0 / 256.0, 18);
        var lonMin = GeoMath.TileXToLon(tx + 68.0 / 256.0, 18);
        var lonMax = GeoMath.TileXToLon(tx + 188.0 / 256.0, 18);
        var cand = new ReconCandidate
        {
            Id = "t49",
            Lat = (latMin + latMax) / 2.0,
            Lon = (lonMin + lonMax) / 2.0,
            LatMin = latMin,
            LatMax = latMax,
            LonMin = lonMin,
            LonMax = lonMax,
            ConfidencePercent = 72,
            SignalEdges = 0.55,
            SignalDecay = 0.48,
            SignalRust = 0.14,
            SignalOvergrowth = 0.12,
        };
        var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, GridTilesSize = 1, MinConfidence = 55 };

        var histIntact = new byte[w * h * 4];
        var currCollapsed = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var bi = (y * w + x) * 4;
                histIntact[bi] = 38; histIntact[bi + 1] = 94; histIntact[bi + 2] = 36; histIntact[bi + 3] = 255;
                currCollapsed[bi] = 38; currCollapsed[bi + 1] = 94; currCollapsed[bi + 2] = 36; currCollapsed[bi + 3] = 255;

                // Shifted (+6, -6) px in historical Wayback tile (beyond legacy +-4 px window)
                var hx = x - 6;
                var hy = y + 6;
                if (hx is >= 72 and < 184 && hy is >= 72 and < 184)
                {
                    histIntact[bi] = 166; histIntact[bi + 1] = 168; histIntact[bi + 2] = 170;
                }
                if (x is >= 72 and < 184 && y is >= 72 and < 184)
                {
                    var collapsedHole = ((x - 72) % 24) is >= 6 and < 16 && ((y - 72) % 24) is >= 6 and < 16;
                    if (collapsedHole)
                    {
                        currCollapsed[bi] = 24; currCollapsed[bi + 1] = 26; currCollapsed[bi + 2] = 26;
                    }
                    else
                    {
                        currCollapsed[bi] = 166; currCollapsed[bi + 1] = 168; currCollapsed[bi + 2] = 170;
                    }
                }
            }
        }

        var resCollapse6 = SatelliteAnalyzer.VerifyCandidateAcrossTime(
            cand,
            new Dictionary<(int, int), byte[]> { [(tx, ty)] = histIntact },
            tx, ty, 1, 1, 18, opts, "2020-07-15",
            new Dictionary<(int, int), byte[]> { [(tx, ty)] = currCollapsed });
        AssertTrue(resCollapse6.Confirmed && resCollapse6.ConfidenceDelta >= 10,
            $"6px shifted progressive collapse should align and confirm >=+10, got delta={resCollapse6.ConfidenceDelta} ({resCollapse6.Note})");
    }),
    ("50. ReconModelCatalog parses GitHub .onnx releases, validates URLs/HTML headers, and builds compact train commands", () =>
    {
        AssertTrue(ReconModelCatalog.SupportedArchitectures.Count >= 3, "At least 3 supported architectures");
        var smallCmd = ReconModelCatalog.BuildTrainingCommand("mobilenetv3_small_100", 25);
        AssertTrue(smallCmd.Contains("--arch mobilenetv3_small_100 --epochs 25"), $"Unexpected small train cmd: {smallCmd}");
        var fallbackCmd = ReconModelCatalog.BuildTrainingCommand("unknown_arch", 15);
        AssertTrue(fallbackCmd.Contains("--arch efficientnet_b0"), $"Fallback train cmd should default to efficientnet_b0, got {fallbackCmd}");

        AssertTrue(ReconModelCatalog.ValidateModelDownloadUrl("https://example.com/recon-model.onnx").IsValid, "HTTPS URL valid");
        AssertTrue(!ReconModelCatalog.ValidateModelDownloadUrl("ftp://example.com/model.onnx").IsValid, "FTP URL rejected");
        AssertTrue(!ReconModelCatalog.ValidateModelDownloadUrl("  ").IsValid, "Blank URL rejected");

        AssertTrue(ReconModelCatalog.LooksLikeHtmlResponse("<!DOCTYPE html><html><body>404</body></html>"u8), "HTML doctype rejected");
        AssertTrue(!ReconModelCatalog.LooksLikeHtmlResponse(new byte[] { 0x08, 0x08, 0x12, 0x07, 0x70, 0x79, 0x74, 0x6F }), "ONNX protobuf header allowed");

        var releasesJson = """
        [
          {
            "tag_name": "v1.0.0",
            "name": "Stage 2 Light Models",
            "draft": false,
            "published_at": "2026-12-15T10:00:00Z",
            "assets": [
              {
                "name": "Urbex-T-win-x64.exe",
                "state": "uploaded",
                "size": 75000000,
                "browser_download_url": "https://github.com/Mindor4ik/Urbex-T/releases/download/v1.0.0/Urbex-T-win-x64.exe"
              },
              {
                "name": "recon-mobilenetv3.onnx",
                "state": "uploaded",
                "size": 8942100,
                "browser_download_url": "https://github.com/Mindor4ik/Urbex-T/releases/download/v1.0.0/recon-mobilenetv3.onnx"
              },
              {
                "name": "tiny-broken.onnx",
                "state": "uploaded",
                "size": 1024,
                "browser_download_url": "https://github.com/Mindor4ik/Urbex-T/releases/download/v1.0.0/tiny-broken.onnx"
              }
            ]
          },
          {
            "tag_name": "v0.9-draft",
            "draft": true,
            "assets": [
              {
                "name": "draft-model.onnx",
                "state": "uploaded",
                "size": 16000000,
                "browser_download_url": "https://github.com/Mindor4ik/Urbex-T/releases/download/v0.9/draft-model.onnx"
              }
            ]
          }
        ]
        """;

        var assets = ReconModelCatalog.ParseGitHubReleasesJson(releasesJson);
        AssertEqual(assets.Count, 1, $"Should extract exactly 1 valid uploaded .onnx asset, got {assets.Count}");
        AssertEqual(assets[0].AssetName, "recon-mobilenetv3.onnx", "Extracted asset filename");
        AssertEqual(assets[0].ArchHint, "MobileNetV3", "Inferred MobileNetV3 hint");
        AssertEqual(assets[0].ReleaseTag, "v1.0.0", "Release tag preserved");
        AssertTrue(ReconModelCatalog.FormatSizeMb(assets[0].SizeBytes).Contains("8.5"), $"Expected ~8.5 MB label, got {ReconModelCatalog.FormatSizeMb(assets[0].SizeBytes)}");
    }),
    ("51. Multi-core AnalyzeLargeTileGrid produces deterministic results and IsPlaceholderTileBgra early-exits accurately", () =>
    {
        const int tx0 = 178780, ty0 = 80100, cols = 16, rows = 16, zoom = 18;
        var forestTile = new byte[256 * 256 * 4];
        for (var i = 0; i < forestTile.Length; i += 4)
        {
            forestTile[i] = 38;
            forestTile[i + 1] = 94;
            forestTile[i + 2] = 36;
            forestTile[i + 3] = 255;
        }
        AssertTrue(!SatelliteAnalyzer.IsPlaceholderTileBgra(forestTile, 256, 256), "Uniform green forest tile must early-exit as valid terrain, not placeholder");

        var greyPlaceholder = new byte[256 * 256 * 4];
        for (var i = 0; i < greyPlaceholder.Length; i += 4)
        {
            greyPlaceholder[i] = 212;
            greyPlaceholder[i + 1] = 212;
            greyPlaceholder[i + 2] = 212;
            greyPlaceholder[i + 3] = 255;
        }
        AssertTrue(SatelliteAnalyzer.IsPlaceholderTileBgra(greyPlaceholder, 256, 256), "Uniform bright grey tile triggers placeholder check");

        // Paint a large ruined hall with perforated roof holes in tile (tx0 + 12, ty0 + 12) so multi-chunk parallel scan discovers it
        var ruinTile = new byte[256 * 256 * 4];
        Array.Copy(forestTile, ruinTile, forestTile.Length);
        for (var y = 40; y < 216; y++)
        {
            for (var x = 40; x < 216; x++)
            {
                var bi = (y * 256 + x) * 4;
                var pat = ((x / 8) + (y / 8)) % 3;
                if (pat == 0) { ruinTile[bi] = 44; ruinTile[bi + 1] = 74; ruinTile[bi + 2] = 152; }
                else if (pat == 1) { ruinTile[bi] = 28; ruinTile[bi + 1] = 30; ruinTile[bi + 2] = 30; }
                else { ruinTile[bi] = 160; ruinTile[bi + 1] = 162; ruinTile[bi + 2] = 164; }
            }
        }
        AssertTrue(!SatelliteAnalyzer.IsPlaceholderTileBgra(ruinTile, 256, 256), "Textured ruin tile must not be rejected as placeholder");

        var tileGrid = new Dictionary<(int, int), byte[]>(cols * rows);
        for (var ry = 0; ry < rows; ry++)
        {
            for (var rx = 0; rx < cols; rx++)
            {
                var isRuin = rx == 12 && ry == 12;
                tileGrid[(tx0 + rx, ty0 + ry)] = isRuin ? ruinTile : forestTile;
            }
        }

        var opts = new ReconScanOptions { Profile = "all", ScanZoom = zoom, GridTilesSize = cols, MinConfidence = 50 };
        var resA = SatelliteAnalyzer.AnalyzeLargeTileGrid(tileGrid, tx0, ty0, cols, rows, zoom, opts);
        var resB = SatelliteAnalyzer.AnalyzeLargeTileGrid(tileGrid, tx0, ty0, cols, rows, zoom, opts);

        AssertTrue(resA.Candidates.Count >= 1, $"Expected >=1 candidate in multi-core grid scan, got {resA.Candidates.Count}");
        AssertEqual(resA.Candidates.Count, resB.Candidates.Count, "Repeated parallel multi-chunk scans must be deterministic");
        AssertEqual(resA.Candidates[0].Id, resB.Candidates[0].Id, "Top candidate ID must be deterministic across parallel runs");
    }),
    ("52. MapSearchEngine supports DMS/DDM coordinates, wrong keyboard layout, unordered tokens, and fuzzy typos", () =>
    {
        var dmsEn = MapSearchEngine.ParseCoordinateSearch("55°45'20\"N 37°37'02\"E");
        AssertTrue(dmsEn.HasValue, "English DMS coordinates must parse");
        AssertTrue(Math.Abs(dmsEn!.Value.lat - 55.755556) < 0.0002 && Math.Abs(dmsEn.Value.lon - 37.617222) < 0.0002,
            $"Unexpected DMS EN value: {dmsEn.Value}");

        var dmsRu = MapSearchEngine.ParseCoordinateSearch("55°45'20\"С, 37°37'02\"В");
        AssertTrue(dmsRu.HasValue && Math.Abs(dmsRu!.Value.lat - dmsEn.Value.lat) < 0.0001, "Cyrillic DMS coordinates must parse");

        var ddm = MapSearchEngine.ParseCoordinateSearch("55°45.33'S 37°37.03'W");
        AssertTrue(ddm.HasValue && ddm!.Value.lat < -55.75 && ddm.Value.lon < -37.61, $"South/West DDM failed: {ddm}");

        var objects = new List<UrbexObject>
        {
            new()
            {
                Id = "obj-gradirnya",
                Title = "Градирня ТЭЦ-9",
                Category = "industrial",
                Subtype = "заброшенный цех",
                Description = "Высокий бетонный остов градирни у промзоны",
                Lat = 57.15,
                Lon = 65.56,
            },
        };

        // Wrong keyboard layout: "vjcrdf" == "москва", "uhflbhyz" == "градирня"
        var layoutCity = MapSearchEngine.SearchOffline("vjcrdf", objects, 5);
        AssertTrue(layoutCity.Any(r => r.Title == "Москва"), "Wrong keyboard layout 'vjcrdf' should find Москва");

        var layoutObj = MapSearchEngine.SearchOffline("uhflbhyz", objects, 5);
        AssertTrue(layoutObj.Any(r => r.ObjectId == "obj-gradirnya"), "Wrong keyboard layout 'uhflbhyz' should find Градирня ТЭЦ-9");

        // Unordered multi-token across description & subtype
        var multiTok = MapSearchEngine.SearchOffline("промзоны цех", objects, 5);
        AssertTrue(multiTok.Any(r => r.ObjectId == "obj-gradirnya"), "Unordered multi-token query across fields should match");

        // Typo tolerance
        var fuzzyCity = MapSearchEngine.SearchOffline("Екатернибург", objects, 5);
        AssertTrue(fuzzyCity.Any(r => r.Title == "Екатеринбург"), "Typo-tolerant query 'Екатернибург' should find Екатеринбург");
    }),
    ("53. ReconOnnxTensorHelper detects NCHW/NHWC shapes, rejects ImageNet-1000 outputs cleanly, and keeps NCHW/NHWC D4 parity", () =>
    {
        var effLiteStatic = ReconOnnxTensorHelper.ClassifyInputShape([1, 224, 224, 3]);
        AssertTrue(effLiteStatic.IsValid && effLiteStatic.IsNhwc && !effLiteStatic.DynamicBatch, "Static [1, 224, 224, 3] must be valid NHWC");

        var effLiteDynamic = ReconOnnxTensorHelper.ClassifyInputShape([-1, 224, 224, 3]);
        AssertTrue(effLiteDynamic.IsValid && effLiteDynamic.IsNhwc && effLiteDynamic.DynamicBatch, "Dynamic [-1, 224, 224, 3] must be valid NHWC");

        var nchwStatic = ReconOnnxTensorHelper.ClassifyInputShape([1, 3, 224, 224]);
        AssertTrue(nchwStatic.IsValid && !nchwStatic.IsNhwc && !nchwStatic.DynamicBatch, "Static [1, 3, 224, 224] must be valid NCHW");

        var nchwDynamic = ReconOnnxTensorHelper.ClassifyInputShape([-1, 3, 224, 224]);
        AssertTrue(nchwDynamic.IsValid && !nchwDynamic.IsNhwc && nchwDynamic.DynamicBatch, "Dynamic [-1, 3, 224, 224] must be valid NCHW");

        var wrongSpatial = ReconOnnxTensorHelper.ClassifyInputShape([1, 299, 299, 3]);
        AssertTrue(!wrongSpatial.IsValid && wrongSpatial.Error!.Contains("[N, 224, 224, 3]"), "Wrong spatial resolution must be rejected with clear hint");

        AssertTrue(ReconOnnxTensorHelper.ValidateOutputShape([1, 1]).IsValid, "[1, 1] output valid");
        AssertTrue(ReconOnnxTensorHelper.ValidateOutputShape([-1, 2]).IsValid, "[-1, 2] output valid");
        var imagenetOut = ReconOnnxTensorHelper.ValidateOutputShape([1, 1000]);
        AssertTrue(!imagenetOut.IsValid && imagenetOut.Error!.Contains("1000") && imagenetOut.Error!.Contains("ImageNet"),
            $"1000-class ImageNet output must be rejected with specific explanation, got: {imagenetOut.Error}");

        // Verify NCHW vs NHWC preprocessing + all 8 D4 transformations produce identical RGB pixel values
        const int srcW = 32, srcH = 24;
        var bgra = new byte[srcW * srcH * 4];
        for (var y = 0; y < srcH; y++)
        {
            for (var x = 0; x < srcW; x++)
            {
                var off = (y * srcW + x) * 4;
                bgra[off] = (byte)((x * 7 + y * 3) & 0xFF);
                bgra[off + 1] = (byte)((x * 5 + y * 11) & 0xFF);
                bgra[off + 2] = (byte)((x * 13 + y * 2) & 0xFF);
                bgra[off + 3] = 255;
            }
        }

        var nchw = ReconOnnxTensorHelper.PreprocessBgraToNchw(bgra, srcW, srcH, 224);
        var nhwc = ReconOnnxTensorHelper.PreprocessBgraToNhwc(bgra, srcW, srcH, 224);
        AssertEqual(nchw.Length, 3 * 224 * 224, "NCHW buffer length");
        AssertEqual(nhwc.Length, 3 * 224 * 224, "NHWC buffer length");

        const int plane = 224 * 224;
        for (var k = 0; k < 8; k++)
        {
            var tNchw = ReconOnnxTensorHelper.TransformD4Nchw(nchw, k, 224);
            var tNhwc = ReconOnnxTensorHelper.TransformD4Nhwc(nhwc, k, 224);
            for (var p = 0; p < plane; p += 17)
            {
                AssertTrue(Math.Abs(tNchw[p] - tNhwc[p * 3]) < 1e-6f, $"R channel parity mismatch at k={k}, p={p}");
                AssertTrue(Math.Abs(tNchw[plane + p] - tNhwc[p * 3 + 1]) < 1e-6f, $"G channel parity mismatch at k={k}, p={p}");
                AssertTrue(Math.Abs(tNchw[2 * plane + p] - tNhwc[p * 3 + 2]) < 1e-6f, $"B channel parity mismatch at k={k}, p={p}");
            }
        }
    }),
    ("53. ReconModelBuilderGate enforces 4 real action prerequisites and parses trainer epoch progress", () =>
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"urbext_gate_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpRoot);
        try
        {
            var ds = new ReconDatasetStore(tmpRoot);
            var gate = new ReconModelBuilderGate(tmpRoot);

            var r0 = gate.Evaluate(ds);
            AssertTrue(!r0.IsUnlocked && r0.CompletedSteps == 0, "Fresh workspace must start locked (0/4)");

            // Scan alone does not unlock
            gate.RecordScanCompleted();
            var r1 = gate.Evaluate(ds);
            AssertTrue(!r1.IsUnlocked && r1.HasScanStep && r1.CompletedSteps == 1, "Scan unlocks step 1 only");

            // Calibration rejected before PNG minimums exist
            var calFail = gate.RunDatasetCalibration(ds);
            AssertTrue(!calFail.Accepted, "Calibration must fail when <16 PNG crops exist");

            // Create 8 positive + 8 negative real dummy PNG + JSON pairs (16 total)
            var dummyPng = new byte[64];
            dummyPng[0] = 0x89; dummyPng[1] = 0x50; dummyPng[2] = 0x4E; dummyPng[3] = 0x47;
            var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18 };
            for (var i = 0; i < 8; i++)
            {
                ds.RecordFeedback(new ReconCandidate { Id = $"p{i}", ConfidencePercent = 78 + (i % 5) }, true, opts, 0, dummyPng);
                ds.RecordFeedback(new ReconCandidate { Id = $"n{i}", ConfidencePercent = 35 + (i % 5) }, false, opts, 0, dummyPng);
            }

            // Still locked until calibration step actually runs (no toggle)
            var r3 = gate.Evaluate(ds);
            AssertTrue(!r3.IsUnlocked && r3.CompletedSteps == 3 && r3.TotalPng == 16, $"Expected 3/4 before calibration, got {r3.CompletedSteps}/4 (png={r3.TotalPng})");

            var calOk = gate.RunDatasetCalibration(ds);
            AssertTrue(calOk.Accepted, "Calibration succeeds once >=16 PNG crops (+>=4 / ->=4) exist");

            var r4 = gate.Evaluate(ds);
            AssertTrue(r4.IsUnlocked && r4.CompletedSteps == 4 && r4.LastCalibratedThreshold.HasValue, "All 4 completed actions unlock the builder");

            var parsed = ReconModelBuilderGate.ParseTrainerEpochLine("Epoch 07/20 | loss=0.4123 | val_auc=0.9150 | val_f1=0.8400 @ th=0.52");
            AssertTrue(parsed is not null, "Epoch line should parse");
            AssertEqual(parsed!.Epoch, 7, "Parsed epoch");
            AssertEqual(parsed.TotalEpochs, 20, "Parsed total epochs");
            AssertTrue(parsed.ValAuc is > 0.91 && parsed.ValAuc < 0.92, "Parsed val_auc");
            AssertTrue(parsed.ValF1 is > 0.83 && parsed.ValF1 < 0.85, "Parsed val_f1");
            AssertTrue(parsed.BestThreshold is > 0.51 && parsed.BestThreshold < 0.53, "Parsed threshold");
            AssertTrue(ReconModelBuilderGate.ParseTrainerEpochLine("Random log line") is null, "Non-epoch line returns null");
        }
        finally
        {
            try { if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, recursive: true); } catch { }
        }
    }),
    ("ReconDatasetStore: raw unreviewed queue, card triage resolve/undo, dedup & manual sifting", () =>
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"urbext_triage_test_{Guid.NewGuid():N}");
        try
        {
            var ds = new ReconDatasetStore(tmpRoot);
            var dummyPng = new byte[64];
            dummyPng[0] = 0x89; dummyPng[1] = 0x50; dummyPng[2] = 0x4E; dummyPng[3] = 0x47;
            var opts = new ReconScanOptions { Profile = "all", ScanZoom = 18, SatelliteSource = "google" };

            var batch = new List<(ReconCandidate, byte[]?)>
            {
                (new ReconCandidate { Id = "c1", Title = "Завод 1", Lat = 55.7500, Lon = 37.6100, ConfidencePercent = 76 }, dummyPng),
                (new ReconCandidate { Id = "c2", Title = "Дубликат 1", Lat = 55.7501, Lon = 37.6101, ConfidencePercent = 74 }, dummyPng), // within ~30m -> dedup
                (new ReconCandidate { Id = "c3", Title = "Склад 2", Lat = 55.7600, Lon = 37.6200, ConfidencePercent = 62 }, dummyPng),
                (new ReconCandidate { Id = "c4", Title = "Пустой", Lat = 55.7700, Lon = 37.6300, ConfidencePercent = 55 }, null), // no PNG -> skip
                (new ReconCandidate { Id = "c5", Title = "Ферма 3", Lat = 55.7800, Lon = 37.6400, ConfidencePercent = 58 }, dummyPng),
            };

            var added = ds.RecordUnreviewedBatch(batch, opts, 0.01);
            AssertEqual(added, 3, "Should enqueue 3 unique PNG raw crops");
            AssertEqual(ds.GetUnreviewedCount(), 3, "Unreviewed count should be 3");
            AssertEqual(ds.GetSummary().TotalCount, 0, "Unreviewed queue must not pollute labeled summary");
            AssertEqual(ds.GetPngCounts().TotalPng, 0, "Unreviewed queue must not pollute labeled PNG counts");

            // Re-scanning same area adds 0 duplicates
            AssertEqual(ds.RecordUnreviewedBatch(batch, opts, 0.01), 0, "Repeated scan should dedup existing raw crops");

            var queue = ds.LoadUnreviewedSamples();
            AssertEqual(queue.Count, 3, "Should load 3 unreviewed cards");
            AssertTrue(queue.All(s => s.Label == -1 && File.Exists(ds.GetSampleCropPath(s)!)), "All cards have Label=-1 and existing crop");

            // Resolve first as positive, second as negative
            var firstId = queue[0].SampleId;
            var secondId = queue[1].SampleId;
            var thirdId = queue[2].SampleId;

            AssertTrue(ds.ResolveUnreviewed(firstId, isPositive: true), "Resolve first as positive");
            AssertTrue(ds.ResolveUnreviewed(secondId, isPositive: false), "Resolve second as negative");
            AssertEqual(ds.GetUnreviewedCount(), 1, "1 card should remain unreviewed");
            AssertEqual(ds.GetPngCounts().PositivePng, 1, "Positive PNG count = 1");
            AssertEqual(ds.GetPngCounts().NegativePng, 1, "Negative PNG count = 1");

            // Undo second back to unreviewed
            AssertTrue(ds.UndoReviewToUnreviewed(secondId, wasPositive: false), "Undo second back to queue");
            AssertEqual(ds.GetUnreviewedCount(), 2, "Unreviewed count back to 2 after undo");
            AssertEqual(ds.GetPngCounts().NegativePng, 0, "Negative PNG count back to 0");

            // Delete third card from queue
            AssertTrue(ds.DeleteUnreviewed(thirdId), "Delete third unreviewed card");
            AssertEqual(ds.GetUnreviewedCount(), 1, "1 card remains after delete");

            // Manual sifting: relabel positive -> negative and verify filter
            AssertTrue(ds.RelabelSample(firstId, currentIsPositive: true, newIsPositive: false), "Flip positive to negative");
            AssertEqual(ds.LoadLabeledSamplesWithCrops("positive").Count, 0, "Positive filter empty after flip");
            AssertEqual(ds.LoadLabeledSamplesWithCrops("negative").Count, 1, "Negative filter has 1 after flip");
            AssertEqual(ds.LoadLabeledSamplesWithCrops("all").Count, 1, "All filter has 1");

            // Delete labeled sample
            AssertTrue(ds.DeleteLabeledSample(firstId, isPositive: false), "Delete labeled sample");
            AssertEqual(ds.GetPngCounts().TotalPng, 0, "All labeled PNGs removed");

            // Raw image import skips unsupported extensions
            var imgPath = Path.Combine(tmpRoot, "sample_ext.png");
            var txtPath = Path.Combine(tmpRoot, "ignore_me.txt");
            File.WriteAllBytes(imgPath, dummyPng);
            File.WriteAllText(txtPath, "hello world");
            AssertEqual(ds.ImportRawImagesToUnreviewed([imgPath, txtPath]), 1, "Import should take image only");
            AssertEqual(ds.GetUnreviewedCount(), 2, "Queue now has 2 cards after import");

            // Path traversal guard
            AssertTrue(!ds.DeleteUnreviewed("../evil"), "Path traversal must be rejected");
            AssertTrue(!ds.ResolveUnreviewed("../evil", true), "Path traversal must be rejected");
        }
        finally
        {
            try { if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, recursive: true); } catch { }
        }
    }),
    ("SatelliteAnalyzer & AppSettings: RelaxedCvMode catches dark forest compound & flags roundtrip .urbexdb", () =>
    {
        var defaults = new AppSettings();
        AssertTrue(!defaults.ReconDisableAiInScan, "ReconDisableAiInScan defaults false");
        AssertTrue(!defaults.ReconRelaxedCvMode, "ReconRelaxedCvMode defaults false");

        var payload = SeedData.CreateSeedPayload(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        payload.Settings.ReconDisableAiInScan = true;
        payload.Settings.ReconRelaxedCvMode = true;
        var json = UrbexDbCodec.SerializeUrbexDb(payload, "!testnode");
        var parsed = UrbexDbCodec.ParseAndVerify(json);
        AssertTrue(parsed.Ok && parsed.Bundle is not null, "Should roundtrip .urbexdb with new recon toggles");
        AssertTrue(parsed.Bundle!.Payload.Settings.ReconDisableAiInScan, "ReconDisableAiInScan roundtrips true");
        AssertTrue(parsed.Bundle!.Payload.Settings.ReconRelaxedCvMode, "ReconRelaxedCvMode roundtrips true");

        // Synthetic 256x256 dense pine forest with a dark slate-roofed abandoned barracks in a clearing
        const int w = 256, h = 256;
        var px = new byte[w * h * 4];
        var rng = new Random(42);
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                // Dark green pine canopy background
                px[i] = (byte)(36 + rng.Next(-6, 7));     // B
                px[i + 1] = (byte)(72 + rng.Next(-8, 9)); // G
                px[i + 2] = (byte)(38 + rng.Next(-6, 7)); // R
                px[i + 3] = 255;
            }
        }
        // Sandy/overgrown clearing
        for (var y = 85; y < 175; y++)
        {
            for (var x = 80; x < 180; x++)
            {
                var i = (y * w + x) * 4;
                px[i] = (byte)(95 + rng.Next(-10, 11));
                px[i + 1] = (byte)(118 + rng.Next(-10, 11));
                px[i + 2] = (byte)(112 + rng.Next(-10, 11));
                px[i + 3] = 255;
            }
        }
        // Dark weathered slate roof rectangle with concrete trim, ribs, moss & broken roof openings (no synthetic rust)
        for (var y = 104; y < 152; y++)
        {
            for (var x = 100; x < 160; x++)
            {
                var i = (y * w + x) * 4;
                var border = (x < 103 || x >= 157 || y < 107 || y >= 149);
                var hole = ((x >= 112 && x <= 122 && y >= 116 && y <= 128) || (x >= 134 && x <= 146 && y >= 122 && y <= 136));
                var rib = (x % 6 < 2) ? 28 : 0;
                var moss = ((x + y) % 9 == 0) ? 22 : 0;
                if (border)
                {
                    px[i] = 162; px[i + 1] = 168; px[i + 2] = 165; px[i + 3] = 255;
                }
                else if (hole)
                {
                    px[i] = 14; px[i + 1] = 16; px[i + 2] = 15; px[i + 3] = 255;
                }
                else
                {
                    px[i] = (byte)Math.Clamp(62 + rib + rng.Next(-6, 7), 0, 255);
                    px[i + 1] = (byte)Math.Clamp(68 + rib + moss + rng.Next(-6, 7), 0, 255);
                    px[i + 2] = (byte)Math.Clamp(64 + rib + rng.Next(-6, 7), 0, 255);
                    px[i + 3] = 255;
                }
            }
        }

        var relaxedOpts = new ReconScanOptions
        {
            Profile = "all",
            ScanZoom = 18,
            GridTilesSize = 1,
            MinConfidence = 42,
            ExcludeKnownObjects = false,
            RelaxedCvMode = true,
        };
        var relaxedRes = SatelliteAnalyzer.AnalyzeStandaloneImage(w, h, px, 60.0, 30.0, 0.30, relaxedOpts);
        AssertTrue(relaxedRes.Candidates.Count >= 1, $"RelaxedCvMode should detect dark-roofed forest barracks (got {relaxedRes.Candidates.Count})");
        AssertTrue(relaxedRes.Candidates[0].Reasons.Any(r => r.Contains("Широкое КЗ", StringComparison.Ordinal)),
            "RelaxedCvMode candidates should include relaxed-CV reason tag");
    }),
    ("SatelliteAnalyzer & AppSettings: 3-tier ReconDetectionMode roundtrip, dense windows, and blend weights", () =>
    {
        var defaults = new AppSettings();
        AssertEqual(defaults.ReconDetectionMode, "cv", "ReconDetectionMode defaults to cv");
        AssertEqual(defaults.ReconBroadAiBlendWeightPercent, 58, "ReconBroadAiBlendWeightPercent defaults to 58");
        AssertEqual(defaults.ReconDenseAiBlendWeightPercent, 82, "ReconDenseAiBlendWeightPercent defaults to 82");

        var payload = SeedData.CreateSeedPayload(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        payload.Settings.ReconDetectionMode = "ai_dense";
        payload.Settings.ReconDisableAiInScan = false;
        payload.Settings.ReconRelaxedCvMode = true;
        payload.Settings.ReconBroadAiBlendWeightPercent = 64;
        payload.Settings.ReconDenseAiBlendWeightPercent = 90;
        var json = UrbexDbCodec.SerializeUrbexDb(payload, "!testnode");
        var parsed = UrbexDbCodec.ParseAndVerify(json);
        AssertTrue(parsed.Ok && parsed.Bundle is not null, "Should roundtrip .urbexdb with ReconDetectionMode");
        AssertEqual(parsed.Bundle!.Payload.Settings.ReconDetectionMode, "ai_dense", "ReconDetectionMode roundtrips ai_dense");
        AssertEqual(parsed.Bundle!.Payload.Settings.ReconBroadAiBlendWeightPercent, 64, "Broad AI weight roundtrips 64");
        AssertEqual(parsed.Bundle!.Payload.Settings.ReconDenseAiBlendWeightPercent, 90, "Dense AI weight roundtrips 90");

        // Legacy / invalid fallback normalization
        var invalidPayload = SeedData.CreateSeedPayload(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        invalidPayload.Settings.ReconDetectionMode = "unknown_mode";
        invalidPayload.Settings.ReconDisableAiInScan = false;
        invalidPayload.Settings.ReconRelaxedCvMode = true;
        invalidPayload.Settings.ReconBroadAiBlendWeightPercent = 0;
        invalidPayload.Settings.ReconDenseAiBlendWeightPercent = 150;
        var invalidParsed = UrbexDbCodec.ParseAndVerify(UrbexDbCodec.SerializeUrbexDb(invalidPayload, "!testnode"));
        AssertTrue(invalidParsed.Ok && invalidParsed.Bundle is not null, "Should parse invalid ReconDetectionMode safely");
        AssertEqual(invalidParsed.Bundle!.Payload.Settings.ReconDetectionMode, "broad_cv_ai", "Invalid mode falls back to broad_cv_ai when relaxed+AI enabled");
        AssertEqual(invalidParsed.Bundle!.Payload.Settings.ReconBroadAiBlendWeightPercent, 58, "Zero broad AI weight falls back to 58");
        AssertEqual(invalidParsed.Bundle!.Payload.Settings.ReconDenseAiBlendWeightPercent, 98, "Out-of-range dense AI weight clamps to 98");

        // Dense window grid & maxWindows cap
        var windows = SatelliteAnalyzer.BuildDenseScanWindows(
            512,
            512,
            py => 55.0 - py * 0.0001,
            px => 37.0 + px * 0.0001,
            windowPx: 224,
            stridePx: 112,
            maxWindows: 36);
        AssertTrue(windows.Count > 0 && windows.Count <= 36, $"Dense windows count should be bounded (got {windows.Count})");
        AssertTrue(windows.All(win => win.CropW == 224 && win.CropH == 224), "Dense windows must be 224x224 on >=224px chunks");
        AssertTrue(windows.Any(win => win.CropX + win.CropW == 512) && windows.Any(win => win.CropY + win.CropH == 512),
            "Dense windows must cover right/bottom edges");

        // Skippable window guard: skip uniform/water/snow, keep textured forest
        var flatBuf = new byte[64 * 64 * 4];
        for (var i = 0; i < flatBuf.Length; i += 4) { flatBuf[i] = 100; flatBuf[i + 1] = 100; flatBuf[i + 2] = 100; flatBuf[i + 3] = 255; }
        AssertTrue(SatelliteAnalyzer.IsSkippableDenseWindow(flatBuf, 64, 64), "Uniform flat window should be skipped");

        var snowBuf = new byte[64 * 64 * 4];
        for (var i = 0; i < snowBuf.Length; i += 4) { snowBuf[i] = 245; snowBuf[i + 1] = 242; snowBuf[i + 2] = 240; snowBuf[i + 3] = 255; }
        AssertTrue(SatelliteAnalyzer.IsSkippableDenseWindow(snowBuf, 64, 64), "Snow window should be skipped");

        var waterBuf = new byte[64 * 64 * 4];
        var rng = new Random(7);
        for (var i = 0; i < waterBuf.Length; i += 4)
        {
            var jitter = rng.Next(-6, 7);
            waterBuf[i] = (byte)Math.Clamp(72 + jitter, 0, 255);     // B
            waterBuf[i + 1] = (byte)Math.Clamp(44 + jitter, 0, 255); // G
            waterBuf[i + 2] = (byte)Math.Clamp(22 + jitter, 0, 255); // R
            waterBuf[i + 3] = 255;
        }
        AssertTrue(SatelliteAnalyzer.IsSkippableDenseWindow(waterBuf, 64, 64), "Water window should be skipped");

        var forestBuf = new byte[64 * 64 * 4];
        for (var i = 0; i < forestBuf.Length; i += 4)
        {
            var v = rng.Next(-22, 23);
            forestBuf[i] = (byte)Math.Clamp(34 + v, 0, 255);
            forestBuf[i + 1] = (byte)Math.Clamp(78 + v, 0, 255);
            forestBuf[i + 2] = (byte)Math.Clamp(38 + v, 0, 255);
            forestBuf[i + 3] = 255;
        }
        AssertTrue(!SatelliteAnalyzer.IsSkippableDenseWindow(forestBuf, 64, 64), "Textured dark forest window must NOT be skipped");

        // Dense AI candidate & blend weight ordering
        var cand = SatelliteAnalyzer.BuildDenseAiCandidate(windows[0], 0.87, 0.45);
        AssertTrue(cand.MlModelScore is > 0.86 && cand.ConfidencePercent >= 85, "Dense AI candidate should record model score and confidence");
        AssertTrue(cand.Reasons.Any(r => r.Contains("Прямой скан ИИ", StringComparison.Ordinal)),
            "Dense AI candidate should carry direct AI scan reason");

        var blendedHigh = SatelliteAnalyzer.BlendHeuristicAndModelScore(0.45, 0.85, 0.58);
        var blendedMax = SatelliteAnalyzer.BlendHeuristicAndModelScore(0.45, 0.85, 0.82);
        AssertTrue(blendedMax > blendedHigh, $"0.82 AI weight ({blendedMax:F3}) should outweigh 0.58 ({blendedHigh:F3}) when model is confident");
    }),
    ("ReconDatasetStore: ModelVersion/ModelThreshold persistence and uncertainty queue sorting", () =>
    {
        AssertEqual(ReconDatasetStore.TargetDatasetSize, 1000, "TargetDatasetSize should be 1000");

        var tmpRoot = Path.Combine(Path.GetTempPath(), $"urbext_ds_meta_{Guid.NewGuid():N}");
        try
        {
            var ds = new ReconDatasetStore(tmpRoot);
            var fakePng = Enumerable.Repeat((byte)0x42, 64).ToArray();
            var opts = new ReconScanOptions
            {
                ScanZoom = 18,
                ActiveModelVersion = "efficientnet_b0-20261218-120000",
                ActiveModelThreshold = 0.67,
            };

            ds.RecordUnreviewedBatch(
            [
                (new ReconCandidate { Id = "c_high", Title = "High", Lat = 55.10, Lon = 37.10, MlModelScore = 0.92 }, fakePng),
                (new ReconCandidate { Id = "c_mid", Title = "Mid", Lat = 55.20, Lon = 37.20, MlModelScore = 0.52 }, fakePng),
                (new ReconCandidate { Id = "c_none", Title = "NoAi", Lat = 55.30, Lon = 37.30, MlModelScore = null }, fakePng),
                (new ReconCandidate { Id = "c_low", Title = "Low", Lat = 55.40, Lon = 37.40, MlModelScore = 0.14 }, fakePng),
            ], opts);

            var queue = ds.LoadUnreviewedSamples();
            AssertEqual(queue.Count, 4, "Should load all 4 unreviewed samples");
            AssertEqual(queue[0].CandidateId, "c_mid", "Closest MlModelScore to 0.5 (0.52) must be first");
            AssertEqual(queue[1].CandidateId, "c_low", "Next closest to 0.5 (0.14, dist 0.36) must be second");
            AssertEqual(queue[2].CandidateId, "c_high", "Next closest to 0.5 (0.92, dist 0.42) must be third");
            AssertEqual(queue[3].CandidateId, "c_none", "Samples without MlModelScore must follow");
            AssertEqual(queue[0].ModelVersion, "efficientnet_b0-20261218-120000", "ModelVersion persisted on sample");
            AssertTrue(queue[0].ModelThreshold is > 0.669 and < 0.671, "ModelThreshold persisted on sample");
        }
        finally
        {
            try { if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, recursive: true); } catch { }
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
