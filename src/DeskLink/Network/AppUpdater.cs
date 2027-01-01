using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DeskLink.Core;

namespace DeskLink.Network;

public sealed record UpdateReleaseInfo(
    string TagName,
    string Version,
    string ReleaseUrl,
    string Notes,
    string? ExeUrl,
    long ExeSize,
    string? ApkUrl,
    string? Sha256SumsUrl,
    bool IsNewer);

public static partial class AppUpdater
{
    private static readonly HttpClient Http = CreateHttpClient();

    public static string LatestReleaseApiUrl =>
        $"https://api.github.com/repos/{AppVersion.RepoOwner}/{AppVersion.RepoName}/releases/latest";

    [GeneratedRegex(@"^([0-9a-fA-F]{64})\s+\*?(.+?)\s*$")]
    private static partial Regex Sha256LineRegex();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"DeskLink/{AppVersion.Current}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static bool IsNewerVersion(string? latestTag, string currentVersion)
    {
        if (!TryParseNormalizedVersion(latestTag, out var latest))
            return false;
        if (!TryParseNormalizedVersion(currentVersion, out var current))
            return false;
        return latest > current;
    }

    public static UpdateReleaseInfo? ParseReleaseJson(string json, string currentVersion)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? string.Empty : string.Empty;
            if (string.IsNullOrWhiteSpace(tag))
                return null;

            string normalizedVersion = tag.Trim().TrimStart('v', 'V');
            string htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() ?? string.Empty : string.Empty;
            string notes = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? string.Empty : string.Empty;

