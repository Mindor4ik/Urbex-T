using System.IO;
using System.Windows.Media.Imaging;

namespace UrbexT.Desktop.Services;

public static class ImageHelper
{
    public static BitmapImage? LoadBitmapSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        var trimmed = source.Trim();

        try
        {
            if (trimmed.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                var commaIdx = trimmed.IndexOf(',');
                if (commaIdx < 0) return null;
                var base64 = trimmed[(commaIdx + 1)..];
                var bytes = Convert.FromBase64String(base64);
                using var ms = new MemoryStream(bytes);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }

            if (File.Exists(trimmed))
            {
                using var fs = File.OpenRead(trimmed);
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = fs;
                bmp.EndInit();
                if (bmp.CanFreeze && !bmp.IsFrozen) bmp.Freeze();
                return bmp;
            }

            if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(trimmed, UriKind.Absolute);
                bmp.EndInit();
                if (bmp.CanFreeze && !bmp.IsFrozen) bmp.Freeze();
                return bmp;
            }
        }
        catch
        {
            return null;
        }

        return null;
    }

    public static string FileToDataUri(string filePath)
    {
        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var mime = ext switch
        {
            ".png" => "image/png",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            _ => "image/jpeg",
        };
        var bytes = File.ReadAllBytes(filePath);
        return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
    }
}
