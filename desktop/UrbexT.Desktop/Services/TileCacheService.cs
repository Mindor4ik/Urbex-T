using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows.Media.Imaging;
using UrbexT.Core.Recon;

namespace UrbexT.Desktop.Services;

public sealed record ReconFetchedTile(
    byte[]? Bytes,
    bool FromNetworkFresh,
    bool UsedFallbackProvider);

public sealed class TileCacheService
{
    private static readonly TimeSpan ViewportRevalidateAge = TimeSpan.FromHours(6);
    private static readonly TimeSpan ScanFreshWindow = TimeSpan.FromMinutes(5);

    private static readonly int AdaptiveNetConcurrency = Math.Clamp(Environment.ProcessorCount * 4, 24, 48);

    private readonly string _cacheDir;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _netSlots = new(AdaptiveNetConcurrency, AdaptiveNetConcurrency);
    private readonly ConcurrentDictionary<string, BitmapImage> _memCache = new();
    private readonly ConcurrentQueue<string> _memCacheOrder = new();
    private readonly ConcurrentDictionary<string, byte> _inFlight = new();
    private readonly ConcurrentDictionary<string, Task<ReconFetchedTile>> _inFlightByteFetches = new();
    private readonly ConcurrentDictionary<string, DateTime> _sessionVerifiedUtc = new();
    private volatile string _activeSource = "google";
    private int _pruningMemCache;
    private int _cacheGeneration;

    public TileCacheService(string cacheDirectory)
    {
        _cacheDir = cacheDirectory;
        try
        {
            Directory.CreateDirectory(_cacheDir);
        }
        catch
        {
            // Non-fatal: tile caching will degrade gracefully if directory is unavailable.
        }
        var handler = new SocketsHttpHandler
        {
            MaxConnectionsPerServer = AdaptiveNetConcurrency,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(8),
        };
        _http = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(12),
            DefaultRequestVersion = HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
    }

    public event Action? TileReady;
    public string ActiveSource => _activeSource;

    public void SetActiveSource(string? sourceId)
    {
        var normalized = string.Equals(sourceId, "arcgis", StringComparison.OrdinalIgnoreCase)
            ? "arcgis"
            : "google";
        if (string.Equals(_activeSource, normalized, StringComparison.Ordinal)) return;
        _activeSource = normalized;
        _memCache.Clear();
        _inFlight.Clear();
        TileReady?.Invoke();
    }

