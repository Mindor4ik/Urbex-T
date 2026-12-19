using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using UrbexT.Core.Recon;

namespace UrbexT.Desktop.Services;

public sealed record ReconModelDownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    double? Percent,
    string PhaseLabel);

public sealed record ReconModelActionResult(
    bool Success,
    string Message,
    string? InstalledPath = null);

public sealed record GitHubReleaseModelsFetchResult(
    bool Success,
    List<GitHubReleaseModelAsset> Assets,
    string Message);

public static class ReconModelDownloader
{
    public const string DefaultGitHubReleasesApiUrl = "https://api.github.com/repos/Mindor4ik/Urbex-T/releases";
    private const long MaxDownloadBytes = 250L * 1024L * 1024L;

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Urbex-T", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public static async Task<GitHubReleaseModelsFetchResult> FetchGitHubReleaseModelsAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await Http.GetAsync(DefaultGitHubReleasesApiUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new GitHubReleaseModelsFetchResult(
                    false,
                    [],
                    $"GitHub API вернул HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var assets = ReconModelCatalog.ParseGitHubReleasesJson(json);
            if (assets.Count == 0)
            {
                return new GitHubReleaseModelsFetchResult(
                    true,
                    [],
                    "В опубликованных релизах GitHub пока нет готовых ONNX-моделей.");
            }

