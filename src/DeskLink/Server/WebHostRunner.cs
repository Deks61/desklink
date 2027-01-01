using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using DeskLink.Core;
using DeskLink.Native;
using DeskLink.Network;
using DeskLink.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DeskLink.Server;

public sealed class WebHostRunner : IAsyncDisposable
{
    private const long MaxUploadSizeBytes = 2L * 1024 * 1024 * 1024;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ConfigStore _configStore;
    private readonly AuthService _authService;
    private readonly FileShareService _fileShareService;
    private readonly IDesktopBridge _desktop;

    private WebApplication? _app;
    private UdpDiscoveryResponder? _discovery;

    public int Port { get; private set; }
    public bool IsRunning => _app is not null;

    public WebHostRunner(
        ConfigStore configStore,
        AuthService authService,
        FileShareService fileShareService,
        IDesktopBridge desktop)
    {
        _configStore = configStore;
        _authService = authService;
        _fileShareService = fileShareService;
        _desktop = desktop;
    }

    public WebHostRunner(
        ConfigStore configStore,
        AuthService authService,
        FileShareService fileShareService,
        InputService inputService,
        AudioService audioService,
        ScreenCaptureService screenCapture,
        ClipboardService clipboardService,
        PowerService powerService)
        : this(
            configStore,
            authService,
            fileShareService,
            new LocalDesktopBridge(inputService, screenCapture, audioService, clipboardService, powerService))
    {
    }