    private string GetDiskPath(string source, int z, int wrappedX, int y)
    {
        return string.Equals(source, "arcgis", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(_cacheDir, z.ToString(), $"{wrappedX}_{y}.jpg")
            : Path.Combine(_cacheDir, "google", z.ToString(), $"{wrappedX}_{y}.jpg");
    }

    private static string BuildMemKey(string source, int z, int wrappedX, int y)
        => $"{source}/{z}/{wrappedX}/{y}";

    public BitmapImage? GetTileOrFetch(int z, int x, int y)
    {
        var maxTile = 1 << z;
        if (z < 1 || z > 18 || y < 0 || y >= maxTile) return null;
        var wrappedX = ((x % maxTile) + maxTile) % maxTile;
        var src = _activeSource;
        var key = BuildMemKey(src, z, wrappedX, y);
        var diskPath = GetDiskPath(src, z, wrappedX, y);

        if (_memCache.TryGetValue(key, out var cached))
        {
            TriggerBackgroundRevalidateIfStale(src, z, wrappedX, y, key, diskPath);
            return cached;
        }

        // Offload both disk read and JPEG decode off the UI render thread onto worker threads
        if (_inFlight.TryAdd(key, 1))
        {
            var gen = Volatile.Read(ref _cacheGeneration);
            _ = Task.Run(() => LoadFromDiskOrNetworkAsync(src, z, wrappedX, y, key, diskPath, gen));
        }
        return null;
    }

    private void TriggerBackgroundRevalidateIfStale(string src, int z, int wrappedX, int y, string key, string diskPath)
    {
        if (_sessionVerifiedUtc.ContainsKey(key)) return;
        if (_inFlight.TryAdd(key, 1))
        {
            var gen = Volatile.Read(ref _cacheGeneration);
            _ = Task.Run(async () =>
            {
                try
                {
                    if (File.Exists(diskPath))
                    {
                        var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(diskPath);
                        if (age < ViewportRevalidateAge)
                        {
                            if (gen == Volatile.Read(ref _cacheGeneration))
                            {
                                _sessionVerifiedUtc.TryAdd(key, DateTime.UtcNow);
                            }
                            return;
                        }
                    }

                    await FetchNetworkTileForUiCoreAsync(src, z, wrappedX, y, key, diskPath, gen).ConfigureAwait(false);
                }
                catch
                {
                    // Ignore transient tile revalidation failure
                }
                finally
                {
                    _inFlight.TryRemove(key, out _);
                }
            });
        }
    }

    private async Task LoadFromDiskOrNetworkAsync(string src, int z, int x, int y, string key, string diskPath, int gen)
    {
        try
        {
            if (File.Exists(diskPath))
            {
                var bytes = await File.ReadAllBytesAsync(diskPath).ConfigureAwait(false);
                if (gen != Volatile.Read(ref _cacheGeneration)) return;
                var bmp = TryLoadBitmapFromBytes(bytes);
                if (bmp is not null && gen == Volatile.Read(ref _cacheGeneration))
                {
                    PutInMemory(key, bmp);
                    TileReady?.Invoke();

                    var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(diskPath);
                    if (age < ViewportRevalidateAge)
                    {
                        _sessionVerifiedUtc.TryAdd(key, DateTime.UtcNow);
                        return;
                    }
                }
            }

            if (gen == Volatile.Read(ref _cacheGeneration))
            {
                await FetchNetworkTileForUiCoreAsync(src, z, x, y, key, diskPath, gen).ConfigureAwait(false);
            }
        }
        catch
        {
            // Ignore transient tile download failures (offline mode / timeout)
        }
        finally
        {
            _inFlight.TryRemove(key, out _);
        }
    }

    private async Task FetchNetworkTileForUiCoreAsync(string src, int z, int x, int y, string key, string diskPath, int gen)
    {
        await _netSlots.WaitAsync().ConfigureAwait(false);
        try
        {
            if (gen != Volatile.Read(ref _cacheGeneration)) return;
            var fetched = await FetchFromNetworkWithRevalidationAsync(src, z, x, y, diskPath, gen, CancellationToken.None)
                .ConfigureAwait(false);
            if (gen != Volatile.Read(ref _cacheGeneration)) return;
            if (fetched.Bytes is not null && fetched.FromNetworkFresh)
            {
                var bmp = TryLoadBitmapFromBytes(fetched.Bytes);
                if (bmp is not null && gen == Volatile.Read(ref _cacheGeneration))
                {
                    PutInMemory(key, bmp);
                    TileReady?.Invoke();
                }
            }
        }
        finally
        {
            _netSlots.Release();
        }
    }

    public bool IsTileCached(int z, int x, int y)
    {
        var maxTile = 1 << z;
        if (z < 1 || z > 18 || y < 0 || y >= maxTile) return false;
        var wrappedX = ((x % maxTile) + maxTile) % maxTile;
        var src = _activeSource;
        var key = BuildMemKey(src, z, wrappedX, y);
        if (_memCache.ContainsKey(key)) return true;
        return File.Exists(GetDiskPath(src, z, wrappedX, y));
    }

    public async Task<byte[]?> GetTileBytesOrFetchAsync(int z, int x, int y, CancellationToken ct = default)
    {
        var res = await GetLatestTileBytesAsync(z, x, y, preferFresh: true, ct).ConfigureAwait(false);
        return res.Bytes;
    }

    public Task<ReconFetchedTile> GetLatestTileBytesAsync(
        int z,
        int x,
        int y,
        bool preferFresh = true,
        CancellationToken ct = default,
        bool populateUiCache = true)
    {
        return GetLatestTileBytesForSourceAsync(_activeSource, z, x, y, preferFresh, ct, populateUiCache);
    }

    public async Task<ReconFetchedTile> GetLatestTileBytesForSourceAsync(
        string sourceId,
        int z,
        int x,
        int y,
        bool preferFresh = true,
        CancellationToken ct = default,
        bool populateUiCache = true)
    {
        var maxTile = 1 << z;
        if (z < 1 || z > 18 || y < 0 || y >= maxTile)
            return new ReconFetchedTile(null, false, false);

        var wrappedX = ((x % maxTile) + maxTile) % maxTile;
        var src = string.Equals(sourceId, "arcgis", StringComparison.OrdinalIgnoreCase) ? "arcgis" : "google";
        var key = BuildMemKey(src, z, wrappedX, y);
        var gen = Volatile.Read(ref _cacheGeneration);
        var inFlightKey = $"{gen}:{key}:{(preferFresh ? 'F' : 'C')}:{(populateUiCache ? 'U' : 'R')}";

        var sharedTask = _inFlightByteFetches.GetOrAdd(
            inFlightKey,
            _ => FetchLatestTileBytesCoalescedAsync(src, z, wrappedX, y, key, inFlightKey, preferFresh, populateUiCache, gen));

        return ct.CanBeCanceled
            ? await sharedTask.WaitAsync(ct).ConfigureAwait(false)
            : await sharedTask.ConfigureAwait(false);
    }

    private async Task<ReconFetchedTile> FetchLatestTileBytesCoalescedAsync(
        string src,
        int z,
        int wrappedX,
        int y,
        string key,
        string inFlightKey,
        bool preferFresh,
        bool populateUiCache,
        int gen)
    {
        try
        {
            var diskPath = GetDiskPath(src, z, wrappedX, y);
            var hasDisk = File.Exists(diskPath);

            // Reuse within short active session window or when offline-only cache is preferred
            var recentlyVerified = _sessionVerifiedUtc.TryGetValue(key, out var verifiedUtc) &&
                                   (DateTime.UtcNow - verifiedUtc) <= ScanFreshWindow;
            if (hasDisk && (!preferFresh || recentlyVerified))
            {
                try
                {
                    var existing = await File.ReadAllBytesAsync(diskPath).ConfigureAwait(false);
                    if (existing.Length > 256)
                    {
                        if (populateUiCache && gen == Volatile.Read(ref _cacheGeneration))
                        {
                            var bmp = TryLoadBitmapFromBytes(existing);
                            if (bmp is not null) PutInMemory(key, bmp);
                        }
                        return new ReconFetchedTile(existing, false, false);
                    }
                }
                catch
                {
                    // Fall back to network fetch
                }
            }

            // Network fetch (with conditional If-Modified-Since revalidation when cached on disk)
            try
            {
                await _netSlots.WaitAsync().ConfigureAwait(false);
                try
                {
                    var netResult = await FetchFromNetworkWithRevalidationAsync(src, z, wrappedX, y, diskPath, gen, CancellationToken.None)
                        .ConfigureAwait(false);
                    if (netResult.Bytes is not null)
                    {
                        if (populateUiCache && netResult.FromNetworkFresh && gen == Volatile.Read(ref _cacheGeneration))
                        {
                            var bmp = TryLoadBitmapFromBytes(netResult.Bytes);
                            if (bmp is not null && gen == Volatile.Read(ref _cacheGeneration))
                            {
                                PutInMemory(key, bmp);
                                TileReady?.Invoke();
                            }
                        }
                        return netResult;
                    }
                }
                finally
                {
                    _netSlots.Release();
                }
            }
            catch
            {
                // Fall through to offline disk cache if available
            }

            if (hasDisk)
            {
                try
                {
                    var offlineBytes = await File.ReadAllBytesAsync(diskPath).ConfigureAwait(false);
                    if (offlineBytes.Length > 256)
                    {
                        if (populateUiCache && gen == Volatile.Read(ref _cacheGeneration))
                        {
                            var bmp = TryLoadBitmapFromBytes(offlineBytes);
                            if (bmp is not null) PutInMemory(key, bmp);
                        }
                        return new ReconFetchedTile(offlineBytes, false, false);
                    }
                }
                catch
                {
                    // Ignore disk read failure
                }
            }

            return new ReconFetchedTile(null, false, false);
        }
        finally
        {
            _inFlightByteFetches.TryRemove(inFlightKey, out _);
        }
    }

    private readonly SemaphoreSlim _waybackConfigLock = new(1, 1);
    private WaybackReleaseInfo? _cachedWaybackRelease;
    private List<WaybackReleaseInfo>? _cachedWaybackReleases;
    private DateTime _waybackFetchAttemptedUtc = DateTime.MinValue;

    public async Task<WaybackReleaseInfo?> GetWaybackReleaseAsync(int targetYearsAgo = 5, CancellationToken ct = default)
    {
        if (_cachedWaybackRelease is not null) return _cachedWaybackRelease;
        var list = await GetWaybackReleasesAsync([targetYearsAgo], ct).ConfigureAwait(false);
        return _cachedWaybackRelease ?? list.FirstOrDefault();
    }

    public async Task<List<WaybackReleaseInfo>> GetWaybackReleasesAsync(int[]? targetYearsAgo = null, CancellationToken ct = default)
    {
        if (_cachedWaybackReleases is { Count: > 0 }) return _cachedWaybackReleases;
        if ((DateTime.UtcNow - _waybackFetchAttemptedUtc) < TimeSpan.FromMinutes(15))
            return [];

        await _waybackConfigLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cachedWaybackReleases is { Count: > 0 }) return _cachedWaybackReleases;
            _waybackFetchAttemptedUtc = DateTime.UtcNow;

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            const string waybackUrl = "https://s3-us-west-2.amazonaws.com/config.maptiles.arcgis.com/waybackconfig.json";
            using var res = await _http.GetAsync(waybackUrl, cts.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return [];
            var json = await res.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
            var epochs = SatelliteAnalyzer.ParseWaybackReleasesJson(json, targetYearsAgo ?? [2, 5, 8]);
            _cachedWaybackRelease = SatelliteAnalyzer.ParseWaybackConfigJson(json, 5) ?? epochs.FirstOrDefault();
            if (epochs.Count > 0)
            {
                _cachedWaybackReleases = epochs;
            }
            return epochs;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return [];
        }
        finally
        {
            _waybackConfigLock.Release();
        }
    }

