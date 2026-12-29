using System.Diagnostics;
using System.Drawing;
using DeskLink.Native;
using WinForms = System.Windows.Forms;
using WpfApp = System.Windows.Application;

namespace DeskLink.UI;

public sealed class TrayController : IDisposable
{
    private readonly WpfApp _wpfApp;
    private readonly Icon _appIcon;
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ToolStripMenuItem _pauseItem;
    private readonly WinForms.ToolStripMenuItem _autoStartItem;
    private readonly MainWindow _mainWindow;
    private IDeskLinkController _controller;
    private bool _disposed;

    public TrayController(IDeskLinkController controller, WpfApp wpfApp)
    {
        _controller = controller;
        _wpfApp = wpfApp;
        _appIcon = AppIconFactory.CreateIcon(64);

        var menu = new WinForms.ContextMenuStrip();
        var openItem = new WinForms.ToolStripMenuItem("Открыть DeskLink");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => _wpfApp.Dispatcher.BeginInvoke(ShowMainWindow);

        _pauseItem = new WinForms.ToolStripMenuItem("Пауза доступа") { Checked = _controller.IsPaused };
        _pauseItem.Click += (_, _) => _controller.SetPaused(!_controller.IsPaused);

        var folderItem = new WinForms.ToolStripMenuItem("Открыть папку обмена");
        folderItem.Click += (_, _) =>
        {
            string dir = _controller.GetConfigSnapshot().SharedDirectory;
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
            Text = FormatTrayText(),
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => _wpfApp.Dispatcher.BeginInvoke(ShowMainWindow);

        _mainWindow = new MainWindow(_controller, SwitchController);
        _controller.StateChanged += OnStateChanged;

        ShowMainWindow();

        if (!_controller.IsServiceMode && _controller.GetConfigSnapshot().AutoStartTunnel)
        {
            _ = _controller.StartTunnelAsync(_controller.GetConfigSnapshot().TunnelProvider);
        }
    }

    private void SwitchController(IDeskLinkController nextController)
    {
        if (_disposed)
            return;

        _controller.StateChanged -= OnStateChanged;
        _controller.Dispose();
        _controller = nextController;
        _controller.StateChanged += OnStateChanged;
        OnStateChanged();
    }

    private void OnStateChanged()
    {
        _wpfApp.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
                return;
            _pauseItem.Checked = _controller.IsPaused;
            _notifyIcon.Text = FormatTrayText();
        });
    }

    private string FormatTrayText()
    {
        if (_controller.IsPaused)
            return "DeskLink (пауза)";
        return _controller.IsServiceMode
            ? $"DeskLink · Служба (:{_controller.Port})"
            : $"DeskLink (порт {_controller.Port})";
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

        _controller.StateChanged -= OnStateChanged;
        _notifyIcon.Visible = false;
        _mainWindow.AllowClose();
        _mainWindow.Close();

        _controller.Dispose();
        _notifyIcon.Dispose();
        _appIcon.Dispose();
    }
}