    public async Task StartAsync(int port, CancellationToken ct = default, bool enableDiscovery = true)
    {
        if (_app is not null)
            return;

        Port = port;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenAnyIP(port);
            options.Limits.MaxRequestBodySize = MaxUploadSizeBytes;
        });

        var app = builder.Build();
        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(20)
        });

        app.Use((ctx, next) => AuthMiddleware.InvokeAsync(ctx, next, _authService));

        app.Use(async (ctx, next) =>
        {
            await next(ctx);
            if (ctx.Response.StatusCode == StatusCodes.Status404NotFound
                && !ctx.Response.HasStarted
                && (HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method)))
            {
                string path = ctx.Request.Path.Value ?? "/";
                if (!path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
                    && !path.StartsWith("/ws/", StringComparison.OrdinalIgnoreCase)
                    && EmbeddedWebAssets.TryRead(path, out byte[] content, out string contentType))
                {
                    ctx.Response.StatusCode = StatusCodes.Status200OK;
                    ctx.Response.ContentType = contentType;
                    ctx.Response.Headers.CacheControl = "no-cache";
                    if (HttpMethods.IsGet(ctx.Request.Method))
                        await ctx.Response.Body.WriteAsync(content, ctx.RequestAborted);
                }
            }
        });

        MapRoutes(app);

        await app.StartAsync(ct);
        _app = app;

        if (enableDiscovery)
            _discovery = new UdpDiscoveryResponder(port);
    }

    public async Task StopAsync()
    {
        _discovery?.Dispose();
        _discovery = null;

        var app = _app;
        _app = null;
        if (app is null)
            return;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await app.StopAsync(cts.Token);
        }
        finally
        {
            await app.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private void MapRoutes(WebApplication app)
    {
        app.MapGet("/api/health", () => Results.Ok(new
        {
            ok = true,
            app = "DeskLink",
            version = AppVersion.Current
        }));

        app.MapGet("/pair", (HttpContext ctx) =>
        {
            string? token = ctx.Request.Query["token"].FirstOrDefault();
            string ip = AuthMiddleware.GetClientIp(ctx);
            string ua = ctx.Request.Headers.UserAgent.ToString();
            var result = _authService.TryConsumePairingToken(token, ip, ua);
            if (!result.Succeeded || result.SessionToken is null)
                return Results.Redirect("/?pair=expired");

            AuthMiddleware.SetSessionCookie(ctx, result.SessionToken);
            return Results.Redirect("/");
        });

        app.MapGet("/api/auth/status", (HttpContext ctx) =>
        {
            var cfg = _configStore.GetSnapshot();
            var session = _authService.ValidateSession(AuthMiddleware.GetSessionCookie(ctx));
            return Results.Ok(new
            {
                authenticated = session is not null && !_authService.IsPaused,
                paused = _authService.IsPaused,
                machineName = Environment.MachineName,
                machineId = cfg.MachineId,
                serviceMode = _desktop.IsServiceMode,
                sessionId = session?.Id,
                deviceName = session?.DeviceName
            });
        });

        app.MapPost("/api/auth/roaming-token", (HttpContext ctx) =>
        {
            string? currentToken = ctx.Items["dl_session_token"] as string ?? AuthMiddleware.GetSessionCookie(ctx);
            string? newToken = _authService.IssueRoamingToken(currentToken);
            if (string.IsNullOrWhiteSpace(newToken))
                return Results.Json(new { error = "unauthorized" }, statusCode: StatusCodes.Status401Unauthorized);

            AuthMiddleware.SetSessionCookie(ctx, newToken);
            return Results.Ok(new
            {
                ok = true,
                token = newToken,
                machineId = _configStore.GetSnapshot().MachineId
            });
        });

        app.MapPost("/api/auth/resume", async (HttpContext ctx) =>
        {
            string? header = ctx.Request.Headers[AuthMiddleware.ClientHeaderName].FirstOrDefault();
            if (!string.Equals(header, "1", StringComparison.Ordinal))
            {
                return Results.Json(new
                {
                    error = "missing_client_header",
                    message = "Требуется заголовок X-DeskLink-Client: 1"
                }, statusCode: StatusCodes.Status403Forbidden);
            }

            ResumeRequest? req;
            try
            {
                req = await ctx.Request.ReadFromJsonAsync<ResumeRequest>(JsonOpts, ctx.RequestAborted);
            }
            catch
            {
                return Results.BadRequest(new { error = "invalid_json" });
            }

            string ip = AuthMiddleware.GetClientIp(ctx);
            string ua = ctx.Request.Headers.UserAgent.ToString();
            var result = _authService.TryResumeWithToken(req?.Token, ip, ua);
            if (!result.Succeeded || result.Session is null || string.IsNullOrWhiteSpace(req?.Token))
            {
                if (result.Error == "paused")
                    return Results.Json(new { error = "paused" }, statusCode: StatusCodes.Status503ServiceUnavailable);
                if (result.Error == "locked")
                    return Results.Json(new { error = "locked", retryAfterSeconds = result.RetryAfterSeconds }, statusCode: StatusCodes.Status429TooManyRequests);
                return Results.Json(new { error = result.Error ?? "invalid_token" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            AuthMiddleware.SetSessionCookie(ctx, req.Token.Trim());
            return Results.Ok(new
            {
                ok = true,
                sessionId = result.Session.Id,
                deviceName = result.Session.DeviceName,
                machineName = Environment.MachineName,
                machineId = _configStore.GetSnapshot().MachineId
            });
        });

        app.MapPost("/api/auth/login", async (HttpContext ctx) =>
        {
            PinLoginRequest? req;
            try
            {
                req = await ctx.Request.ReadFromJsonAsync<PinLoginRequest>(JsonOpts, ctx.RequestAborted);
            }
            catch
            {
                return Results.BadRequest(new { error = "invalid_json" });
            }

            string ip = AuthMiddleware.GetClientIp(ctx);
            string ua = ctx.Request.Headers.UserAgent.ToString();
            var result = _authService.TryLoginWithPin(req?.Pin, ip, ua);

            if (!result.Succeeded || result.Session is null || result.SessionToken is null)
            {
                if (result.Error == "locked")
                {
                    return Results.Json(new
                    {
                        error = "locked",
                        retryAfterSeconds = result.RetryAfterSeconds
                    }, statusCode: StatusCodes.Status429TooManyRequests);
                }

                return Results.Json(new { error = "invalid_pin" }, statusCode: StatusCodes.Status401Unauthorized);
            }

            AuthMiddleware.SetSessionCookie(ctx, result.SessionToken);
            return Results.Ok(new
            {
                ok = true,
                sessionId = result.Session.Id,
                deviceName = result.Session.DeviceName,
                machineName = Environment.MachineName
            });
        });

        app.MapPost("/api/auth/logout", (HttpContext ctx) =>
        {
            string? token = AuthMiddleware.GetSessionCookie(ctx);
            if (!string.IsNullOrWhiteSpace(token))
                _authService.RevokeSessionByToken(token);
            AuthMiddleware.ClearSessionCookie(ctx);
            return Results.Ok(new { ok = true });
        });

        app.MapGet("/api/system/info", () =>
        {
            var cfg = _configStore.GetSnapshot();
            return Results.Ok(new
            {
                machineName = Environment.MachineName,
                machineId = cfg.MachineId,
                desktopState = _desktop.GetDesktopState(),
                serviceMode = _desktop.IsServiceMode,
                monitors = _desktop.GetMonitors(),
                audio = _desktop.GetAudioState(),
                powerTimer = _desktop.GetTimerState(),
                sharedDirectory = cfg.SharedDirectory,
                defaultScreen = new
                {
                    fps = cfg.DefaultScreenFps,
                    quality = cfg.DefaultScreenQuality,
                    scale = cfg.DefaultScreenScale
                }
            });
        });

        app.MapPost("/api/system/unlock", async (HttpContext ctx) =>
        {
            UnlockRequest? req;
            try
            {
                req = await ctx.Request.ReadFromJsonAsync<UnlockRequest>(JsonOpts, ctx.RequestAborted);
            }
            catch
            {
                return Results.BadRequest(new { error = "invalid_json" });
            }

            var result = await _desktop.UnlockAsync(
                req?.Password,
                req?.PressEnter ?? true,
                req?.UseSas ?? false,
                ctx.RequestAborted);

            return Results.Ok(new
            {
                ok = result.Ok,
                state = result.State,
                message = result.Message
            });
        });

        app.MapPost("/api/system/sas", () =>
        {
            bool ok = _desktop.SendSas();
            return Results.Ok(new { ok });
        });

        app.MapGet("/api/audio", () => Results.Ok(_desktop.GetAudioState()));

        app.MapPost("/api/audio/volume", async (HttpContext ctx) =>
        {
            var req = await ctx.Request.ReadFromJsonAsync<VolumeRequest>(JsonOpts, ctx.RequestAborted);
            if (req is null)
                return Results.BadRequest(new { error = "invalid_body" });
            return Results.Ok(_desktop.SetVolume(req.Volume));
        });

        app.MapPost("/api/audio/mute", async (HttpContext ctx) =>
        {
            MuteRequest? req = null;
            if (ctx.Request.ContentLength is > 0)
            {
                try
                {
                    req = await ctx.Request.ReadFromJsonAsync<MuteRequest>(JsonOpts, ctx.RequestAborted);
                }
                catch
                {
                    req = null;
                }
            }

            var state = req?.Muted is bool explicitMute
                ? _desktop.SetMute(explicitMute)
                : _desktop.ToggleMute();
            return Results.Ok(state);
        });

        app.MapPost("/api/media", async (HttpContext ctx) =>
        {
            var req = await ctx.Request.ReadFromJsonAsync<MediaRequest>(JsonOpts, ctx.RequestAborted);
            string action = (req?.Action ?? string.Empty).Trim().ToLowerInvariant();
            string? key = action switch
            {
                "play_pause" => "media_play_pause",
                "next" => "media_next",
                "prev" => "media_prev",
                "stop" => "media_stop",
                _ => null
            };
            if (key is null)
                return Results.BadRequest(new { error = "unknown_action" });

            _desktop.SendKeyCombo([key]);
            return Results.Ok(new { ok = true, action });
        });

        app.MapPost("/api/power", async (HttpContext ctx) =>
        {
            var req = await ctx.Request.ReadFromJsonAsync<PowerRequest>(JsonOpts, ctx.RequestAborted);
            string action = (req?.Action ?? string.Empty).Trim().ToLowerInvariant();
            int delaySeconds = Math.Max(0, (req?.DelayMinutes ?? 0) * 60);

            switch (action)
            {
                case "lock":
                    _desktop.Lock();
                    break;
                case "sleep":
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(300);
                        _desktop.Sleep();
                    });
                    break;
                case "shutdown":
                    _desktop.Shutdown(delaySeconds);
                    break;
                case "restart":
                    _desktop.Restart(delaySeconds);
                    break;
                case "cancel":
                    _desktop.CancelScheduled();
                    break;
                default:
                    return Results.BadRequest(new { error = "unknown_action" });
            }

            return Results.Ok(new { ok = true, action, powerTimer = _desktop.GetTimerState() });
        });

        app.MapGet("/api/clipboard", () =>
        {
            try
            {
                return Results.Ok(new { text = _desktop.GetClipboardText() });
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = "clipboard_error", message = ex.Message }, statusCode: 500);
            }
        });

        app.MapPost("/api/clipboard", async (HttpContext ctx) =>
        {
            var req = await ctx.Request.ReadFromJsonAsync<ClipboardRequest>(JsonOpts, ctx.RequestAborted);
            if (req is null)
                return Results.BadRequest(new { error = "invalid_body" });
            try
            {
                _desktop.SetClipboardText(req.Text ?? string.Empty);
                return Results.Ok(new { ok = true });
            }
            catch (Exception ex)
            {
                return Results.Json(new { error = "clipboard_error", message = ex.Message }, statusCode: 500);
            }
        });

        app.MapGet("/api/files", () => Results.Ok(new { files = _fileShareService.ListFiles() }));

        app.MapPost("/api/files/upload", async (HttpContext ctx) =>
        {
            if (ctx.Request.HasFormContentType)
            {
                var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
                var uploaded = new List<SharedFileInfo>();
                foreach (var file in form.Files)
                {
                    await using var stream = file.OpenReadStream();
                    uploaded.Add(await _fileShareService.SaveFileAsync(file.FileName, stream, ctx.RequestAborted));
                }
                if (uploaded.Count == 0)
                    return Results.BadRequest(new { error = "no_files" });
                return Results.Ok(new { ok = true, files = uploaded });
            }

            string? rawHeader = ctx.Request.Headers["X-File-Name"].FirstOrDefault();
            string fileName = string.IsNullOrWhiteSpace(rawHeader)
                ? $"upload_{DateTime.UtcNow:yyyyMMdd_HHmmss}.bin"
                : Uri.UnescapeDataString(rawHeader);

            var saved = await _fileShareService.SaveFileAsync(fileName, ctx.Request.Body, ctx.RequestAborted);
            return Results.Ok(new { ok = true, file = saved });
        });

        app.MapGet("/api/files/download", (HttpContext ctx) =>
        {
            string? name = ctx.Request.Query["name"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(name))
                return Results.BadRequest(new { error = "missing_name" });

            try
            {
                var stream = _fileShareService.OpenRead(name);
                return Results.Stream(stream, "application/octet-stream", Path.GetFileName(name), enableRangeProcessing: true);
            }
            catch (FileNotFoundException)
            {
                return Results.NotFound(new { error = "not_found" });
            }
            catch (UnauthorizedAccessException)
            {
                return Results.BadRequest(new { error = "invalid_name" });
            }
        });

        app.MapDelete("/api/files", (HttpContext ctx) =>
        {
            string? name = ctx.Request.Query["name"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(name))
                return Results.BadRequest(new { error = "missing_name" });

            try
            {
                bool deleted = _fileShareService.DeleteFile(name);
                return deleted ? Results.Ok(new { ok = true }) : Results.NotFound(new { error = "not_found" });
            }
            catch (UnauthorizedAccessException)
            {
                return Results.BadRequest(new { error = "invalid_name" });
            }
        });

        app.Map("/ws/control", HandleControlWebSocketAsync);
        app.Map("/ws/screen", HandleScreenWebSocketAsync);
    }

    private async Task HandleControlWebSocketAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        string sessionToken = ctx.Items["dl_session_token"] as string ?? string.Empty;
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        using var sendLock = new SemaphoreSlim(1, 1);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);

        async Task SendJsonAsync(object payload)
        {
            if (ws.State != WebSocketState.Open)
                return;

            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOpts);
            await sendLock.WaitAsync(cts.Token);
            try
            {
                if (ws.State == WebSocketState.Open)
                    await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cts.Token);
            }
            finally
            {
                sendLock.Release();
            }
        }

        // Send initial audio and desktop lock state.
        var initialAudio = _desktop.GetAudioState();
        await SendJsonAsync(new { t = "audio", volume = initialAudio.Volume, muted = initialAudio.Muted });
        string lastDesktopState = _desktop.GetDesktopState();
        await SendJsonAsync(new { t = "desktop", state = lastDesktopState });

        var desktopPollTask = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested && ws.State == WebSocketState.Open)
                {
                    await Task.Delay(1500, cts.Token);
                    string cur = _desktop.GetDesktopState();
                    if (!string.Equals(cur, lastDesktopState, StringComparison.Ordinal))
                    {
                        lastDesktopState = cur;
                        await SendJsonAsync(new { t = "desktop", state = cur });
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (WebSocketException) { }
        }, cts.Token);

        var heldKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var heldButtons = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void ReleaseAllHeld()
        {
            foreach (string k in heldKeys)
            {
                try { _desktop.KeyAction(k, false); } catch { }
            }
            heldKeys.Clear();

            foreach (string b in heldButtons)
            {
                try { _desktop.MouseAction(b, "up"); } catch { }
            }
            heldButtons.Clear();
        }

        var buffer = new byte[16 * 1024];
        try
        {
            while (ws.State == WebSocketState.Open && !cts.IsCancellationRequested)
            {
                if (_authService.IsPaused || _authService.ValidateSession(sessionToken) is null)
                {
                    await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Session revoked or paused", CancellationToken.None);
                    break;
                }

                string? message = await ReceiveTextMessageAsync(ws, buffer, cts.Token);
                if (message is null)
                    break;

                using var doc = JsonDocument.Parse(message);
                var root = doc.RootElement;
                if (!root.TryGetProperty("t", out var typeProp))
                    continue;

                string msgType = typeProp.GetString() ?? string.Empty;
                switch (msgType)
                {
                    case "move":
                        int dx = root.TryGetProperty("dx", out var dxP) ? dxP.GetInt32() : 0;
                        int dy = root.TryGetProperty("dy", out var dyP) ? dyP.GetInt32() : 0;
                        _desktop.MoveRelative(dx, dy);
                        break;

                    case "click":
                    case "dblclick":
                    case "down":
                    case "up":
                        string btn = root.TryGetProperty("b", out var bP) ? (bP.GetString() ?? "left") : "left";
                        if (msgType == "down")
                            heldButtons.Add(btn);
                        else if (msgType == "up")
                            heldButtons.Remove(btn);
                        _desktop.MouseAction(btn, msgType);
                        break;

                    case "keydown":
                    {
                        string keyName = root.TryGetProperty("k", out var kdP) ? (kdP.GetString() ?? string.Empty) : string.Empty;
                        if (InputService.IsKnownKey(keyName))
                        {
                            _desktop.KeyAction(keyName, true);
                            heldKeys.Add(keyName);
                        }
                        break;
                    }

                    case "keyup":
                    {
                        string keyName = root.TryGetProperty("k", out var kuP) ? (kuP.GetString() ?? string.Empty) : string.Empty;
                        if (InputService.IsKnownKey(keyName))
                        {
                            _desktop.KeyAction(keyName, false);
                            heldKeys.Remove(keyName);
                        }
                        break;
                    }

                    case "release_all":
                        ReleaseAllHeld();
                        break;

                    case "scroll":
                        int sdx = root.TryGetProperty("dx", out var sdxP) ? sdxP.GetInt32() : 0;
                        int sdy = root.TryGetProperty("dy", out var sdyP) ? sdyP.GetInt32() : 0;
                        _desktop.Scroll(sdx, sdy);
                        break;

                    case "text":
                        string text = root.TryGetProperty("s", out var sP) ? (sP.GetString() ?? string.Empty) : string.Empty;
                        _desktop.TypeText(text);
                        break;

                    case "key":
                        if (root.TryGetProperty("k", out var kP) && kP.ValueKind == JsonValueKind.Array)
                        {
                            var keys = new List<string>();
                            foreach (var el in kP.EnumerateArray())
                            {
                                string? kv = el.GetString();
                                if (!string.IsNullOrEmpty(kv))
                                    keys.Add(kv);
                            }
                            _desktop.SendKeyCombo(keys);
                        }
                        break;

                    case "vol":
                        int vol = root.TryGetProperty("v", out var vP) ? vP.GetInt32() : 0;
                        var updated = _desktop.SetVolume(vol);
                        await SendJsonAsync(new { t = "audio", volume = updated.Volume, muted = updated.Muted });
                        break;

                    case "ping":
                        await SendJsonAsync(new { t = "pong" });
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        catch (JsonException) { }
        finally
        {
            ReleaseAllHeld();
            cts.Cancel();
            try { await desktopPollTask; } catch { }
        }
    }

    private async Task HandleScreenWebSocketAsync(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        string sessionToken = ctx.Items["dl_session_token"] as string ?? string.Empty;
        var cfg = _configStore.GetSnapshot();
        var state = new ScreenStreamState
        {
            Monitor = 0,
            Fps = cfg.DefaultScreenFps,
            Quality = cfg.DefaultScreenQuality,
            Scale = cfg.DefaultScreenScale,
            Paused = false
        };
        object stateSync = new();

        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        using var sendLock = new SemaphoreSlim(1, 1);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);

        async Task SendJsonAsync(object payload)
        {
            if (ws.State != WebSocketState.Open)
                return;

            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOpts);
            await sendLock.WaitAsync(cts.Token);
            try
            {
                if (ws.State == WebSocketState.Open)
                    await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cts.Token);
            }
            finally
            {
                sendLock.Release();
            }
        }

        async Task SendMetaAsync(int monitorIdx)
        {
            var monitors = _desktop.GetMonitors();
            int safeIdx = monitors.Count > 0 ? Math.Clamp(monitorIdx, 0, monitors.Count - 1) : 0;
            int w = monitors.Count > 0 ? monitors[safeIdx].Width : 0;
            int h = monitors.Count > 0 ? monitors[safeIdx].Height : 0;
            await SendJsonAsync(new { t = "meta", monitor = safeIdx, width = w, height = h, monitors });
        }

        await SendMetaAsync(0);

        var captureTask = Task.Run(async () =>
        {
            int lastMonitor = 0;
            bool lastUnavailable = false;
            var sw = new System.Diagnostics.Stopwatch();

            while (!cts.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                if (_authService.IsPaused || _authService.ValidateSession(sessionToken) is null)
                {
                    await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Session revoked or paused", CancellationToken.None);
                    break;
                }

                int monitor, fps, quality;
                double scale;
                bool paused;
                lock (stateSync)
                {
                    monitor = state.Monitor;
                    fps = Math.Clamp(state.Fps, 1, 45);
                    quality = Math.Clamp(state.Quality, 20, 95);
                    scale = Math.Clamp(state.Scale, 0.25, 1.0);
                    paused = state.Paused;
                }

                if (paused)
                {
                    await Task.Delay(120, cts.Token);
                    continue;
                }

                if (monitor != lastMonitor)
                {
                    lastMonitor = monitor;
                    await SendMetaAsync(monitor);
                }

                sw.Restart();
                byte[]? jpeg = _desktop.CaptureJpeg(monitor, scale, quality);
                if (jpeg is null)
                {
                    if (!lastUnavailable)
                    {
                        lastUnavailable = true;
                        await SendJsonAsync(new
                        {
                            t = "status",
                            message = "Экран недоступен (блокировка/UAC)"
                        });
                    }
                    await Task.Delay(500, cts.Token);
                    continue;
                }

                lastUnavailable = false;
                await sendLock.WaitAsync(cts.Token);
                try
                {
                    if (ws.State == WebSocketState.Open)
                        await ws.SendAsync(jpeg, WebSocketMessageType.Binary, endOfMessage: true, cts.Token);
                }
                finally
                {
                    sendLock.Release();
                }

                int targetMs = Math.Max(16, (int)Math.Round(1000.0 / fps));
                int remaining = targetMs - (int)sw.ElapsedMilliseconds;
                if (remaining > 0)
                    await Task.Delay(remaining, cts.Token);
            }
        }, cts.Token);

        var buffer = new byte[16 * 1024];
        try
        {
            while (ws.State == WebSocketState.Open && !cts.IsCancellationRequested)
            {
                string? message = await ReceiveTextMessageAsync(ws, buffer, cts.Token);
                if (message is null)
                    break;

                using var doc = JsonDocument.Parse(message);
                var root = doc.RootElement;
                if (!root.TryGetProperty("t", out var typeProp))
                    continue;

                string msgType = typeProp.GetString() ?? string.Empty;
                switch (msgType)
                {
                    case "cfg":
                        lock (stateSync)
                        {
                            if (root.TryGetProperty("monitor", out var mP))
                                state.Monitor = Math.Max(0, mP.GetInt32());
                            if (root.TryGetProperty("fps", out var fP))
                                state.Fps = Math.Clamp(fP.GetInt32(), 1, 45);
                            if (root.TryGetProperty("quality", out var qP))
                                state.Quality = Math.Clamp(qP.GetInt32(), 20, 95);
                            if (root.TryGetProperty("scale", out var scP))
                                state.Scale = Math.Clamp(scP.GetDouble(), 0.25, 1.0);
                            if (root.TryGetProperty("paused", out var pP))
                                state.Paused = pP.GetBoolean();
                        }
                        break;

                    case "tap":
                        double x = root.TryGetProperty("x", out var xP) ? xP.GetDouble() : 0.5;
                        double y = root.TryGetProperty("y", out var yP) ? yP.GetDouble() : 0.5;
                        string action = root.TryGetProperty("action", out var aP) ? (aP.GetString() ?? "click") : "click";
                        int mon;
                        lock (stateSync) mon = state.Monitor;

                        _desktop.MoveAbsolute(x, y, mon);
                        switch (action)
                        {
                            case "move":
                                break;
                            case "rclick":
                                _desktop.MouseAction("right", "click");
                                break;
                            case "dblclick":
                                _desktop.MouseAction("left", "dblclick");
                                break;
                            case "down":
                                _desktop.MouseAction("left", "down");
                                break;
                            case "up":
                                _desktop.MouseAction("left", "up");
                                break;
                            default:
                                _desktop.MouseAction("left", "click");
                                break;
                        }
                        break;

                    case "scroll":
                        double sx = root.TryGetProperty("x", out var sxP) ? sxP.GetDouble() : 0.5;
                        double sy = root.TryGetProperty("y", out var syP) ? syP.GetDouble() : 0.5;
                        int sdy = root.TryGetProperty("dy", out var sdyP) ? sdyP.GetInt32() : 0;
                        int sMon;
                        lock (stateSync) sMon = state.Monitor;
                        _desktop.MoveAbsolute(sx, sy, sMon);
                        _desktop.Scroll(0, sdy);
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        catch (JsonException) { }
        finally
        {
            cts.Cancel();
            try { await captureTask; } catch { }
        }
    }

    private static async Task<string?> ReceiveTextMessageAsync(WebSocket ws, byte[] buffer, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;

            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
                break;

            if (ms.Length > 256 * 1024)
                return null;
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private sealed class ScreenStreamState
    {
        public int Monitor { get; set; }
        public int Fps { get; set; }
        public int Quality { get; set; }
        public double Scale { get; set; }
        public bool Paused { get; set; }
    }

    private sealed record PinLoginRequest(string? Pin);
    private sealed record ResumeRequest(string? Token);
    private sealed record UnlockRequest(string? Password, bool? PressEnter, bool? UseSas);
    private sealed record VolumeRequest(int Volume);
    private sealed record MuteRequest(bool? Muted);
    private sealed record MediaRequest(string? Action);
    private sealed record PowerRequest(string? Action, int? DelayMinutes);
    private sealed record ClipboardRequest(string? Text);
}