    public async Task<byte[]?> GetWaybackTileBytesAsync(
        WaybackReleaseInfo release,
        int z,
        int x,
        int y,
        CancellationToken ct = default)
    {
        var maxTile = 1 << z;
        if (z < 1 || z > 18 || y < 0 || y >= maxTile) return null;
        var wrappedX = ((x % maxTile) + maxTile) % maxTile;
        var diskPath = Path.Combine(_cacheDir, "wayback", release.ReleaseNum.ToString(), z.ToString(), $"{wrappedX}_{y}.jpg");

        if (File.Exists(diskPath))
        {
            try
            {
                var existing = await File.ReadAllBytesAsync(diskPath, ct).ConfigureAwait(false);
                if (existing.Length > 256) return existing;
            }
            catch
            {
                // Fall back to network fetch
            }
        }

        try
        {
            await _netSlots.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var url = SatelliteAnalyzer.BuildWaybackTileUrl(release, z, wrappedX, y);
                using var res = await _http.GetAsync(url, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
                if (!res.IsSuccessStatusCode) return null;
                var mediaType = res.Content.Headers.ContentType?.MediaType;
                if (!string.IsNullOrEmpty(mediaType) && !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    return null;
                var bytes = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                if (bytes.Length <= 256) return null;
                await TryWriteTileDiskAsync(diskPath, bytes, ct).ConfigureAwait(false);
                return bytes;
            }
            finally
            {
                _netSlots.Release();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private async Task<ReconFetchedTile> FetchFromNetworkWithRevalidationAsync(
        string primarySource,
        int z,
        int wrappedX,
        int y,
        string primaryDiskPath,
        int gen,
        CancellationToken ct)
    {
        var key = BuildMemKey(primarySource, z, wrappedX, y);
        var (status, bytes) = await SendFreshTileRequestAsync(primarySource, z, wrappedX, y, primaryDiskPath, ct)
            .ConfigureAwait(false);

        if (status == HttpStatusCode.NotModified && File.Exists(primaryDiskPath))
        {
            if (gen == Volatile.Read(ref _cacheGeneration))
            {
                try { File.SetLastWriteTimeUtc(primaryDiskPath, DateTime.UtcNow); } catch { }
                _sessionVerifiedUtc[key] = DateTime.UtcNow;
            }
            var diskBytes = await File.ReadAllBytesAsync(primaryDiskPath, ct).ConfigureAwait(false);
            return new ReconFetchedTile(diskBytes.Length > 256 ? diskBytes : null, false, false);
        }

        if (bytes is not null)
        {
            if (gen == Volatile.Read(ref _cacheGeneration))
            {
                await TryWriteTileDiskAsync(primaryDiskPath, bytes, ct).ConfigureAwait(false);
                _sessionVerifiedUtc[key] = DateTime.UtcNow;
            }
            return new ReconFetchedTile(bytes, true, false);
        }

        // If primary source (e.g. Google) returned 403/429/error, try ArcGIS fallback cleanly
        if (!string.Equals(primarySource, "arcgis", StringComparison.OrdinalIgnoreCase))
        {
            var fbDiskPath = GetDiskPath("arcgis", z, wrappedX, y);
            var (fbStatus, fbBytes) = await SendFreshTileRequestAsync("arcgis", z, wrappedX, y, fbDiskPath, ct)
                .ConfigureAwait(false);
            if (fbStatus == HttpStatusCode.NotModified && File.Exists(fbDiskPath))
            {
                var diskBytes = await File.ReadAllBytesAsync(fbDiskPath, ct).ConfigureAwait(false);
                return new ReconFetchedTile(diskBytes.Length > 256 ? diskBytes : null, false, true);
            }
            if (fbBytes is not null)
            {
                if (gen == Volatile.Read(ref _cacheGeneration))
                {
                    await TryWriteTileDiskAsync(fbDiskPath, fbBytes, ct).ConfigureAwait(false);
                }
                return new ReconFetchedTile(fbBytes, true, true);
            }
        }

        return new ReconFetchedTile(null, false, false);
    }

    private static async Task TryWriteTileDiskAsync(string diskPath, byte[] bytes, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(diskPath);
        if (string.IsNullOrEmpty(dir)) return;
        var tmpPath = $"{diskPath}.{Guid.NewGuid():N}.tmp";
        var moved = false;
        try
        {
            Directory.CreateDirectory(dir);
            await File.WriteAllBytesAsync(tmpPath, bytes, ct).ConfigureAwait(false);
            File.Move(tmpPath, diskPath, overwrite: true);
            moved = true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Ignore transient disk/sharing lock from concurrent tile save
        }
        finally
        {
            if (!moved)
            {
                try
                {
                    if (File.Exists(tmpPath)) File.Delete(tmpPath);
                }
                catch
                {
                    // Ignore temp cleanup failure
                }
            }
        }
    }

    private async Task<(HttpStatusCode Status, byte[]? Bytes)> SendFreshTileRequestAsync(
        string source,
        int z,
        int wrappedX,
        int y,
        string? existingDiskPath,
        CancellationToken ct)
    {
        try
        {
            var url = SatelliteAnalyzer.BuildSatelliteTileUrl(source, z, wrappedX, y);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.CacheControl = new CacheControlHeaderValue
            {
                NoCache = true,
                MustRevalidate = true,
            };
            req.Headers.Pragma.ParseAdd("no-cache");
            if (!string.IsNullOrEmpty(existingDiskPath) && File.Exists(existingDiskPath))
            {
                req.Headers.IfModifiedSince = File.GetLastWriteTimeUtc(existingDiskPath);
            }

            using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            if (res.StatusCode == HttpStatusCode.NotModified)
            {
                return (HttpStatusCode.NotModified, null);
            }
            if (!res.IsSuccessStatusCode)
            {
                return (res.StatusCode, null);
            }

            var mediaType = res.Content.Headers.ContentType?.MediaType;
            if (!string.IsNullOrEmpty(mediaType) && !mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                return (res.StatusCode, null);
            }

            var bytes = await res.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return bytes.Length > 256 ? (res.StatusCode, bytes) : (res.StatusCode, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return (HttpStatusCode.ServiceUnavailable, null);
        }
    }

    private void PutInMemory(string key, BitmapImage bmp)
    {
        if (_memCache.TryAdd(key, bmp))
        {
            _memCacheOrder.Enqueue(key);
        }
        else
        {
            _memCache[key] = bmp;
        }

        if (_memCache.Count > 800 && Interlocked.Exchange(ref _pruningMemCache, 1) == 0)
        {
            try
            {
                var removed = 0;
                while (removed < 220 && _memCacheOrder.TryDequeue(out var oldKey))
                {
                    if (_memCache.TryRemove(oldKey, out _)) removed++;
                }
            }
            finally
            {
                Volatile.Write(ref _pruningMemCache, 0);
            }
        }
    }

    public (int fileCount, long totalBytes) GetDiskStats()
    {
        if (!Directory.Exists(_cacheDir)) return (0, 0);
        int count = 0;
        long bytes = 0;
        try
        {
            var dirInfo = new DirectoryInfo(_cacheDir);
            foreach (var fi in dirInfo.EnumerateFiles("*.jpg", SearchOption.AllDirectories))
            {
                count++;
                try { bytes += fi.Length; } catch { }
            }
        }
        catch { }
        return (count, bytes);
    }

    public void ClearCache()
    {
        Interlocked.Increment(ref _cacheGeneration);
        _memCache.Clear();
        while (_memCacheOrder.TryDequeue(out _)) { }
        _inFlight.Clear();
        _inFlightByteFetches.Clear();
        _sessionVerifiedUtc.Clear();
        if (Directory.Exists(_cacheDir))
        {
            foreach (var dir in Directory.GetDirectories(_cacheDir))
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }

    private static BitmapImage? TryLoadBitmapFromBytes(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