            string? exeUrl = null;
            long exeSize = 0;
            string? apkUrl = null;
            string? shaUrl = null;

            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsEl.EnumerateArray())
                {
                    string name = asset.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? string.Empty : string.Empty;
                    string dlUrl = asset.TryGetProperty("browser_download_url", out var dlEl) ? dlEl.GetString() ?? string.Empty : string.Empty;
                    long size = asset.TryGetProperty("size", out var szEl) && szEl.TryGetInt64(out long s) ? s : 0;

                    if (string.IsNullOrWhiteSpace(dlUrl))
                        continue;

                    if (string.Equals(name, "DeskLink.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        exeUrl = dlUrl;
                        exeSize = size;
                    }
                    else if (string.Equals(name, "DeskLink.apk", StringComparison.OrdinalIgnoreCase))
                    {
                        apkUrl = dlUrl;
                    }
                    else if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        shaUrl = dlUrl;
                    }
                }
            }

            return new UpdateReleaseInfo(
                TagName: tag.Trim(),
                Version: normalizedVersion,
                ReleaseUrl: htmlUrl,
                Notes: notes,
                ExeUrl: exeUrl,
                ExeSize: exeSize,
                ApkUrl: apkUrl,
                Sha256SumsUrl: shaUrl,
                IsNewer: IsNewerVersion(tag, currentVersion));
        }
        catch
        {
            return null;
        }
    }

    public static string? ParseSha256ForFile(string sumsContent, string fileName)
    {
        if (string.IsNullOrWhiteSpace(sumsContent) || string.IsNullOrWhiteSpace(fileName))
            return null;

        string target = fileName.Trim();
        foreach (string rawLine in sumsContent.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Sha256LineRegex().Match(rawLine.Trim());
            if (!match.Success)
                continue;

            string hash = match.Groups[1].Value.ToLowerInvariant();
            string name = match.Groups[2].Value.Trim();
            if (string.Equals(Path.GetFileName(name), target, StringComparison.OrdinalIgnoreCase))
                return hash;
        }

        return null;
    }

    public static async Task<(bool Ok, UpdateReleaseInfo? Release, string Message)> CheckLatestAsync(CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApiUrl);
            using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return (false, null, $"Не удалось проверить обновления (HTTP {(int)resp.StatusCode}).");

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var info = ParseReleaseJson(json, AppVersion.Current);
            if (info is null)
                return (false, null, "Некорректный ответ GitHub Releases.");

            return info.IsNewer
                ? (true, info, $"Доступно обновление {info.TagName}!")
                : (true, info, $"Установлена последняя версия (v{AppVersion.Current}).");
        }
        catch (Exception ex)
        {
            return (false, null, $"Ошибка проверки обновлений: {ex.Message}");
        }
    }

    public static async Task<string> DownloadAndVerifyExeAsync(
        UpdateReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(release.ExeUrl))
            throw new InvalidOperationException("В релизе нет файла DeskLink.exe.");

        string updatesDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeskLink",
            "updates");
        Directory.CreateDirectory(updatesDir);

        string safeVer = Regex.Replace(release.Version, @"[^0-9A-Za-z._-]", "_");
        string finalPath = Path.Combine(updatesDir, $"DeskLink-{safeVer}.exe");
        string tmpPath = finalPath + ".tmp";

        try
        {
            string? expectedHash = null;
            if (!string.IsNullOrWhiteSpace(release.Sha256SumsUrl))
            {
                string sumsText = await Http.GetStringAsync(release.Sha256SumsUrl, ct).ConfigureAwait(false);
                expectedHash = ParseSha256ForFile(sumsText, "DeskLink.exe");
            }

            using var resp = await Http.GetAsync(release.ExeUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            long total = resp.Content.Headers.ContentLength ?? release.ExeSize;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var dst = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                byte[] buffer = new byte[81920];
                long copied = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    sha.AppendData(buffer, 0, read);
                    copied += read;
                    if (total > 0)
                        progress?.Report(Math.Clamp((double)copied / total, 0, 1));
                }
            }

            if (!string.IsNullOrEmpty(expectedHash))
            {
                string actualHash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(tmpPath); } catch { }
                    throw new InvalidOperationException("Контрольная сумма SHA-256 скачанного DeskLink.exe не совпадает!");
                }
            }

            File.Move(tmpPath, finalPath, overwrite: true);
            progress?.Report(1.0);
            return finalPath;
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
            throw;
        }
    }

    public static bool LaunchSelfReplaceScript(string downloadedExePath, out string message)
    {
        string? currentExe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(currentExe) || !File.Exists(downloadedExePath))
        {
            message = "Не удалось подготовить замену DeskLink.exe.";
            return false;
        }

        int currentPid = Environment.ProcessId;
        string scriptPath = Path.Combine(Path.GetTempPath(), $"desklink-update-{Guid.NewGuid():N}.cmd");

        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("setlocal");
        sb.AppendLine($"set \"PID_WAIT={currentPid}\"");
        sb.AppendLine($"set \"SRC={downloadedExePath}\"");
        sb.AppendLine($"set \"DST={currentExe}\"");
        sb.AppendLine("set /a WAIT_TRIES=0");
        sb.AppendLine(":wait_exit");
        sb.AppendLine("tasklist /FI \"PID eq %PID_WAIT%\" 2>NUL | find /I \"%PID_WAIT%\" >NUL");
        sb.AppendLine("if %ERRORLEVEL%==0 (");
        sb.AppendLine("  set /a WAIT_TRIES+=1");
        sb.AppendLine("  if %WAIT_TRIES% GEQ 15 goto do_copy");
        sb.AppendLine("  timeout /t 1 /nobreak >NUL");
        sb.AppendLine("  goto wait_exit");
        sb.AppendLine(")");
        sb.AppendLine(":do_copy");
        sb.AppendLine("set /a COPY_TRIES=0");
        sb.AppendLine(":copy_loop");
        sb.AppendLine("copy /Y \"%SRC%\" \"%DST%\" >NUL 2>&1");
        sb.AppendLine("if %ERRORLEVEL%==0 goto launch");
        sb.AppendLine("set /a COPY_TRIES+=1");
        sb.AppendLine("if %COPY_TRIES% GEQ 5 goto end");
        sb.AppendLine("timeout /t 1 /nobreak >NUL");
        sb.AppendLine("goto copy_loop");
        sb.AppendLine(":launch");
        sb.AppendLine("del /F /Q \"%SRC%\" >NUL 2>&1");
        sb.AppendLine("start \"\" \"%DST%\"");
        sb.AppendLine(":end");
        sb.AppendLine("del /F /Q \"%~f0\" >NUL 2>&1");

        try
        {
            File.WriteAllText(scriptPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{scriptPath}\"\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
            message = "Перезапуск для установки обновления...";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Не удалось запустить обновление: {ex.Message}";
            return false;
        }
    }

    private static bool TryParseNormalizedVersion(string? raw, out Version parsed)
    {
        parsed = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        string clean = raw.Trim().TrimStart('v', 'V');
        int dashIdx = clean.IndexOf('-');
        if (dashIdx >= 0)
            clean = clean[..dashIdx];
        int plusIdx = clean.IndexOf('+');
        if (plusIdx >= 0)
            clean = clean[..plusIdx];

        string[] parts = clean.Split('.');
        if (parts.Length == 2)
            clean += ".0";
        else if (parts.Length == 1)
            clean += ".0.0";

        if (!Version.TryParse(clean, out var v) || v is null)
            return false;

        parsed = new Version(
            Math.Max(0, v.Major),
            Math.Max(0, v.Minor),
            Math.Max(0, v.Build));
        return true;
    }
}
