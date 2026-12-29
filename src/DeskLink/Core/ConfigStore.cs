using System.Text.Json;

namespace DeskLink.Core;

public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _sync = new();
    private AppConfig _current;

    public string ConfigPath { get; }

    public ConfigStore(string? overridePath = null)
    {
        ConfigPath = ResolveConfigPath(overridePath);
        _current = LoadOrCreateInternal();
    }

    public AppConfig GetSnapshot()
    {
        lock (_sync)
            return _current.Clone();
    }

    public AppConfig Update(Action<AppConfig> mutator)
    {
        lock (_sync)
        {
            var next = _current.Clone();
            mutator(next);
            next.Normalize();
            SaveAtomicInternal(next);
            _current = next;
            return next.Clone();
        }
    }

    public static string ResolveConfigPath(string? overridePath = null)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
            return Path.GetFullPath(overridePath);

        string portable = Path.Combine(AppContext.BaseDirectory, "desklink.config.json");
        if (File.Exists(portable))
            return portable;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeskLink",
            "config.json");
    }

    private AppConfig LoadOrCreateInternal()
    {
        if (File.Exists(ConfigPath))
        {
            try
            {
                string json = File.ReadAllText(ConfigPath);
                var parsed = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions);
                if (parsed is not null)
                {
                    bool changed = parsed.Port is < 1024 or > 65535
                        || !AppConfig.IsValidPin(parsed.PinCode)
                        || string.IsNullOrWhiteSpace(parsed.SharedDirectory)
                        || string.IsNullOrWhiteSpace(parsed.MachineId)
                        || parsed.TunnelProvider is not ("localhost.run" or "cloudflared");

                    parsed.Normalize();
                    if (changed)
                        SaveAtomicInternal(parsed);
                    return parsed;
                }
            }
            catch
            {
                // Corrupt config falls back to fresh defaults.
            }
        }

        var fresh = new AppConfig();
        fresh.Normalize();
        SaveAtomicInternal(fresh);
        return fresh;
    }

    private void SaveAtomicInternal(AppConfig config)
    {
        string? dir = Path.GetDirectoryName(ConfigPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        string tmp = ConfigPath + ".tmp";
        string json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(tmp, json);
        File.Move(tmp, ConfigPath, overwrite: true);
    }
}
