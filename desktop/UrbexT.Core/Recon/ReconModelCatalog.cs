using System.Globalization;
using System.Text.Json;

namespace UrbexT.Core.Recon;

public sealed record ReconModelArchPreset(
    string Id,
    string Label,
    string ApproxSizeLabel,
    string Notes)
{
    public string DisplayLabel => $"{Label} ({ApproxSizeLabel})";
}

public sealed record GitHubReleaseModelAsset(
    string ReleaseTag,
    string ReleaseName,
    string AssetName,
    string DownloadUrl,
    long SizeBytes,
    string PublishedAtLabel,
    string ArchHint)
{
    public string DisplayLabel =>
        $"{AssetName} · {ReconModelCatalog.FormatSizeMb(SizeBytes)} · {ReleaseTag}";
}

public sealed record ModelUrlValidationResult(bool IsValid, string? NormalizedUrl, string? Error);

public static class ReconModelCatalog
{
    public const string OfficialGitHubReleasesApiUrl =
        "https://api.github.com/repos/Mindor4ik/Urbex-T/releases?per_page=12";

    public const long MinValidOnnxBytes = 100L * 1024L;
    public const long MaxValidOnnxBytes = 512L * 1024L * 1024L;

    public static IReadOnlyList<ReconModelArchPreset> SupportedArchitectures { get; } =
    [
        new(
            "mobilenetv3_small_100",
            "MobileNetV3-Small (ультралёгкая)",
            "~8–10 МБ",
            "Самая быстрая и компактная модель FP32 ONNX для CPU и слабых ПК"),
        new(
            "efficientnet_b0",
            "EfficientNet-B0 (сбалансированная)",
            "~16–20 МБ",
            "Оптимальный баланс точности и скорости для спутниковых кропов 224×224"),
        new(
            "convnext_tiny",
            "ConvNeXt-Tiny (макс. точность)",
            "~108 МБ",
            "Тяжёлая модель высокого качества; рекомендуется GPU DirectML"),
    ];

    public static string BuildTrainingCommand(string archId, int epochs = 20)
    {
        var validArch = SupportedArchitectures.Any(a => string.Equals(a.Id, archId, StringComparison.Ordinal))
            ? archId
            : "efficientnet_b0";
        return $"python desktop/ml/train_recon_classifier.py --arch {validArch} --epochs {Math.Clamp(epochs, 5, 100)}";
    }

    public static string FormatSizeMb(long bytes)
    {
        if (bytes <= 0) return "0 МБ";
        var mb = bytes / (1024.0 * 1024.0);
        return mb < 1.0
            ? $"{Math.Max(1, bytes / 1024)} КБ"
            : $"{mb.ToString("0.0", CultureInfo.InvariantCulture)} МБ";
    }

    public static ModelUrlValidationResult ValidateModelDownloadUrl(string? rawUrl)
    {
        var trimmed = (rawUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return new ModelUrlValidationResult(false, null, "Введите URL файла .onnx.");

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return new ModelUrlValidationResult(false, null, "Некорректный URL. Укажите полную ссылку https://...");

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            return new ModelUrlValidationResult(false, null, "Поддерживаются только ссылки http:// или https://.");
        }

        if (string.IsNullOrWhiteSpace(uri.Host))
            return new ModelUrlValidationResult(false, null, "URL не содержит имени хоста.");

        return new ModelUrlValidationResult(true, uri.AbsoluteUri, null);
    }

    public static bool LooksLikeHtmlResponse(ReadOnlySpan<byte> headerBytes)
    {
        if (headerBytes.IsEmpty) return false;
        var i = 0;
        while (i < headerBytes.Length && (headerBytes[i] == (byte)' ' || headerBytes[i] == (byte)'\t' || headerBytes[i] == (byte)'\r' || headerBytes[i] == (byte)'\n'))
        {
            i++;
        }
        if (i >= headerBytes.Length) return false;
        if (headerBytes[i] != (byte)'<') return false;

        var sliceLen = Math.Min(64, headerBytes.Length - i);
        var ascii = System.Text.Encoding.ASCII.GetString(headerBytes.Slice(i, sliceLen));
        return ascii.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) ||
               ascii.StartsWith("<html", StringComparison.OrdinalIgnoreCase) ||
               ascii.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) ||
               ascii.StartsWith("<head", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<GitHubReleaseModelAsset> ParseGitHubReleasesJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<GitHubReleaseModelAsset>();

        var result = new List<GitHubReleaseModelAsset>();
        using var doc = JsonDocument.Parse(json);

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var rel in doc.RootElement.EnumerateArray())
            {
                ExtractAssetsFromReleaseElement(rel, result);
            }
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            ExtractAssetsFromReleaseElement(doc.RootElement, result);
        }

        return result;
    }

    private static void ExtractAssetsFromReleaseElement(JsonElement rel, List<GitHubReleaseModelAsset> acc)
    {
        if (rel.ValueKind != JsonValueKind.Object) return;
        if (rel.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
            return;

        var tag = rel.TryGetProperty("tag_name", out var tagProp) && tagProp.ValueKind == JsonValueKind.String
            ? tagProp.GetString() ?? "release"
            : "release";
        var relName = rel.TryGetProperty("name", out var nameProp) && nameProp.ValueKind == JsonValueKind.String
            ? nameProp.GetString() ?? tag
            : tag;
        var pubRaw = rel.TryGetProperty("published_at", out var pubProp) && pubProp.ValueKind == JsonValueKind.String
            ? pubProp.GetString() ?? string.Empty
            : string.Empty;
        var pubLabel = pubRaw.Length >= 10 ? pubRaw[..10] : string.Empty;

        if (!rel.TryGetProperty("assets", out var assetsProp) || assetsProp.ValueKind != JsonValueKind.Array)
            return;

        foreach (var asset in assetsProp.EnumerateArray())
        {
            if (asset.ValueKind != JsonValueKind.Object) continue;
            var assetName = asset.TryGetProperty("name", out var an) && an.ValueKind == JsonValueKind.String
                ? an.GetString() ?? string.Empty
                : string.Empty;
            if (!assetName.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
                continue;

            if (asset.TryGetProperty("state", out var stateProp) &&
                stateProp.ValueKind == JsonValueKind.String &&
                !string.Equals(stateProp.GetString(), "uploaded", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var url = asset.TryGetProperty("browser_download_url", out var urlProp) && urlProp.ValueKind == JsonValueKind.String
                ? urlProp.GetString() ?? string.Empty
                : string.Empty;
            var urlCheck = ValidateModelDownloadUrl(url);
            if (!urlCheck.IsValid || urlCheck.NormalizedUrl is null)
                continue;

            var sizeBytes = asset.TryGetProperty("size", out var sizeProp) && sizeProp.TryGetInt64(out var sz)
                ? sz
                : 0L;
            if (sizeBytes > 0 && (sizeBytes < MinValidOnnxBytes || sizeBytes > MaxValidOnnxBytes))
                continue;

            acc.Add(new GitHubReleaseModelAsset(
                tag,
                relName,
                assetName,
                urlCheck.NormalizedUrl,
                sizeBytes,
                pubLabel,
                InferArchHint(assetName)));
        }
    }

    private static string InferArchHint(string fileName)
    {
        var lower = fileName.ToLowerInvariant();
        if (lower.Contains("mobilenet")) return "MobileNetV3";
        if (lower.Contains("efficientnet")) return "EfficientNet-B0";
        if (lower.Contains("convnext")) return "ConvNeXt-Tiny";
        return "ONNX 224×224";
    }
}
