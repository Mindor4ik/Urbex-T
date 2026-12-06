using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Windows.Media.Imaging;

namespace UrbexT.Desktop.Services;

public sealed class TileCacheService
{
    private readonly string _cacheDir;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _netSlots = new(6, 6);
    private readonly ConcurrentDictionary<string, BitmapImage> _memCache = new();
    private readonly ConcurrentDictionary<string, byte> _inFlight = new();

    public TileCacheService(string cacheDirectory)
    {
        _cacheDir = cacheDirectory;
        Directory.CreateDirectory(_cacheDir);
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("UrbexT-Desktop", "1.0"));
    }

    public event Action? TileReady;

    public BitmapImage? GetTileOrFetch(int z, int x, int y)
    {
        var maxTile = 1 << z;
        if (z < 1 || z > 18 || y < 0 || y >= maxTile) return null;
        var wrappedX = ((x % maxTile) + maxTile) % maxTile;
        var key = $"{z}/{wrappedX}/{y}";

        if (_memCache.TryGetValue(key, out var cached))
            return cached;

        var diskPath = Path.Combine(_cacheDir, z.ToString(), $"{wrappedX}_{y}.jpg");
        if (File.Exists(diskPath))
        {
            var bmp = TryLoadBitmap(diskPath);
            if (bmp is not null)
            {
                PutInMemory(key, bmp);
                return bmp;
            }
        }

        if (_inFlight.TryAdd(key, 1))
        {
            _ = FetchTileAsync(z, wrappedX, y, key, diskPath);
        }
        return null;
    }

    private async Task FetchTileAsync(int z, int x, int y, string key, string diskPath)
    {
        try
        {
            await _netSlots.WaitAsync().ConfigureAwait(false);
            try
            {
                var url = $"https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}";
                var bytes = await _http.GetByteArrayAsync(url).ConfigureAwait(false);
                if (bytes.Length > 256)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(diskPath)!);
                    await File.WriteAllBytesAsync(diskPath, bytes).ConfigureAwait(false);
                    var bmp = TryLoadBitmapFromBytes(bytes);
                    if (bmp is not null)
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
        catch
        {
            // Ignore transient tile download failures (offline mode / timeout)
        }
        finally
        {
            _inFlight.TryRemove(key, out _);
        }
    }

    private void PutInMemory(string key, BitmapImage bmp)
    {
        if (_memCache.Count > 320)
        {
            _memCache.Clear();
        }
        _memCache[key] = bmp;
    }

    public (int fileCount, long totalBytes) GetDiskStats()
    {
        if (!Directory.Exists(_cacheDir)) return (0, 0);
        var files = Directory.GetFiles(_cacheDir, "*.jpg", SearchOption.AllDirectories);
        long bytes = 0;
        foreach (var f in files)
        {
            try { bytes += new FileInfo(f).Length; } catch { }
        }
        return (files.Length, bytes);
    }

    public void ClearCache()
    {
        _memCache.Clear();
        if (Directory.Exists(_cacheDir))
        {
            foreach (var dir in Directory.GetDirectories(_cacheDir))
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }

    private static BitmapImage? TryLoadBitmap(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            return TryLoadBitmapFromBytes(bytes);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapImage? TryLoadBitmapFromBytes(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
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
