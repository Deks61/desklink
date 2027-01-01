using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using DeskLink.Native;

namespace DeskLink.Service;

internal static class DesktopAgentServer
{
    private sealed class WorkItem<T>
    {
        public required Func<T> Action { get; init; }
        public TaskCompletionSource<T> Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ScreenRequest
    {
        public int MonitorIndex { get; init; }
        public double Scale { get; init; }
        public int Quality { get; init; }
        public TaskCompletionSource<byte[]?> Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static int Run(string pipeBaseName, int parentPid)
    {
        if (string.IsNullOrWhiteSpace(pipeBaseName))
            return 2;

        using var cts = new CancellationTokenSource();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => cts.Cancel();

        if (parentPid > 0)
            StartParentWatcher(parentPid, cts);

        ServiceLog.Info($"DesktopAgent started (PID={Environment.ProcessId}, parent={parentPid}, pipe={pipeBaseName})");

        var inputService = new InputService();
        var audioService = new AudioService();
        var clipboardService = new ClipboardService();
        var powerService = new PowerService();

        // Dedicated non-UI background worker thread for input / unlock / SAS / desktop state.
        // The ensureDesktop delegate updates THIS thread's desktop handle without prematurely closing it.
        var inputQueue = new BlockingCollection<Action<Action>>(boundedCapacity: 256);
        var inputThread = new Thread(() =>
        {
            IntPtr hDesk = IntPtr.Zero;
            string deskName = string.Empty;
            Action ensureDesktop = () => Win32Desktop.EnsureCurrentThreadOnInputDesktop(ref hDesk, ref deskName);
            try
            {
                foreach (var job in inputQueue.GetConsumingEnumerable(cts.Token))
                {
                    ensureDesktop();
                    try { job(ensureDesktop); } catch { }
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                Win32Desktop.ReleaseDesktopHandle(ref hDesk, ref deskName);
            }
        })
        {
            IsBackground = true,
            Name = "DeskLinkAgentInput"
        };
        inputThread.Start();

        // Dedicated non-UI background worker thread for Win32 GDI screen capture.
        var screenQueue = new BlockingCollection<ScreenRequest>(boundedCapacity: 8);
        var screenThread = new Thread(() =>
        {
            IntPtr hDesk = IntPtr.Zero;
            string deskName = string.Empty;
            try
            {
                foreach (var req in screenQueue.GetConsumingEnumerable(cts.Token))
                {
                    Win32Desktop.EnsureCurrentThreadOnInputDesktop(ref hDesk, ref deskName);
                    try
                    {
                        byte[]? jpeg = Win32Desktop.CaptureMonitorJpeg(req.MonitorIndex, req.Scale, req.Quality);
                        req.Tcs.TrySetResult(jpeg);
                    }
                    catch
                    {
                        req.Tcs.TrySetResult(null);
                    }
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                Win32Desktop.ReleaseDesktopHandle(ref hDesk, ref deskName);
            }
        })
        {
            IsBackground = true,
            Name = "DeskLinkAgentScreen"
        };
        screenThread.Start();

        var ctrlTask = Task.Run(() => RunCtrlPipeLoopAsync(
            pipeBaseName + "_ctrl",
            inputQueue,
            inputService,
            audioService,
            clipboardService,
            powerService,
            cts.Token));

        var screenTask = Task.Run(() => RunScreenPipeLoopAsync(
            pipeBaseName + "_screen",
            screenQueue,
            cts.Token));

        try
        {
            Task.WaitAll([ctrlTask, screenTask], cts.Token);
        }
        catch (OperationCanceledException) { }

        inputQueue.CompleteAdding();
        screenQueue.CompleteAdding();
        return 0;
    }

    private static void StartParentWatcher(int parentPid, CancellationTokenSource cts)
    {
        var t = new Thread(() =>
        {
            try
            {
                using var parent = Process.GetProcessById(parentPid);
                parent.WaitForExit();
            }
            catch
            {
                // Parent already exited.
            }
            finally
            {
                cts.Cancel();
                Environment.Exit(0);
            }
        })
        {
            IsBackground = true,
            Name = "DeskLinkParentWatch"
        };
        t.Start();
    }

    private static PipeSecurity BuildAdminOnlyPipeSecurity()
    {
        var ps = new PipeSecurity();
        ps.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        ps.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        return ps;
    }

    private static async Task RunCtrlPipeLoopAsync(
        string pipeName,
        BlockingCollection<Action<Action>> inputQueue,
        InputService inputService,
        AudioService audioService,
        ClipboardService clipboardService,
        PowerService powerService,
        CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = NamedPipeServerStreamAcl.Create(
                    pipeName,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 16 * 1024,
                    outBufferSize: 16 * 1024,
                    BuildAdminOnlyPipeSecurity());

                await pipe.WaitForConnectionAsync(ct);

                using var reader = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
                await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };

                while (pipe.IsConnected && !ct.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(ct);
                    if (line is null)
                        break;

                    string response = await HandleCtrlCommandAsync(
                        line, inputQueue, inputService, audioService, clipboardService, powerService);
                    await writer.WriteLineAsync(response);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(150, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<string> HandleCtrlCommandAsync(
        string jsonLine,
        BlockingCollection<Action<Action>> inputQueue,
        InputService inputService,
        AudioService audioService,
        ClipboardService clipboardService,
        PowerService powerService)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            string cmd = root.TryGetProperty("cmd", out var cmdEl) ? cmdEl.GetString() ?? "" : "";

            switch (cmd)
            {
                case "ping":
                    return JsonSerializer.Serialize(new { ok = true }, JsonOptions);

                case "desktop_state":
                {
                    string state = await RunOnInputAsync(inputQueue, Win32Desktop.GetNormalizedDesktopState);
                    return JsonSerializer.Serialize(new { ok = true, state }, JsonOptions);
                }

                case "move_rel":
                {
                    int dx = root.TryGetProperty("dx", out var d1) ? d1.GetInt32() : 0;
                    int dy = root.TryGetProperty("dy", out var d2) ? d2.GetInt32() : 0;
                    EnqueueInput(inputQueue, () => inputService.MoveRelative(dx, dy));
                    return "{\"ok\":true}";
                }

                case "move_abs":
                {
                    double x = root.TryGetProperty("x", out var x1) ? x1.GetDouble() : 0;
                    double y = root.TryGetProperty("y", out var y1) ? y1.GetDouble() : 0;
                    int m = root.TryGetProperty("monitor", out var m1) ? m1.GetInt32() : 0;
                    EnqueueInput(inputQueue, () => inputService.MoveAbsolute(x, y, m));
                    return "{\"ok\":true}";
                }

                case "mouse":
                {
                    string button = root.TryGetProperty("button", out var b1) ? b1.GetString() ?? "left" : "left";
                    string action = root.TryGetProperty("action", out var a1) ? a1.GetString() ?? "click" : "click";
                    EnqueueInput(inputQueue, () => inputService.MouseAction(button, action));
                    return "{\"ok\":true}";
                }

                case "scroll":
                {
                    int dx = root.TryGetProperty("dx", out var d1) ? d1.GetInt32() : 0;
                    int dy = root.TryGetProperty("dy", out var d2) ? d2.GetInt32() : 0;
                    EnqueueInput(inputQueue, () => inputService.Scroll(dx, dy));
                    return "{\"ok\":true}";
                }

                case "text":
                {
                    string text = root.TryGetProperty("text", out var t1) ? t1.GetString() ?? "" : "";
                    EnqueueInput(inputQueue, () => inputService.TypeText(text));
                    return "{\"ok\":true}";
                }

                case "key_state":
                {
                    string key = root.TryGetProperty("key", out var k1) ? k1.GetString() ?? "" : "";
                    bool down = root.TryGetProperty("down", out var d1) && d1.GetBoolean();
                    EnqueueInput(inputQueue, () => inputService.KeyAction(key, down));
                    return "{\"ok\":true}";
                }

                case "key":
                {
                    var keys = new List<string>();
                    if (root.TryGetProperty("keys", out var kEl) && kEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in kEl.EnumerateArray())
                        {
                            string? s = item.GetString();
                            if (!string.IsNullOrWhiteSpace(s))
                                keys.Add(s);
                        }
                    }
                    EnqueueInput(inputQueue, () => inputService.SendKeyCombo(keys));
                    return "{\"ok\":true}";
                }

                case "monitors":
                {
                    var mons = await RunOnInputAsync(inputQueue, () =>
                        Win32Desktop.EnumMonitors()
                            .Select(m => new MonitorInfo(m.Index, m.Name, m.Width, m.Height, m.IsPrimary))
                            .ToArray());
                    return JsonSerializer.Serialize(new { ok = true, monitors = mons }, JsonOptions);
                }

                case "audio_get":
                    return JsonSerializer.Serialize(new { ok = true, audio = audioService.GetState() }, JsonOptions);

                case "audio_set":
                {
                    int v = root.TryGetProperty("volume", out var v1) ? v1.GetInt32() : 50;
                    return JsonSerializer.Serialize(new { ok = true, audio = audioService.SetVolume(v) }, JsonOptions);
                }

                case "audio_set_mute":
                {
                    bool m = root.TryGetProperty("muted", out var m1) && m1.GetBoolean();
                    return JsonSerializer.Serialize(new { ok = true, audio = audioService.SetMute(m) }, JsonOptions);
                }

                case "audio_mute":
                    return JsonSerializer.Serialize(new { ok = true, audio = audioService.ToggleMute() }, JsonOptions);

                case "clip_get":
                    return JsonSerializer.Serialize(new { ok = true, text = clipboardService.GetText() }, JsonOptions);

                case "clip_set":
                {
                    string text = root.TryGetProperty("text", out var t1) ? t1.GetString() ?? "" : "";
                    clipboardService.SetText(text);
                    return "{\"ok\":true}";
                }

                case "lock":
                    EnqueueInput(inputQueue, powerService.Lock);
                    return "{\"ok\":true}";

                case "sas":
                {
                    bool sent = await RunOnInputAsync(inputQueue, Win32Desktop.TrySendSas);
                    return JsonSerializer.Serialize(new { ok = sent }, JsonOptions);
                }

                case "unlock":
                {
                    string? password = root.TryGetProperty("password", out var p1) ? p1.GetString() : null;
                    bool pressEnter = !root.TryGetProperty("pressEnter", out var e1) || e1.GetBoolean();
                    bool useSas = root.TryGetProperty("useSas", out var s1) && s1.GetBoolean();

                    var result = await RunOnInputAsync(inputQueue, ensureDesktop =>
                        inputService.ExecuteUnlockSequence(
                            password,
                            pressEnter,
                            useSas,
                            Win32Desktop.GetNormalizedDesktopState,
                            ensureDesktop,
                            log: ServiceLog.Info));
                    return JsonSerializer.Serialize(result, JsonOptions);
                }

                default:
                    return JsonSerializer.Serialize(new { ok = false, error = "unknown_cmd" }, JsonOptions);
            }
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { ok = false, error = ex.Message }, JsonOptions);
        }
    }

    private static void EnqueueInput(BlockingCollection<Action<Action>> queue, Action action)
    {
        if (!queue.TryAdd(_ => action()))
        {
            // Drop oldest motion spam if overloaded.
        }
    }

    private static Task<T> RunOnInputAsync<T>(BlockingCollection<Action<Action>> queue, Func<T> func) =>
        RunOnInputAsync(queue, _ => func());

    private static Task<T> RunOnInputAsync<T>(BlockingCollection<Action<Action>> queue, Func<Action, T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.TryAdd(ensureDesktop =>
        {
            try
            {
                tcs.TrySetResult(func(ensureDesktop));
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }))
        {
            tcs.TrySetException(new InvalidOperationException("Agent input queue is full."));
        }
        return tcs.Task;
    }

    private static async Task RunScreenPipeLoopAsync(
        string pipeName,
        BlockingCollection<ScreenRequest> screenQueue,
        CancellationToken ct)
    {
        byte[] reqBuf = new byte[16];
        byte[] lenBuf = new byte[4];

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = NamedPipeServerStreamAcl.Create(
                    pipeName,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous,
                    inBufferSize: 4096,
                    outBufferSize: 256 * 1024,
                    BuildAdminOnlyPipeSecurity());

                await pipe.WaitForConnectionAsync(ct);

                while (pipe.IsConnected && !ct.IsCancellationRequested)
                {
                    if (!await ReadExactAsync(pipe, reqBuf, ct))
                        break;

                    int monitorIndex = BitConverter.ToInt32(reqBuf, 0);
                    double scale = BitConverter.ToDouble(reqBuf, 4);
                    int quality = BitConverter.ToInt32(reqBuf, 12);

                    var req = new ScreenRequest
                    {
                        MonitorIndex = monitorIndex,
                        Scale = scale,
                        Quality = quality
                    };

                    byte[]? jpeg = null;
                    if (screenQueue.TryAdd(req))
                        jpeg = await req.Tcs.Task;

                    int len = jpeg?.Length ?? 0;
                    BitConverter.TryWriteBytes(lenBuf, len);
                    await pipe.WriteAsync(lenBuf, ct);
                    if (jpeg is { Length: > 0 })
                        await pipe.WriteAsync(jpeg, ct);
                    await pipe.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                await Task.Delay(150, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset), ct);
            if (read == 0)
                return false;
            offset += read;
        }
        return true;
    }
}
