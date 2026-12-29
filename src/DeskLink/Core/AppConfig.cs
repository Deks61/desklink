using System.Security.Cryptography;

namespace DeskLink.Core;

public sealed class AppConfig
{
    public int Port { get; set; } = 8765;
    public string PinCode { get; set; } = GeneratePin();
    public string SharedDirectory { get; set; } = GetDefaultSharedDirectory();
    public string TunnelProvider { get; set; } = "localhost.run";
    public string CustomExternalUrl { get; set; } = string.Empty;
    public bool AutoStartTunnel { get; set; }
    public int DefaultScreenFps { get; set; } = 10;
    public int DefaultScreenQuality { get; set; } = 65;
    public double DefaultScreenScale { get; set; } = 0.75;
    public bool Paused { get; set; }
    public string MachineId { get; set; } = string.Empty;
    public string TelegramBotToken { get; set; } = string.Empty;
    public string TelegramChatId { get; set; } = string.Empty;
    public bool TelegramNotifyOnStart { get; set; }
    public bool TelegramIncludeQuickLogin { get; set; }

    public static string GeneratePin() =>
        RandomNumberGenerator.GetInt32(100000, 1000000).ToString("D6");

    public static string GenerateMachineId() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    public static string GetProgramDataConfigPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "DeskLink",
            "config.json");

    public static string GetDefaultSharedDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "DeskLink");

    public AppConfig Clone() => new()
    {
        Port = Port,
        PinCode = PinCode,
        SharedDirectory = SharedDirectory,
        TunnelProvider = TunnelProvider,
        CustomExternalUrl = CustomExternalUrl,
        AutoStartTunnel = AutoStartTunnel,
        DefaultScreenFps = DefaultScreenFps,
        DefaultScreenQuality = DefaultScreenQuality,
        DefaultScreenScale = DefaultScreenScale,
        Paused = Paused,
        MachineId = MachineId,
        TelegramBotToken = TelegramBotToken,
        TelegramChatId = TelegramChatId,
        TelegramNotifyOnStart = TelegramNotifyOnStart,
        TelegramIncludeQuickLogin = TelegramIncludeQuickLogin
    };

    public void Normalize()
    {
        if (Port is < 1024 or > 65535)
            Port = 8765;

        if (!IsValidPin(PinCode))
            PinCode = GeneratePin();

        if (string.IsNullOrWhiteSpace(SharedDirectory))
            SharedDirectory = GetDefaultSharedDirectory();

        if (TunnelProvider is not ("localhost.run" or "cloudflared"))
            TunnelProvider = "localhost.run";

        CustomExternalUrl = (CustomExternalUrl ?? string.Empty).Trim();
        DefaultScreenFps = Math.Clamp(DefaultScreenFps, 1, 30);
        DefaultScreenQuality = Math.Clamp(DefaultScreenQuality, 20, 95);
        DefaultScreenScale = Math.Clamp(DefaultScreenScale, 0.25, 1.0);
        MachineId = (MachineId ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(MachineId))
            MachineId = GenerateMachineId();
        TelegramBotToken = (TelegramBotToken ?? string.Empty).Trim();
        TelegramChatId = (TelegramChatId ?? string.Empty).Trim();
    }

    public static bool IsValidPin(string? pin)
    {
        if (string.IsNullOrEmpty(pin) || pin.Length != 6)
            return false;
        foreach (char c in pin)
        {
            if (c is < '0' or > '9')
                return false;
        }
        return true;
    }
}
