using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DeskLink.Security;

public sealed record PersistedSession(
    string Id,
    string TokenHash,
    string DeviceName,
    string Ip,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastSeenAt,
    DateTimeOffset ExpiresAt);

public sealed class SessionStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _sync = new();
    public string StorePath { get; }

    public SessionStore(string configPath)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? AppContext.BaseDirectory;
        StorePath = Path.Combine(dir, "sessions.json");
    }

    public static string HashToken(string token)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(token);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    public static string ParseDeviceName(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
            return "Неизвестное устройство";

        string ua = userAgent;
        string os;
        if (ua.Contains("iPhone", StringComparison.OrdinalIgnoreCase))
            os = "iPhone";
        else if (ua.Contains("iPad", StringComparison.OrdinalIgnoreCase))
            os = "iPad";
        else if (ua.Contains("Android", StringComparison.OrdinalIgnoreCase))
            os = "Android";
        else if (ua.Contains("Windows", StringComparison.OrdinalIgnoreCase))
            os = "Windows";
        else if (ua.Contains("Macintosh", StringComparison.OrdinalIgnoreCase) || ua.Contains("Mac OS", StringComparison.OrdinalIgnoreCase))
            os = "macOS";
        else if (ua.Contains("Linux", StringComparison.OrdinalIgnoreCase))
            os = "Linux";
        else
            os = "Устройство";

        string browser;
        if (ua.Contains("DeskLinkApp", StringComparison.OrdinalIgnoreCase))
            browser = "DeskLink";
        else if (ua.Contains("EdgA/", StringComparison.OrdinalIgnoreCase) || ua.Contains("EdgiOS/", StringComparison.OrdinalIgnoreCase) || ua.Contains("Edg/", StringComparison.OrdinalIgnoreCase))
            browser = "Edge";
        else if (ua.Contains("OPR/", StringComparison.OrdinalIgnoreCase) || ua.Contains("Opera", StringComparison.OrdinalIgnoreCase))
            browser = "Opera";
        else if (ua.Contains("YaBrowser", StringComparison.OrdinalIgnoreCase))
            browser = "Яндекс";
        else if (ua.Contains("Firefox", StringComparison.OrdinalIgnoreCase) || ua.Contains("FxiOS", StringComparison.OrdinalIgnoreCase))
            browser = "Firefox";
        else if (ua.Contains("CriOS", StringComparison.OrdinalIgnoreCase) || ua.Contains("Chrome", StringComparison.OrdinalIgnoreCase))
            browser = "Chrome";
        else if (ua.Contains("Safari", StringComparison.OrdinalIgnoreCase))
            browser = "Safari";
        else
            browser = "Браузер";

        return os == "Устройство" && browser == "Браузер"
            ? (ua.Length > 36 ? ua[..36] : ua)
            : $"{os} · {browser}";
    }

    public IReadOnlyList<PersistedSession> Load(DateTimeOffset now)
    {
        lock (_sync)
        {
            if (!File.Exists(StorePath))
                return [];

            try
            {
                string json = File.ReadAllText(StorePath);
                var items = JsonSerializer.Deserialize<List<PersistedSession>>(json, JsonOptions);
                if (items is null)
                    return [];

                return items
                    .Where(s =>
                        !string.IsNullOrWhiteSpace(s.Id)
                        && !string.IsNullOrWhiteSpace(s.TokenHash)
                        && s.ExpiresAt > now)
                    .ToArray();
            }
            catch
            {
                return [];
            }
        }
    }

    public void Save(IEnumerable<PersistedSession> sessions)
    {
        lock (_sync)
        {
            string? dir = Path.GetDirectoryName(StorePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            string tmp = StorePath + ".tmp";
            string json = JsonSerializer.Serialize(sessions.ToArray(), JsonOptions);
            File.WriteAllText(tmp, json);
            File.Move(tmp, StorePath, overwrite: true);
        }
    }

    public static int MergeSessionFiles(string sourceConfigPath, string targetConfigPath, DateTimeOffset now)
    {
        var source = new SessionStore(sourceConfigPath);
        var target = new SessionStore(targetConfigPath);

        var merged = new Dictionary<string, PersistedSession>(StringComparer.Ordinal);
        foreach (var item in target.Load(now))
            merged[item.TokenHash] = item;

        foreach (var item in source.Load(now))
        {
            if (!merged.TryGetValue(item.TokenHash, out var existing) || item.LastSeenAt >= existing.LastSeenAt)
                merged[item.TokenHash] = item;
        }

        var ordered = merged.Values
            .Where(s => s.ExpiresAt > now)
            .OrderByDescending(s => s.LastSeenAt)
            .ToArray();

        target.Save(ordered);
        return ordered.Length;
    }
}
