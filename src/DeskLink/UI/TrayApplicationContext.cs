using System.Diagnostics;
using System.Drawing;
using DeskLink.Core;
using DeskLink.Native;
using DeskLink.Network;
using DeskLink.Security;
using DeskLink.Server;
using WinForms = System.Windows.Forms;
using WpfApp = System.Windows.Application;

namespace DeskLink.UI;

public sealed class TrayController : IDisposable
{
    private readonly ConfigStore _configStore;
    private readonly AuthService _authService;
    private readonly TunnelManager _tunnelManager;
    private readonly WebHostRunner _webHost;
    private readonly WpfApp _wpfApp;
    private readonly Icon _appIcon;
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ToolStripMenuItem _pauseItem;
    private readonly WinForms.ToolStripMenuItem _autoStartItem;
    private readonly MainWindow _mainWindow;
    private bool _disposed;

    public TrayController(
        ConfigStore configStore,
        AuthService authService,
        TunnelManager tunnelManager,
        WebHostRunner webHost,
        WpfApp wpfApp,
        int port)
    {
        _configStore = configStore;
        _authService = authService;
        _tunnelManager = tunnelManager;
        _webHost = webHost;
        _wpfApp = wpfApp;
        _appIcon = AppIconFactory.CreateIcon(64);

        var menu = new WinForms.ContextMenuStrip();
        var openItem = new WinForms.ToolStripMenuItem("Открыть DeskLink");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => _wpfApp.Dispatcher.BeginInvoke(ShowMainWindow);

        _pauseItem = new WinForms.ToolStripMenuItem("Пауза доступа") { Checked = _authService.IsPaused };
        _pauseItem.Click += (_, _) => _authService.SetPaused(!_authService.IsPaused);

        var folderItem = new WinForms.ToolStripMenuItem("Открыть папку обмена");
        folderItem.Click += (_, _) =>
        {
            string dir = _configStore.GetSnapshot().SharedDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        };

        _autoStartItem = new WinForms.ToolStripMenuItem("Автозапуск с Windows") { Checked = AutoStartService.IsEnabled() };
        _autoStartItem.Click += (_, _) =>
        {
            bool next = !AutoStartService.IsEnabled();
            AutoStartService.SetEnabled(next);
            _autoStartItem.Checked = next;
            _mainWindow?.SyncExternalState();
        };

        var exitItem = new WinForms.ToolStripMenuItem("Выход");
        exitItem.Click += (_, _) => _wpfApp.Dispatcher.BeginInvoke(Shutdown);

        menu.Items.Add(openItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_pauseItem);
        menu.Items.Add(folderItem);
        menu.Items.Add(_autoStartItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _appIcon,
            Text = $"DeskLink (порт {port})",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => _wpfApp.Dispatcher.BeginInvoke(ShowMainWindow);

        _mainWindow = new MainWindow(configStore, authService, tunnelManager, port);
        _authService.StateChanged += OnAuthStateChanged;

        ShowMainWindow();

        if (_configStore.GetSnapshot().AutoStartTunnel)
        {
            _ = _tunnelManager.StartAsync(_configStore.GetSnapshot().TunnelProvider, port);
        }
    }

    private void OnAuthStateChanged()
    {
        _wpfApp.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
                return;
            _pauseItem.Checked = _authService.IsPaused;
            _notifyIcon.Text = _authService.IsPaused
                ? "DeskLink (пауза)"
                : $"DeskLink (порт {_webHost.Port})";
        });
    }

    private void ShowMainWindow()
    {
        if (_disposed)
            return;
        _mainWindow.ShowAndAnimate();
    }

    public void Shutdown()
    {
        Dispose();
        _wpfApp.Shutdown();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _authService.StateChanged -= OnAuthStateChanged;
        _notifyIcon.Visible = false;
        _mainWindow.AllowClose();
        _mainWindow.Close();

        _tunnelManager.Dispose();
        try
        {
            _webHost.StopAsync().GetAwaiter().GetResult();
        }
        catch
        {
            // Ignore shutdown errors.
        }

        _notifyIcon.Dispose();
        _appIcon.Dispose();
    }
}
