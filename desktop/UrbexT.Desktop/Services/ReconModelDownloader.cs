using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using UrbexT.Core.Recon;

namespace UrbexT.Desktop.Services;

public sealed record ReconModelDownloadProgress(
    long BytesReceived,
    long? TotalBytes,
    string PhaseLabel)
{
    public double? Percent => TotalBytes is > 0
        ? Math.Clamp(BytesReceived * 100.0 / TotalBytes.Value, 0.0, 100.0)
        : null;
}

public sealed record ReconModelActionResult(
    bool Success,
    string Message,
    OnnxModelProbeResult? Probe = null);

public sealed record GitHubReleaseCatalogFetchResult(
    bool Success,
    IReadOnlyList<GitHubReleaseModelAsset> Assets,
    string Message);

public static class ReconModelDownloader
{
    private static readonly HttpClient ApiHttp = CreateClient(TimeSpan.FromSeconds(15));
    private static readonly HttpClient DownloadHttp = CreateClient(TimeSpan.FromMinutes(10));

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
        };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("UrbexT-Desktop", "1.0"));
        return client;
    }

    public static async Task<GitHubReleaseCatalogFetchResult> FetchGitHubReleaseModelsAsync(CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, ReconModelCatalog.OfficialGitHubReleasesApiUrl);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

            using var resp = await ApiHttp.SendAsync(req, ct).ConfigureAwait(false);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return new GitHubReleaseCatalogFetchResult(
                    true,
                    Array.Empty<GitHubReleaseModelAsset>(),
                    "В репозитории Mindor4ik/Urbex-T пока нет опубликованных релизов с .onnx моделями.");
            }

            if ((int)resp.StatusCode == 403 || (int)resp.StatusCode == 429)
            {
                return new GitHubReleaseCatalogFetchResult(
                    false,
                    Array.Empty<GitHubReleaseModelAsset>(),
                    "GitHub API временно ограничил частоту запросов. Используйте прямую ссылку .onnx ниже или повторите позже.");
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new GitHubReleaseCatalogFetchResult(
                    false,
                    Array.Empty<GitHubReleaseModelAsset>(),
                    $"Ошибка GitHub API: HTTP {(int)resp.StatusCode}.");
            }

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var assets = ReconModelCatalog.ParseGitHubReleasesJson(json);
            if (assets.Count == 0)
            {
                return new GitHubReleaseCatalogFetchResult(
                    true,
                    assets,
                    "В релизах GitHub пока нет готовых .onnx файлов. Укажите прямую ссылку .onnx, выберите файл с диска или обучите модель (~8–16 МБ) на своём датасете.");
            }

            return new GitHubReleaseCatalogFetchResult(
                true,
                assets,
                $"Найдено готовых ONNX-моделей в релизах: {assets.Count}.");
        }
        catch (OperationCanceledException)
        {
            return new GitHubReleaseCatalogFetchResult(false, Array.Empty<GitHubReleaseModelAsset>(), "Запрос релизов отменён.");
        }
        catch (Exception ex)
        {
            return new GitHubReleaseCatalogFetchResult(false, Array.Empty<GitHubReleaseModelAsset>(), $"Не удалось проверить релизы: {ex.Message}");
        }
    }

    public static async Task<ReconModelActionResult> DownloadAndInstallModelAsync(
        string url,
        IProgress<ReconModelDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var urlCheck = ReconModelCatalog.ValidateModelDownloadUrl(url);
        if (!urlCheck.IsValid || urlCheck.NormalizedUrl is null)
        {
            return new ReconModelActionResult(false, urlCheck.Error ?? "Некорректный URL.");
        }

        var modelsDir = ReconModelPaths.DefaultUserModelsDir;
        Directory.CreateDirectory(modelsDir);

        var targetPath = ReconModelPaths.DefaultUserModelFilePath;
        var partPath = Path.Combine(modelsDir, $"recon-model.{Guid.NewGuid():N}.part");
        var bakPath = Path.Combine(modelsDir, $"recon-model.{Guid.NewGuid():N}.bak");

        try
        {
            progress?.Report(new ReconModelDownloadProgress(0, null, "Подключение к серверу..."));

            using var req = new HttpRequestMessage(HttpMethod.Get, urlCheck.NormalizedUrl);
            using var resp = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new ReconModelActionResult(false, $"Сервер вернул HTTP {(int)resp.StatusCode} ({resp.ReasonPhrase}).");
            }

            var mediaType = resp.Content.Headers.ContentType?.MediaType ?? string.Empty;
            if (mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase) ||
                mediaType.Contains("application/xhtml", StringComparison.OrdinalIgnoreCase))
            {
                return new ReconModelActionResult(
                    false,
                    "По ссылке отдаётся HTML-страница, а не бинарный файл .onnx. Используйте прямую ссылку на скачивание файла.");
            }

            var totalBytes = resp.Content.Headers.ContentLength;
            if (totalBytes is > ReconModelCatalog.MaxValidOnnxBytes)
            {
                return new ReconModelActionResult(
                    false,
                    $"Размер файла ({ReconModelCatalog.FormatSizeMb(totalBytes.Value)}) превышает лимит 512 МБ для лёгких Stage 2 моделей.");
            }

            await using (var remoteStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var localStream = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[65536];
                long received = 0;
                var checkedHeader = false;
                var lastReportMs = 0L;

                while (true)
                {
                    var read = await remoteStream.ReadAsync(buffer, ct).ConfigureAwait(false);
                    if (read == 0) break;

                    if (!checkedHeader)
                    {
                        checkedHeader = true;
                        if (ReconModelCatalog.LooksLikeHtmlResponse(buffer.AsSpan(0, read)))
                        {
                            return new ReconModelActionResult(
                                false,
                                "Загруженный поток начинается с HTML/XML вместо бинарной модели ONNX. Проверьте прямую ссылку.");
                        }
                    }

                    received += read;
                    if (received > ReconModelCatalog.MaxValidOnnxBytes)
                    {
                        return new ReconModelActionResult(false, "Превышен максимальный размер модели (512 МБ). Загрузка остановлена.");
                    }

                    await localStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);

                    var nowMs = Environment.TickCount64;
                    if (nowMs - lastReportMs >= 80 || (totalBytes.HasValue && received == totalBytes.Value))
                    {
                        lastReportMs = nowMs;
                        progress?.Report(new ReconModelDownloadProgress(received, totalBytes, "Загрузка модели ONNX..."));
                    }
                }
            }

            var downloadedSize = new FileInfo(partPath).Length;
            if (downloadedSize < ReconModelCatalog.MinValidOnnxBytes)
            {
                return new ReconModelActionResult(
                    false,
                    $"Загруженный файл слишком мал ({ReconModelCatalog.FormatSizeMb(downloadedSize)}) — возможно, ссылка не ведёт к весам ONNX.");
            }

            progress?.Report(new ReconModelDownloadProgress(downloadedSize, downloadedSize, "Проверка совместимости ONNX ([N, 3, 224, 224] / [N, 224, 224, 3])..."));
            var probe = await Task.Run(() => OnnxReconScorer.ValidateModelFile(partPath), ct).ConfigureAwait(false);
            if (!probe.IsValid)
            {
                return new ReconModelActionResult(false, probe.Error ?? "Файл не прошёл проверку ONNX.", probe);
            }

            var swapped = SwapIntoActiveTarget(partPath, targetPath, bakPath);
            if (!swapped.Ok)
            {
                return new ReconModelActionResult(false, swapped.Error ?? "Не удалось установить модель в папку UrbexT.", probe);
            }

            var scorer = OnnxReconScorer.Instance;
            return new ReconModelActionResult(
                true,
                $"Модель установлена ({ReconModelCatalog.FormatSizeMb(probe.FileSizeBytes)}, вход {probe.ShapeLabel}, провайдер: {scorer.ExecutionProviderLabel}).",
                probe);
        }
        catch (OperationCanceledException)
        {
            return new ReconModelActionResult(false, "Загрузка модели отменена.");
        }
        catch (Exception ex)
        {
            return new ReconModelActionResult(false, $"Ошибка загрузки модели: {ex.Message}");
        }
        finally
        {
            TryDeleteQuiet(partPath);
            TryDeleteQuiet(bakPath);
        }
    }

    public static async Task<ReconModelActionResult> InstallLocalModelFileAsync(string sourcePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return new ReconModelActionResult(false, "Выбранный файл .onnx не найден.");

        var modelsDir = ReconModelPaths.DefaultUserModelsDir;
        Directory.CreateDirectory(modelsDir);

        var targetPath = ReconModelPaths.DefaultUserModelFilePath;
        var partPath = Path.Combine(modelsDir, $"recon-model.{Guid.NewGuid():N}.part");
        var bakPath = Path.Combine(modelsDir, $"recon-model.{Guid.NewGuid():N}.bak");

        try
        {
            var probe = await Task.Run(() => OnnxReconScorer.ValidateModelFile(sourcePath), ct).ConfigureAwait(false);
            if (!probe.IsValid)
            {
                return new ReconModelActionResult(false, probe.Error ?? "Файл не прошёл проверку ONNX.", probe);
            }

            if (!string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(targetPath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(sourcePath, partPath, overwrite: true);
                var swapped = SwapIntoActiveTarget(partPath, targetPath, bakPath);
                if (!swapped.Ok)
                {
                    return new ReconModelActionResult(false, swapped.Error ?? "Не удалось скопировать модель.", probe);
                }
            }
            else
            {
                OnnxReconScorer.Instance.ReloadModel();
            }

            var scorer = OnnxReconScorer.Instance;
            return new ReconModelActionResult(
                true,
                $"Локальная модель загружена ({ReconModelCatalog.FormatSizeMb(probe.FileSizeBytes)}, {probe.ShapeLabel}, {scorer.ExecutionProviderLabel}).",
                probe);
        }
        catch (Exception ex)
        {
            return new ReconModelActionResult(false, $"Ошибка импорта модели: {ex.Message}");
        }
        finally
        {
            TryDeleteQuiet(partPath);
            TryDeleteQuiet(bakPath);
        }
    }

    public static ReconModelActionResult DeleteInstalledUserModel()
    {
        var targetPath = ReconModelPaths.DefaultUserModelFilePath;
        try
        {
            if (ReconModelPaths.IsRuntimeSessionActive)
            {
                OnnxReconScorer.Instance.UnloadModel();
            }
            else
            {
                ReconModelPaths.ClearRuntimeState();
            }

            if (File.Exists(targetPath))
            {
                File.Delete(targetPath);
            }

            var hasFallbackModel = ReconModelPaths.FindCandidateModelFile() is not null;
            return new ReconModelActionResult(
                true,
                hasFallbackModel
                    ? "Пользовательская модель удалена; активна встроенная модель из папки приложения."
                    : "Пользовательская модель удалена. Разведка переключена на Stage 1 CV.");
        }
        catch (Exception ex)
        {
            return new ReconModelActionResult(false, $"Не удалось удалить файл модели: {ex.Message}");
        }
    }

    private static (bool Ok, string? Error) SwapIntoActiveTarget(string partPath, string targetPath, string bakPath)
    {
        var hadExisting = File.Exists(targetPath);
        try
        {
            if (ReconModelPaths.IsRuntimeSessionActive)
            {
                OnnxReconScorer.Instance.UnloadModel();
            }
            else
            {
                ReconModelPaths.ClearRuntimeState();
            }

            if (hadExisting)
            {
                File.Move(targetPath, bakPath, overwrite: true);
            }

            File.Move(partPath, targetPath, overwrite: true);
            OnnxReconScorer.Instance.ReloadModel();

            if (!OnnxReconScorer.Instance.IsModelLoaded)
            {
                // Roll back cleanly if DirectML/CPU failed unexpectedly after swap
                OnnxReconScorer.Instance.UnloadModel();
                TryDeleteQuiet(targetPath);
                if (hadExisting && File.Exists(bakPath))
                {
                    File.Move(bakPath, targetPath, overwrite: true);
                    OnnxReconScorer.Instance.ReloadModel();
                }
                return (false, "Модель сохранилась, но не инициализировалась в рантайме ONNX. Прежняя модель сохранена.");
            }

            return (true, null);
        }
        catch (Exception ex)
        {
            try
            {
                if (ReconModelPaths.IsRuntimeSessionActive)
                {
                    OnnxReconScorer.Instance.UnloadModel();
                }
                if (!File.Exists(targetPath) && hadExisting && File.Exists(bakPath))
                {
                    File.Move(bakPath, targetPath, overwrite: true);
                    OnnxReconScorer.Instance.ReloadModel();
                }
            }
            catch
            {
                // Ignore best-effort rollback errors
            }

            return (false, ex.Message);
        }
    }

    private static void TryDeleteQuiet(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Ignore cleanup failure
        }
    }
}
