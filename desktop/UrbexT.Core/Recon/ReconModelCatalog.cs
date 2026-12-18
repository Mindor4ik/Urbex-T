using System.Globalization;
using System.Text;
using System.Text.Json;

namespace UrbexT.Core.Recon;

public sealed record ReconModelArchPreset(
    string Id,
    string DisplayLabel,
    string Description);

public sealed record GitHubReleaseModelAsset(
    string AssetName,
    string ReleaseTag,
    string ReleaseName,
    string DownloadUrl,
    long SizeBytes,
    DateTimeOffset? PublishedAt,
    string ArchHint)
{
    public string DisplayLabel =>
        $"{AssetName} ({ArchHint}, {ReconModelCatalog.FormatSizeMb(SizeBytes)}, {ReleaseTag})";
}

public sealed record ModelDownloadUrlCheck(
    bool IsValid,
    string? NormalizedUrl,
    string? Error);

public static class ReconModelCatalog
{
    public const long MinValidOnnxAssetBytes = 100_000L;
    public const string DefaultArchId = "efficientnet_b0";

    public static IReadOnlyList<ReconModelArchPreset> SupportedArchitectures { get; } =
    [
        new("mobilenetv3_small_100", "MobileNetV3-Small (быстрый, ~6–9 МБ)", "Лёгкая модель для CPU и слабых ПК"),
        new("efficientnet_b0", "EfficientNet-B0 (баланс, ~16–20 МБ)", "Оптимальный баланс точности и скорости"),
        new("resnet18", "ResNet-18 (стабильный, ~44 МБ)", "Классическая свёрточная сеть для малых датасетов"),
        new("convnext_nano", "ConvNeXt-Nano (высокая точность)", "Современная архитектура для сложных спутниковых сцен"),
    ];

    public static string BuildTrainingCommand(string? archId, int epochs = 20)
    {
        var normalized = (archId ?? string.Empty).Trim();
        var resolved = SupportedArchitectures.Any(a => string.Equals(a.Id, normalized, StringComparison.Ordinal))
            ? normalized
            : DefaultArchId;
        var clampedEpochs = Math.Clamp(epochs, 1, 200);
        return $"python desktop/ml/train_recon_classifier.py --arch {resolved} --epochs {clampedEpochs}";
    }

    public static ModelDownloadUrlCheck ValidateModelDownloadUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
            return new ModelDownloadUrlCheck(false, null, "Укажите ссылку на ONNX-файл.");

        var trimmed = rawUrl.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
            return new ModelDownloadUrlCheck(false, null, "Некорректный формат ссылки.");

        if (uri.Scheme is not ("https" or "http"))
            return new ModelDownloadUrlCheck(false, null, "Поддерживаются только ссылки HTTP/HTTPS.");

        if (string.IsNullOrWhiteSpace(uri.Host))
            return new ModelDownloadUrlCheck(false, null, "В ссылке отсутствует домен.");

        return new ModelDownloadUrlCheck(true, uri.AbsoluteUri, null);
    }

    public static bool LooksLikeHtmlResponse(ReadOnlySpan<byte> header)
    {
        if (header.IsEmpty) return false;
        var len = Math.Min(header.Length, 256);
        var slice = header[..len];

        // Skip UTF-8 BOM if present
        if (slice.Length >= 3 && slice[0] == 0xEF && slice[1] == 0xBB && slice[2] == 0xBF)
            slice = slice[3..];

        var text = Encoding.UTF8.GetString(slice).TrimStart();
        if (text.Length == 0) return false;

        return text.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("<head", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("<body", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("<script", StringComparison.OrdinalIgnoreCase);
    }

    public static List<GitHubReleaseModelAsset> ParseGitHubReleasesJson(string json)
    {
        var result = new List<GitHubReleaseModelAsset>();
        if (string.IsNullOrWhiteSpace(json)) return result;

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
            return result;

        foreach (var rel in doc.RootElement.EnumerateArray())
        {
            if (rel.ValueKind != JsonValueKind.Object) continue;
            if (rel.TryGetProperty("draft", out var draftEl) && draftEl.ValueKind == JsonValueKind.True)
                continue;

            var tag = GetString(rel, "tag_name") ?? string.Empty;
            var relName = GetString(rel, "name") ?? tag;
            DateTimeOffset? publishedAt = null;
            if (GetString(rel, "published_at") is { Length: > 0 } pubRaw &&
                DateTimeOffset.TryParse(pubRaw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedDate))
            {
                publishedAt = parsedDate;
            }

            if (!rel.TryGetProperty("assets", out var assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var asset in assetsEl.EnumerateArray())
            {
                if (asset.ValueKind != JsonValueKind.Object) continue;
                var name = GetString(asset, "name");
                if (string.IsNullOrWhiteSpace(name) || !name.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (asset.TryGetProperty("state", out var stateEl) && stateEl.ValueKind == JsonValueKind.String)
                {
                    var state = stateEl.GetString();
                    if (!string.Equals(state, "uploaded", StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                var size = asset.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out var sVal) ? sVal : 0L;
                if (size < MinValidOnnxAssetBytes)
                    continue;

                var dlUrl = GetString(asset, "browser_download_url");
                if (string.IsNullOrWhiteSpace(dlUrl))
                    continue;

                result.Add(new GitHubReleaseModelAsset(
                    name,
                    tag,
                    relName,
                    dlUrl,
                    size,
                    publishedAt,
                    InferArchHint(name)));
            }
        }

        result.Sort((a, b) => Nullable.Compare(b.PublishedAt, a.PublishedAt));
        return result;
    }

    public static string FormatSizeMb(long bytes)
    {
        if (bytes <= 0) return "0.0 МБ";
        var mb = bytes / (1024.0 * 1024.0);
        return $"{mb.ToString("0.0", CultureInfo.InvariantCulture)} МБ";
    }

    private static string InferArchHint(string assetName)
    {
        var lower = assetName.ToLowerInvariant();
        if (lower.Contains("mobilenetv3") || lower.Contains("mobilenet")) return "MobileNetV3";
        if (lower.Contains("efficientnet") || lower.Contains("effnet")) return "EfficientNet";
        if (lower.Contains("convnext")) return "ConvNeXt";
        if (lower.Contains("resnet")) return "ResNet";
        if (lower.Contains("yolo")) return "YOLO";
        return "ONNX";
    }

    private static string? GetString(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
