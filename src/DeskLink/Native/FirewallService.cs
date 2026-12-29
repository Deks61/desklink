using System.Diagnostics;
using DeskLink.Network;

namespace DeskLink.Native;

public static class FirewallService
{
    public static bool RequestOpenPort(int port, out string message)
    {
        int safePort = Math.Clamp(port, 1024, 65535);
        int discPort = UdpDiscoveryResponder.DefaultDiscoveryPort;
        string cmdArgs =
            $"/c netsh advfirewall firewall add rule name=\"DeskLink TCP {safePort}\" dir=in action=allow protocol=TCP localport={safePort}" +
            $" & netsh advfirewall firewall add rule name=\"DeskLink Discovery UDP {discPort}\" dir=in action=allow protocol=UDP localport={discPort}";

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = cmdArgs,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(15000);
            if (proc is null || proc.ExitCode != 0)
            {
                message = "Правила Firewall не добавлены (возможно, запрос прав отменён).";
                return false;
            }

            message = $"Порты TCP {safePort} и UDP {discPort} открыты в Firewall.";
            return true;
        }
        catch (Exception ex)
        {
            message = $"Не удалось открыть порты: {ex.Message}";
            return false;
        }
    }
}
