using DeskLink.Core;
using DeskLink.Native;
using DeskLink.Network;
using DeskLink.Security;
using DeskLink.Server;
using DeskLink.Service;
using DeskLink.UI;
using WinForms = System.Windows.Forms;
using WpfApp = System.Windows.Application;

namespace DeskLink;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        bool headless = false;
        bool serviceMode = false;
        bool desktopAgent = false;
        bool installService = false;
        bool uninstallService = false;
        int? portOverride = null;
        string? configOverride = null;
        string? pipeName = null;
        int parentPid = 0;
        string? sourceConfig = null;
        string? targetConfig = null;
        string? userDownloads = null;
        string? resultFile = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--headless":
                    headless = true;
                    break;
                case "--service":
                    serviceMode = true;
                    break;
                case "--desktop-agent":
                    desktopAgent = true;
                    break;
                case "--install-service":
                    installService = true;
                    break;
                case "--uninstall-service":
                    uninstallService = true;
                    break;
                case "--pipe" when i + 1 < args.Length:
                    pipeName = args[++i];
                    break;
                case "--parent-pid" when i + 1 < args.Length && int.TryParse(args[i + 1], out int ppid):
                    parentPid = ppid;
                    i++;
                    break;
                case "--source-config" when i + 1 < args.Length:
                    sourceConfig = args[++i];
                    break;
                case "--target-config" when i + 1 < args.Length:
                    targetConfig = args[++i];
                    break;
                case "--user-downloads" when i + 1 < args.Length:
                    userDownloads = args[++i];
                    break;
                case "--result-file" when i + 1 < args.Length:
                    resultFile = args[++i];
                    break;
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out int p):
                    portOverride = p;
                    i++;
                    break;
                case "--config" when i + 1 < args.Length:
                    configOverride = args[++i];
                    break;
            }
        }

        // Pure non-UI modes MUST NOT initialize WinForms / HighDpi / WPF.
        if (serviceMode)
            return WindowsServiceHost.Run();

        if (desktopAgent)
            return DesktopAgentServer.Run(pipeName ?? string.Empty, parentPid);

        if (installService)
        {
            bool ok = ServiceInstaller.InstallAndStart(sourceConfig, userDownloads, out string msg);
            WriteResult(resultFile, msg);
            return ok ? 0 : 1;
        }

        if (uninstallService)
        {
            bool ok = ServiceInstaller.StopAndUninstall(targetConfig, out string msg);
            WriteResult(resultFile, msg);
            return ok ? 0 : 1;
        }

        WinForms.Application.SetHighDpiMode(WinForms.HighDpiMode.PerMonitorV2);

        if (headless)
        {
            var cfgStore = new ConfigStore(configOverride);
            var cfgSnap = cfgStore.GetSnapshot();
            int headlessPort = portOverride is >= 1024 and <= 65535 ? portOverride.Value : cfgSnap.Port;
            var auth = new AuthService(cfgStore);
            var files = new FileShareService(() => cfgStore.GetSnapshot().SharedDirectory);
            var bridge = new LocalDesktopBridge(
                new InputService(),
                new ScreenCaptureService(),
                new AudioService(),
                new ClipboardService(),
                new PowerService());
            var runner = new WebHostRunner(cfgStore, auth, files, bridge);
            var tunnel = new TunnelManager();
            return RunHeadless(runner, tunnel, headlessPort, cfgStore.ConfigPath);
        }

        using var singleInstance = new Mutex(true, "Local\\DeskLink_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            WinForms.MessageBox.Show(
                "DeskLink уже запущен. Проверьте иконку в системном трее.",
                "DeskLink",
                WinForms.MessageBoxButtons.OK,
                WinForms.MessageBoxIcon.Information);
            return 0;
        }

        WinForms.Application.EnableVisualStyles();
        WinForms.Application.SetCompatibleTextRenderingDefault(false);

        IDeskLinkController controller;
        if (ServiceInstaller.IsServiceRunning() && ServiceControlClient.IsPipeAvailable(800))
        {
            controller = new ServiceDeskLinkController();
        }
        else
        {
            var configStore = new ConfigStore(configOverride);
            var cfg = configStore.GetSnapshot();
            int port = portOverride is >= 1024 and <= 65535 ? portOverride.Value : cfg.Port;

            var authService = new AuthService(configStore);
            var fileShareService = new FileShareService(() => configStore.GetSnapshot().SharedDirectory);
            var desktop = new LocalDesktopBridge(
                new InputService(),
                new ScreenCaptureService(),
                new AudioService(),
                new ClipboardService(),
                new PowerService());
            var tunnelManager = new TunnelManager();
            var webHost = new WebHostRunner(configStore, authService, fileShareService, desktop);

            try
            {
                webHost.StartAsync(port).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                WinForms.MessageBox.Show(
                    $"Не удалось запустить сервер на порту {port}:\n{ex.Message}",
                    "DeskLink",
                    WinForms.MessageBoxButtons.OK,
                    WinForms.MessageBoxIcon.Error);
                return 1;
            }

            controller = new LocalDeskLinkController(configStore, authService, tunnelManager, webHost);
        }

        var wpfApp = new WpfApp
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
        };
        using var tray = new TrayController(controller, wpfApp);
        wpfApp.Run();
        return 0;
    }

    private static void WriteResult(string? resultFile, string message)
    {
        if (!string.IsNullOrWhiteSpace(resultFile))
        {
            try { File.WriteAllText(resultFile, message); } catch { }
        }
        try { Console.WriteLine(message); } catch { }
    }

    private static int RunHeadless(WebHostRunner webHost, TunnelManager tunnelManager, int port, string configPath)
    {
        using var exitEvent = new ManualResetEventSlim(false);
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            exitEvent.Set();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => exitEvent.Set();

        try
        {
            webHost.StartAsync(port).GetAwaiter().GetResult();
            Console.WriteLine($"DeskLink ready on http://127.0.0.1:{port} (config: {configPath})");
            exitEvent.Wait();
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"DeskLink failed: {ex.Message}");
            return 1;
        }
        finally
        {
            tunnelManager.Dispose();
            try
            {
                webHost.StopAsync().GetAwaiter().GetResult();
            }
            catch
            {
                // Ignore shutdown errors.
            }
        }
    }
}
