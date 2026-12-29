using System.Diagnostics;
using DeskLink.Core;
using DeskLink.Native;
using DeskLink.Network;
using DeskLink.Security;
using DeskLink.Server;

namespace DeskLink.UI;

public sealed class TrayApplicationContext : ApplicationContext
{
    private readonly ConfigStore _configStore;
    private readonly AuthService _authService;
    private readonly TunnelManager _tunnelManager;
    private readonly WebHostRunner _webHost;
    private readonly Icon _appIcon;
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly ToolStripMenuItem _autoStartItem;
    private readonly MainForm _mainForm;
    private bool _exiting;

    public TrayApplicationContext(
        ConfigStore configStore,
        AuthService authService,
        TunnelManager tunnelManager,
        WebHostRunner webHost,
        int port)
    {
        _configStore = configStore;
        _authService = authService;
        _tunnelManager = tunnelManager;
        _webHost = webHost;
        _appIcon = AppIconFactory.CreateIcon(64);

        var menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("Открыть DeskLink");
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => ShowMainWindow();

        _pauseItem = new ToolStripMenuItem("Пауза доступа") { Checked = _authService.IsPaused };
        _pauseItem.Click += (_, _) => _authService.SetPaused(!_authService.IsPaused);

        var folderItem = new ToolStripMenuItem("Открыть папку обмена");
        folderItem.Click += (_, _) =>
        {
            string dir = _configStore.GetSnapshot().SharedDirectory;
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
        };

        _autoStartItem = new ToolStripMenuItem("Автозапуск с Windows") { Checked = AutoStartService.IsEnabled() };
        _autoStartItem.Click += (_, _) =>
        {
            bool next = !AutoStartService.IsEnabled();
            AutoStartService.SetEnabled(next);
            _autoStartItem.Checked = next;
            _mainForm?.SyncExternalState();
        };

        var exitItem = new ToolStripMenuItem("Выход");
        exitItem.Click += (_, _) => ExitApp();

        menu.Items.Add(openItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_pauseItem);
        menu.Items.Add(folderItem);
        menu.Items.Add(_autoStartItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _appIcon,
            Text = $"DeskLink (порт {port})",
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => ShowMainWindow();

        _mainForm = new MainForm(configStore, authService, tunnelManager, port, _appIcon);
        _authService.StateChanged += OnAuthStateChanged;

        ShowMainWindow();

        if (_configStore.GetSnapshot().AutoStartTunnel)
        {
            _ = _tunnelManager.StartAsync(_configStore.GetSnapshot().TunnelProvider, port);
        }
    }

    private void OnAuthStateChanged()
    {
        if (_mainForm.IsDisposed)
            return;
        _mainForm.BeginInvoke(() =>
        {
            _pauseItem.Checked = _authService.IsPaused;
            _notifyIcon.Text = _authService.IsPaused
                ? "DeskLink (пауза)"
                : $"DeskLink (порт {_webHost.Port})";
        });
    }

    private void ShowMainWindow()
    {
        _mainForm.SyncExternalState();
        if (!_mainForm.Visible)
            _mainForm.Show();
        if (_mainForm.WindowState == FormWindowState.Minimized)
            _mainForm.WindowState = FormWindowState.Normal;
        _mainForm.Activate();
    }

    private void ExitApp()
    {
        if (_exiting)
            return;
        _exiting = true;

        _authService.StateChanged -= OnAuthStateChanged;
        _notifyIcon.Visible = false;
        _mainForm.AllowClose();
        _mainForm.Close();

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
        ExitThread();
    }
}
