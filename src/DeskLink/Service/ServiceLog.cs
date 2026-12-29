namespace DeskLink.Service;

internal static class ServiceLog
{
    private const long MaxBytes = 512 * 1024;
    private static readonly object Sync = new();

    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "DeskLink",
        "service.log");

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERR ", ex is null ? message : $"{message}: {ex.GetType().Name} {ex.Message}");

    private static void Write(string level, string message)
    {
        try
        {
            string line = $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}{Environment.NewLine}";
            lock (Sync)
            {
                string path = LogPath;
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                {
                    string prev = path + ".prev";
                    File.Move(path, prev, overwrite: true);
                }

                File.AppendAllText(path, line);
            }
        }
        catch
        {
            // Logging must never crash service operations.
        }
    }
}
