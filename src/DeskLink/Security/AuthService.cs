using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using DeskLink.Core;

namespace DeskLink.Security;

public sealed record DeviceSession(
    string Id,
    string DeviceName,
    string Ip,
    string UserAgent,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastSeenAt,
    DateTimeOffset ExpiresAt);

public sealed record AuthResult(
    bool Succeeded,
    string? SessionToken = null,
    DeviceSession? Session = null,
    string? Error = null,
    int RetryAfterSeconds = 0);

public sealed record ResumeResult(
    bool Succeeded,
    DeviceSession? Session = null,
    string? Error = null,
    int RetryAfterSeconds = 0);

public sealed class AuthService
{
    private const int MaxFailedAttemptsBeforeLock = 5;
    private static readonly TimeSpan PairingTokenTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan TrustedSessionTtl = TimeSpan.FromDays(365);
    private static readonly TimeSpan BaseLockDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MaxLockDuration = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan PersistThrottle = TimeSpan.FromSeconds(60);

    private sealed class AttemptState
    {
        public int Failures { get; set; }
        public DateTimeOffset LockedUntil { get; set; }
    }

    private readonly ConfigStore _configStore;
    private readonly SessionStore _sessionStore;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _pairingTokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DeviceSession> _sessionsByHash = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, AttemptState> _attemptsByIp = new(StringComparer.Ordinal);
    private readonly object _attemptLock = new();
    private DateTimeOffset _lastPersistUtc = DateTimeOffset.MinValue;

    public event Action? StateChanged;

    public AuthService(ConfigStore configStore, Func<DateTimeOffset>? clock = null)
    {
        _configStore = configStore;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _sessionStore = new SessionStore(configStore.ConfigPath);

        LoadPersistedSessions();
    }

    public bool IsPaused => _configStore.GetSnapshot().Paused;

    public string CurrentPin => _configStore.GetSnapshot().PinCode;

    public string SessionStorePath => _sessionStore.StorePath;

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

    public string GeneratePairingToken(TimeSpan? customTtl = null)
    {
        var now = _clock();
        PruneExpiredTokens(now);
        string token = CreateUrlSafeToken(16);
        var ttl = customTtl is { TotalSeconds: > 0 } ? customTtl.Value : PairingTokenTtl;
        _pairingTokens[token] = now + ttl;
        return token;
    }

    public string? IssueRoamingToken(string? currentSessionToken)
    {
        if (string.IsNullOrWhiteSpace(currentSessionToken))
            return null;

        string oldHash = SessionStore.HashToken(currentSessionToken);
        if (!_sessionsByHash.TryGetValue(oldHash, out var existing))
            return null;

        var now = _clock();
        if (existing.ExpiresAt <= now)
        {
            _sessionsByHash.TryRemove(oldHash, out _);
            PersistSessions();
            StateChanged?.Invoke();
            return null;
        }

        string newToken = CreateUrlSafeToken(32);
        string newHash = SessionStore.HashToken(newToken);
        var updated = existing with { LastSeenAt = now, ExpiresAt = now + TrustedSessionTtl };
        _sessionsByHash[newHash] = updated;
        _sessionsByHash.TryRemove(oldHash, out _);
        PersistSessions();
        StateChanged?.Invoke();
        return newToken;
    }

    public ResumeResult TryResumeWithToken(string? token, string ip, string? userAgent)
    {
        var now = _clock();
        string normalizedIp = string.IsNullOrWhiteSpace(ip) ? "unknown" : ip.Trim();

        if (IsPaused)
            return new ResumeResult(false, Error: "paused");

        int retryAfter = GetRemainingLockSeconds(normalizedIp, now);
        if (retryAfter > 0)
            return new ResumeResult(false, Error: "locked", RetryAfterSeconds: retryAfter);

        if (string.IsNullOrWhiteSpace(token))
        {
            int lockSec = RecordFailure(normalizedIp, now);
            return lockSec > 0
                ? new ResumeResult(false, Error: "locked", RetryAfterSeconds: lockSec)
                : new ResumeResult(false, Error: "invalid_token");
        }

        string hash = SessionStore.HashToken(token.Trim());
        if (!_sessionsByHash.TryGetValue(hash, out var existing))
        {
            int lockSec = RecordFailure(normalizedIp, now);
            return lockSec > 0
                ? new ResumeResult(false, Error: "locked", RetryAfterSeconds: lockSec)
                : new ResumeResult(false, Error: "invalid_token");
        }

        if (existing.ExpiresAt <= now)
        {
            _sessionsByHash.TryRemove(hash, out _);
            PersistSessions();
            StateChanged?.Invoke();
            return new ResumeResult(false, Error: "expired_token");
        }

        _attemptsByIp.TryRemove(normalizedIp, out _);
        string deviceName = string.IsNullOrWhiteSpace(userAgent)
            ? existing.DeviceName
            : SessionStore.ParseDeviceName(userAgent);
        var updated = existing with
        {
            Ip = normalizedIp,
            DeviceName = deviceName,
            LastSeenAt = now
        };
        _sessionsByHash[hash] = updated;
        PersistSessions();
        StateChanged?.Invoke();
        return new ResumeResult(true, Session: updated);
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

        (string rawToken, DeviceSession session) = CreateTrustedSession(ip, userAgent, now);
        StateChanged?.Invoke();
        return new AuthResult(true, SessionToken: rawToken, Session: session);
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
        (string rawToken, DeviceSession session) = CreateTrustedSession(normalizedIp, userAgent, now);
        StateChanged?.Invoke();
        return new AuthResult(true, SessionToken: rawToken, Session: session);
    }

