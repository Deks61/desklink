using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using DeskLink.Core;

namespace DeskLink.Security;

public sealed record DeviceSession(
    string SessionId,
    string Ip,
    string UserAgent,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastSeenAt);

public sealed record AuthResult(
    bool Succeeded,
    DeviceSession? Session = null,
    string? Error = null,
    int RetryAfterSeconds = 0);

public sealed class AuthService
{
    private const int MaxFailedAttemptsBeforeLock = 5;
    private static readonly TimeSpan PairingTokenTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan BaseLockDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxLockDuration = TimeSpan.FromMinutes(15);

    private sealed class AttemptState
    {
        public int Failures { get; set; }
        public DateTimeOffset LockedUntil { get; set; }
    }

    private readonly ConfigStore _configStore;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _pairingTokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DeviceSession> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, AttemptState> _attemptsByIp = new(StringComparer.Ordinal);
    private readonly object _attemptLock = new();

    public event Action? StateChanged;

    public AuthService(ConfigStore configStore, Func<DateTimeOffset>? clock = null)
    {
        _configStore = configStore;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public bool IsPaused => _configStore.GetSnapshot().Paused;

    public string CurrentPin => _configStore.GetSnapshot().PinCode;

    public void SetPaused(bool paused)
    {
        _configStore.Update(c => c.Paused = paused);
        StateChanged?.Invoke();
    }

    public string RegeneratePin()
    {
        var updated = _configStore.Update(c => c.PinCode = AppConfig.GeneratePin());
        StateChanged?.Invoke();
        return updated.PinCode;
    }

    public string GeneratePairingToken()
    {
        var now = _clock();
        PruneExpiredTokens(now);
        string token = CreateUrlSafeToken(16);
        _pairingTokens[token] = now + PairingTokenTtl;
        return token;
    }

    public AuthResult TryConsumePairingToken(string? token, string ip, string userAgent)
    {
        if (string.IsNullOrWhiteSpace(token))
            return new AuthResult(false, Error: "invalid_token");

        var now = _clock();
        PruneExpiredTokens(now);

        if (!_pairingTokens.TryRemove(token.Trim(), out var expiresAt) || expiresAt < now)
            return new AuthResult(false, Error: "expired_token");

        if (IsPaused)
            return new AuthResult(false, Error: "paused");

        var session = CreateSession(ip, userAgent, now);
        StateChanged?.Invoke();
        return new AuthResult(true, Session: session);
    }

    public AuthResult TryLoginWithPin(string? pin, string ip, string userAgent)
    {
        var now = _clock();
        string normalizedIp = string.IsNullOrWhiteSpace(ip) ? "unknown" : ip.Trim();

        int retryAfter = GetRemainingLockSeconds(normalizedIp, now);
        if (retryAfter > 0)
            return new AuthResult(false, Error: "locked", RetryAfterSeconds: retryAfter);

        string expected = _configStore.GetSnapshot().PinCode;
        string candidate = (pin ?? string.Empty).Trim();

        byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);
        byte[] candidateBytes = Encoding.UTF8.GetBytes(candidate);
        bool matches = expectedBytes.Length == candidateBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, candidateBytes);

        if (!matches)
        {
            int lockSec = RecordFailure(normalizedIp, now);
            return lockSec > 0
                ? new AuthResult(false, Error: "locked", RetryAfterSeconds: lockSec)
                : new AuthResult(false, Error: "invalid_pin");
        }

        _attemptsByIp.TryRemove(normalizedIp, out _);
        var session = CreateSession(normalizedIp, userAgent, now);
        StateChanged?.Invoke();
        return new AuthResult(true, Session: session);
    }

    public DeviceSession? ValidateSession(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return null;

        if (!_sessions.TryGetValue(sessionId, out var existing))
            return null;

        var updated = existing with { LastSeenAt = _clock() };
        _sessions[sessionId] = updated;
        return updated;
    }

    public IReadOnlyList<DeviceSession> GetActiveSessions() =>
        _sessions.Values
            .OrderByDescending(s => s.LastSeenAt)
            .ToArray();

    public void RevokeSession(string sessionId)
    {
        if (_sessions.TryRemove(sessionId, out _))
            StateChanged?.Invoke();
    }

    public void RevokeAllSessions()
    {
        _sessions.Clear();
        _pairingTokens.Clear();
        StateChanged?.Invoke();
    }

    private DeviceSession CreateSession(string ip, string userAgent, DateTimeOffset now)
    {
        string id = CreateUrlSafeToken(32);
        string safeUa = string.IsNullOrWhiteSpace(userAgent)
            ? "Unknown device"
            : (userAgent.Length > 120 ? userAgent[..120] : userAgent);

        var session = new DeviceSession(id, ip, safeUa, now, now);
        _sessions[id] = session;
        return session;
    }

    private void PruneExpiredTokens(DateTimeOffset now)
    {
        foreach (var pair in _pairingTokens)
        {
            if (pair.Value < now)
                _pairingTokens.TryRemove(pair.Key, out _);
        }
    }

    private int GetRemainingLockSeconds(string ip, DateTimeOffset now)
    {
        lock (_attemptLock)
        {
            if (!_attemptsByIp.TryGetValue(ip, out var state))
                return 0;

            if (state.LockedUntil <= now)
                return 0;

            return Math.Max(1, (int)Math.Ceiling((state.LockedUntil - now).TotalSeconds));
        }
    }

    private int RecordFailure(string ip, DateTimeOffset now)
    {
        lock (_attemptLock)
        {
            var state = _attemptsByIp.GetOrAdd(ip, _ => new AttemptState());
            state.Failures++;

            if (state.Failures < MaxFailedAttemptsBeforeLock)
                return 0;

            int exponent = Math.Min(state.Failures - MaxFailedAttemptsBeforeLock, 6);
            double seconds = Math.Min(BaseLockDuration.TotalSeconds * Math.Pow(2, exponent), MaxLockDuration.TotalSeconds);
            var duration = TimeSpan.FromSeconds(seconds);
            state.LockedUntil = now + duration;
            return (int)Math.Ceiling(duration.TotalSeconds);
        }
    }

    private static string CreateUrlSafeToken(int byteCount)
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(byteCount);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }
}