            return new GitHubReleaseModelsFetchResult(
                true,
                assets,
                $"Найдено готовых ONNX-моделей в релизах: {assets.Count}.");
        }
        catch (OperationCanceledException)
        {
            return new GitHubReleaseModelsFetchResult(false, [], "Запрос списка моделей отменён по таймауту.");
        }
        catch (Exception ex)
        {
            return new GitHubReleaseModelsFetchResult(false, [], $"Не удалось получить релизы GitHub: {ex.Message}");
        }
    }

    public static async Task<ReconModelActionResult> DownloadAndInstallModelAsync(
        string url,
        IProgress<ReconModelDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var urlCheck = ReconModelCatalog.ValidateModelDownloadUrl(url);
        if (!urlCheck.IsValid || urlCheck.NormalizedUrl is null)
            return new ReconModelActionResult(false, urlCheck.Error ?? "Некорректная ссылка на ONNX-модель.");

        Directory.CreateDirectory(ReconModelPaths.DefaultUserModelsDir);
        var tmpPath = Path.Combine(ReconModelPaths.DefaultUserModelsDir, $"download_{Guid.NewGuid():N}.onnx.tmp");

        try
        {
            progress?.Report(new ReconModelDownloadProgress(0, null, null, "Подключение..."));
            using var resp = await Http.GetAsync(urlCheck.NormalizedUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return new ReconModelActionResult(false, $"Сервер вернул HTTP {(int)resp.StatusCode} при скачивании модели.");

            var totalBytes = resp.Content.Headers.ContentLength;
            if (totalBytes is > MaxDownloadBytes)
                return new ReconModelActionResult(false, $"Файл слишком велик ({ReconModelCatalog.FormatSizeMb(totalBytes.Value)}). Лимит: 250 МБ.");

            await using (var remote = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var local = File.Create(tmpPath))
            {
                var buffer = new byte[81920];
                long received = 0;
                var firstChunkChecked = false;
                int read;
                while ((read = await remote.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    if (!firstChunkChecked)
                    {
                        firstChunkChecked = true;
                        if (ReconModelCatalog.LooksLikeHtmlResponse(buffer.AsSpan(0, read)))
                            return new ReconModelActionResult(false, "По ссылке вернулась HTML-страница вместо бинарного ONNX-файла.");
                    }

                    received += read;
                    if (received > MaxDownloadBytes)
                        return new ReconModelActionResult(false, "Превышен лимит размера файла модели (250 МБ).");

                    await local.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    double? pct = totalBytes is > 0 ? Math.Clamp(received * 100.0 / totalBytes.Value, 0.0, 100.0) : null;
                    progress?.Report(new ReconModelDownloadProgress(received, totalBytes, pct, "Скачивание..."));
                }
            }

            progress?.Report(new ReconModelDownloadProgress(totalBytes ?? 0, totalBytes, 100.0, "Проверка ONNX..."));
            var probe = OnnxReconScorer.ValidateModelFile(tmpPath);
            if (!probe.IsValid)
                return new ReconModelActionResult(false, probe.Error ?? "Скачанный файл не прошёл проверку ONNX.");

            return ReplaceActiveUserModel(tmpPath, probe.ShapeLabel);
        }
        catch (OperationCanceledException)
        {
            return new ReconModelActionResult(false, "Скачивание модели отменено.");
        }
        catch (Exception ex)
        {
            return new ReconModelActionResult(false, $"Ошибка скачивания модели: {ex.Message}");
        }
        finally
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
        }
    }

    public static Task<ReconModelActionResult> InstallLocalModelFileAsync(string sourcePath)
    {
        return Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                return new ReconModelActionResult(false, "Выбранный ONNX-файл не найден.");

            var probe = OnnxReconScorer.ValidateModelFile(sourcePath);
            if (!probe.IsValid)
                return new ReconModelActionResult(false, probe.Error ?? "Файл не является совместимой ONNX-моделью.");

            Directory.CreateDirectory(ReconModelPaths.DefaultUserModelsDir);
            var tmpPath = Path.Combine(ReconModelPaths.DefaultUserModelsDir, $"import_{Guid.NewGuid():N}.onnx.tmp");
            var srcDataPath = $"{sourcePath}.data";
            var tmpDataPath = $"{tmpPath}.data";
            var srcMetaPath = Path.ChangeExtension(sourcePath, ".json");
            var hasSrcData = File.Exists(srcDataPath);
            var hasSrcMeta = File.Exists(srcMetaPath);
            try
            {
                File.Copy(sourcePath, tmpPath, overwrite: true);
                if (hasSrcData) File.Copy(srcDataPath, tmpDataPath, overwrite: true);
                return ReplaceActiveUserModel(tmpPath, probe.ShapeLabel, hasSrcData ? tmpDataPath : null, hasSrcMeta ? srcMetaPath : null);
            }
            catch (Exception ex)
            {
                return new ReconModelActionResult(false, $"Не удалось установить модель: {ex.Message}");
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
                try { if (File.Exists(tmpDataPath)) File.Delete(tmpDataPath); } catch { }
            }
        });
    }

    public static ReconModelActionResult DeleteInstalledUserModel()
    {
        try
        {
            OnnxReconScorer.Instance.UnloadModel();
            if (File.Exists(ReconModelPaths.DefaultUserModelFilePath))
                File.Delete(ReconModelPaths.DefaultUserModelFilePath);
            var legacyData = $"{ReconModelPaths.DefaultUserModelFilePath}.data";
            if (File.Exists(legacyData))
                File.Delete(legacyData);
            if (File.Exists(ReconModelPaths.DefaultUserModelMetadataPath))
                File.Delete(ReconModelPaths.DefaultUserModelMetadataPath);
            return new ReconModelActionResult(true, "Пользовательская ONNX-модель удалена. Активен режим Stage 1 CV.");
        }
        catch (Exception ex)
        {
            return new ReconModelActionResult(false, $"Не удалось удалить модель: {ex.Message}");
        }
    }

    private static ReconModelActionResult ReplaceActiveUserModel(
        string validatedTempPath,
        string shapeLabel,
        string? validatedTempDataPath = null,
        string? sourceMetaJsonPath = null)
    {
        Directory.CreateDirectory(ReconModelPaths.DefaultUserModelsDir);
        var targetOnnx = ReconModelPaths.DefaultUserModelFilePath;
        var targetData = $"{targetOnnx}.data";
        var targetMeta = ReconModelPaths.DefaultUserModelMetadataPath;

        OnnxReconScorer.Instance.UnloadModel();
        File.Move(validatedTempPath, targetOnnx, overwrite: true);

        if (!string.IsNullOrEmpty(validatedTempDataPath) && File.Exists(validatedTempDataPath))
        {
            File.Move(validatedTempDataPath, targetData, overwrite: true);
        }
        else if (File.Exists(targetData))
        {
            // Remove legacy .onnx.data only AFTER the new verified single-file .onnx is in place
            try { File.Delete(targetData); } catch { }
        }

        if (!string.IsNullOrEmpty(sourceMetaJsonPath) && File.Exists(sourceMetaJsonPath))
        {
            try { File.Copy(sourceMetaJsonPath, targetMeta, overwrite: true); } catch { }
        }

        OnnxReconScorer.Instance.ReloadModel();
        return new ReconModelActionResult(
            true,
            $"Модель Stage 2 установлена ({shapeLabel}).",
            targetOnnx);
    }
}
