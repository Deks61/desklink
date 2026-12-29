using System.Diagnostics;

namespace DeskLink.Native;

public static class FirewallService
{
    public static bool RequestOpenPort(int port, out string message)
    {
        int safePort = Math.Clamp(port, 1024, 65535);
        string ruleName = $"DeskLink TCP {safePort}";
        string args = $"advfirewall firewall add rule name=\"{ruleName}\" dir=in action=allow protocol=TCP localport={safePort}";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "netsh",
                Arguments = args,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(15000);
            if (proc is null || proc.ExitCode != 0)
            {
                message = "Правило Firewall не добавлено (возможно, запрос прав отменён).";
                return false;
            }

            message = $"Порт TCP {safePort} открыт в Windows Firewall.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Не удалось открыть порт: {ex.Message}";
            return false;
        }
    }
}
