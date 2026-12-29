using System.Diagnostics;
using System.Text.RegularExpressions;

namespace DeskLink.Network;

public enum TunnelStatus
{
    Stopped,
    Starting,
    Running,
    Error
}

public sealed partial class TunnelManager : IDisposable
{
    private const int MaxLogLines = 30;
    private const string CloudflaredDownloadUrl =
        "https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe";

    private readonly object _sync = new();
    private readonly Queue<string> _logs = new();
    private Process? _process;
    private CancellationTokenSource? _runCts;
    private bool _disposed;

    public TunnelStatus Status { get; private set; } = TunnelStatus.Stopped;
    public string Provider { get; private set; } = "localhost.run";
    public string? PublicUrl { get; private set; }
    public string? LastError { get; private set; }

    public event Action? StateChanged;

    [GeneratedRegex(@"https://[a-zA-Z0-9-]+\.(?:lhr\.life|localhost\.run)", RegexOptions.IgnoreCase)]
    private static partial Regex LocalhostRunUrlRegex();

    [GeneratedRegex(@"https://[a-zA-Z0-9-]+\.trycloudflare\.com", RegexOptions.IgnoreCase)]
    private static partial Regex CloudflareUrlRegex();

    public IReadOnlyList<string> GetRecentLogs()
    {
        lock (_sync)
            return _logs.ToArray();
    }

    public static string GetProgramDataCloudflaredPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "DeskLink",
            "bin",
            "cloudflared.exe");

    public static string GetManagedCloudflaredPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeskLink",
            "bin",
            "cloudflared.exe");

    public static string? FindCloudflaredExecutable()
    {
        string programData = GetProgramDataCloudflaredPath();
        if (File.Exists(programData))
            return programData;

        string managed = GetManagedCloudflaredPath();
        if (File.Exists(managed))
            return managed;

        return FindInPath("cloudflared.exe");
    }

    public static string? FindSshExecutable()
    {
        string systemSsh = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.System),
            "OpenSSH",
            "ssh.exe");
        if (File.Exists(systemSsh))
            return systemSsh;

        return FindInPath("ssh.exe");
    }

    public async Task DownloadCloudflaredAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        string targetPath = GetManagedCloudflaredPath();
        string dir = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(dir);
        string tmpPath = targetPath + ".tmp";

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        using var response = await http.GetAsync(CloudflaredDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        long? totalBytes = response.Content.Headers.ContentLength;
        await using (var src = await response.Content.ReadAsStreamAsync(ct))
        await using (var dst = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            byte[] buffer = new byte[81920];
            long copied = 0;
            int read;
            while ((read = await src.ReadAsync(buffer, ct)) > 0)
            {
                await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                copied += read;
                if (totalBytes is > 0)
                    progress?.Report(Math.Clamp((double)copied / totalBytes.Value, 0, 1));
            }
        }

        File.Move(tmpPath, targetPath, overwrite: true);
        progress?.Report(1.0);
        AppendLog("cloudflared.exe успешно скачан.");
    }

    public Task StartAsync(string provider, int localPort, CancellationToken ct = default)
    {
        Stop();

        string normalizedProvider = provider == "cloudflared" ? "cloudflared" : "localhost.run";
        string? exe;
        string args;
        Regex urlRegex;

        if (normalizedProvider == "cloudflared")
        {
            exe = FindCloudflaredExecutable();
            if (exe is null)
            {
                SetState(TunnelStatus.Error, normalizedProvider, null,
                    "cloudflared.exe не найден. Нажмите «Скачать cloudflared» или выберите localhost.run.");
                return Task.CompletedTask;
            }
            args = $"tunnel --url http://127.0.0.1:{localPort} --no-autoupdate";
            urlRegex = CloudflareUrlRegex();
        }
        else
        {
            exe = FindSshExecutable();
            if (exe is null)
            {
                SetState(TunnelStatus.Error, normalizedProvider, null,
                    "Не найден OpenSSH (ssh.exe) в системе.");
                return Task.CompletedTask;
            }
            args = $"-T -o BatchMode=yes -o ConnectTimeout=15 -o StrictHostKeyChecking=no -o UserKnownHostsFile=NUL -o ServerAliveInterval=30 -o ExitOnForwardFailure=yes -R 80:127.0.0.1:{localPort} nokey@localhost.run";
            urlRegex = LocalhostRunUrlRegex();
        }

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true
        };

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        lock (_sync)
        {
            _logs.Clear();
            _process = process;
            _runCts = cts;
        }

        SetState(TunnelStatus.Starting, normalizedProvider, null, null);
        AppendLog($"Запуск туннеля ({normalizedProvider}) -> 127.0.0.1:{localPort}");

        try
        {
            if (!process.Start())
            {
                SetState(TunnelStatus.Error, normalizedProvider, null, "Не удалось запустить процесс туннеля.");
                return Task.CompletedTask;
            }
        }
        catch (Exception ex)
        {
            SetState(TunnelStatus.Error, normalizedProvider, null, $"Ошибка запуска: {ex.Message}");
            return Task.CompletedTask;
        }

        _ = Task.Run(() => PumpStreamAsync(process.StandardOutput, urlRegex, normalizedProvider, process, cts.Token), cts.Token);
        _ = Task.Run(() => PumpStreamAsync(process.StandardError, urlRegex, normalizedProvider, process, cts.Token), cts.Token);
        _ = Task.Run(async () =>
        {
            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            lock (_sync)
            {
                if (!ReferenceEquals(_process, process))
                    return;
            }

            if (!cts.IsCancellationRequested && Status != TunnelStatus.Stopped)
            {
                SetState(TunnelStatus.Error, normalizedProvider, null,
                    $"Процесс туннеля завершился (код {process.ExitCode}).");
            }
        }, cts.Token);

        return Task.CompletedTask;
    }

    public void Stop()
    {
        Process? proc;
        CancellationTokenSource? cts;

        lock (_sync)
        {
            proc = _process;
            cts = _runCts;
            _process = null;
            _runCts = null;
        }

        if (cts is not null)
        {
            try { cts.Cancel(); } catch { }
            cts.Dispose();
        }

        if (proc is not null)
        {
            try
            {
                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best effort kill.
            }
            finally
            {
                proc.Dispose();
            }
        }

        if (Status != TunnelStatus.Stopped || PublicUrl is not null)
            SetState(TunnelStatus.Stopped, Provider, null, null);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
    }

    private async Task PumpStreamAsync(
        StreamReader reader,
        Regex urlRegex,
        string provider,
        Process owner,
        CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct);
                if (line is null)
                    break;

                if (line.Length > 0)
                    AppendLog(line);

                var match = urlRegex.Match(line);
                if (match.Success)
                {
                    lock (_sync)
                    {
                        if (!ReferenceEquals(_process, owner))
                            return;
                    }

                    string url = match.Value.TrimEnd('/');
                    if (!string.Equals(PublicUrl, url, StringComparison.OrdinalIgnoreCase))
                        SetState(TunnelStatus.Running, provider, url, null);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on stop.
        }
        catch (Exception ex)
        {
            AppendLog($"Ошибка чтения потока: {ex.Message}");
        }
    }

    private void SetState(TunnelStatus status, string provider, string? publicUrl, string? error)
    {
        lock (_sync)
        {
            Status = status;
            Provider = provider;
            PublicUrl = publicUrl;
            LastError = error;
        }
        StateChanged?.Invoke();
    }

    private void AppendLog(string line)
    {
        lock (_sync)
        {
            _logs.Enqueue(line.Length > 240 ? line[..240] : line);
            while (_logs.Count > MaxLogLines)
                _logs.Dequeue();
        }
    }

    private static string? FindInPath(string exeName)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv))
            return null;

        foreach (string entry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(entry.Trim(), exeName);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch
            {
                // Ignore invalid PATH segments.
            }
        }

        return null;
    }
}