    public DeviceSession? ValidateSession(string? sessionToken)
    {
        if (string.IsNullOrWhiteSpace(sessionToken))
            return null;

        string hash = SessionStore.HashToken(sessionToken);
        if (!_sessionsByHash.TryGetValue(hash, out var existing))
            return null;

        var now = _clock();
        if (existing.ExpiresAt <= now)
        {
            _sessionsByHash.TryRemove(hash, out _);
            PersistSessions();
            StateChanged?.Invoke();
            return null;
        }

        var updated = existing with { LastSeenAt = now };
        _sessionsByHash[hash] = updated;

        if (now - _lastPersistUtc >= PersistThrottle)
            PersistSessions();

        return updated;
    }

    public IReadOnlyList<DeviceSession> GetActiveSessions()
    {
        var now = _clock();
        return _sessionsByHash.Values
            .Where(s => s.ExpiresAt > now)
            .OrderByDescending(s => s.LastSeenAt)
            .ToArray();
    }

    public bool RevokeSessionByToken(string? sessionToken)
    {
        if (string.IsNullOrWhiteSpace(sessionToken))
            return false;

        string hash = SessionStore.HashToken(sessionToken);
        if (_sessionsByHash.TryRemove(hash, out _))
        {
            PersistSessions();
            StateChanged?.Invoke();
            return true;
        }
        return false;
    }

    public bool RevokeSessionById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return false;

        foreach (var pair in _sessionsByHash)
        {
            if (string.Equals(pair.Value.Id, id, StringComparison.Ordinal))
            {
                if (_sessionsByHash.TryRemove(pair.Key, out _))
                {
                    PersistSessions();
                    StateChanged?.Invoke();
                    return true;
                }
            }
        }
        return false;
    }

    public void RevokeAllSessions()
    {
        _sessionsByHash.Clear();
        _pairingTokens.Clear();
        PersistSessions();
        StateChanged?.Invoke();
    }

    private void LoadPersistedSessions()
    {
        var now = _clock();
        var loaded = _sessionStore.Load(now);
        foreach (var item in loaded)
        {
            _sessionsByHash[item.TokenHash] = new DeviceSession(
                item.Id,
                item.DeviceName,
                item.Ip,
                item.DeviceName,
                item.CreatedAt,
                item.LastSeenAt,
                item.ExpiresAt);
        }
    }

    private void PersistSessions()
    {
        var now = _clock();
        var snapshot = _sessionsByHash
            .Where(p => p.Value.ExpiresAt > now)
            .Select(p => new PersistedSession(
                p.Value.Id,
                p.Key,
                p.Value.DeviceName,
                p.Value.Ip,
                p.Value.CreatedAt,
                p.Value.LastSeenAt,
                p.Value.ExpiresAt))
            .OrderByDescending(s => s.LastSeenAt)
            .ToArray();

        _lastPersistUtc = now;
        try
        {
            _sessionStore.Save(snapshot);
        }
        catch
        {
            // Keep in-memory session valid even if disk is temporarily locked.
        }
    }

    private (string RawToken, DeviceSession Session) CreateTrustedSession(string ip, string userAgent, DateTimeOffset now)
    {
        string rawToken = CreateUrlSafeToken(32);
        string hash = SessionStore.HashToken(rawToken);
        string id = Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        string safeUa = string.IsNullOrWhiteSpace(userAgent)
            ? "Unknown device"
            : (userAgent.Length > 120 ? userAgent[..120] : userAgent);
        string deviceName = SessionStore.ParseDeviceName(userAgent);

        var session = new DeviceSession(id, deviceName, ip, safeUa, now, now, now + TrustedSessionTtl);
        _sessionsByHash[hash] = session;
        PersistSessions();
        return (rawToken, session);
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
