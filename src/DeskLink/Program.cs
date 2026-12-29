using DeskLink.Core;
using DeskLink.Native;
using DeskLink.Network;
using DeskLink.Security;
using DeskLink.Server;
using DeskLink.UI;
using WinForms = System.Windows.Forms;
using WpfApp = System.Windows.Application;

namespace DeskLink;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        WinForms.Application.SetHighDpiMode(WinForms.HighDpiMode.PerMonitorV2);

        bool headless = false;
        int? portOverride = null;
        string? configOverride = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--headless":
                    headless = true;
                    break;
                case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out int p):
                    portOverride = p;
                    i++;
                    break;
                case "--config" when i + 1 < args.Length:
                    configOverride = args[i + 1];
                    i++;
                    break;
            }
        }

        var configStore = new ConfigStore(configOverride);
        var cfg = configStore.GetSnapshot();
        int port = portOverride is >= 1024 and <= 65535 ? portOverride.Value : cfg.Port;

        var authService = new AuthService(configStore);
        var fileShareService = new FileShareService(() => configStore.GetSnapshot().SharedDirectory);
        var inputService = new InputService();
        var audioService = new AudioService();
        var screenCapture = new ScreenCaptureService();
        var clipboardService = new ClipboardService();
        var powerService = new PowerService();
        var tunnelManager = new TunnelManager();

        var webHost = new WebHostRunner(
            configStore,
            authService,
            fileShareService,
            inputService,
            audioService,
            screenCapture,
            clipboardService,
            powerService);

        if (headless)
        {
            return RunHeadless(webHost, tunnelManager, port, configStore.ConfigPath);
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

        var wpfApp = new WpfApp
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
        };
        using var tray = new TrayController(configStore, authService, tunnelManager, webHost, wpfApp, port);
        wpfApp.Run();
        return 0;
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
