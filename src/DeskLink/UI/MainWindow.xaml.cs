using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeskLink.Core;
using DeskLink.Native;
using DeskLink.Network;
using DeskLink.Security;
using WinForms = System.Windows.Forms;
using MediaColor = System.Windows.Media.Color;

namespace DeskLink.UI;

public partial class MainWindow : Window
{
    private const string PhoneIconData = "M7,2 H17 A2,2 0 0,1 19,4 V20 A2,2 0 0,1 17,22 H7 A2,2 0 0,1 5,20 V4 A2,2 0 0,1 7,2 Z M11,18 H13";
    private const string DesktopIconData = "M3,4 H21 V16 H3 Z M8,20 H16 M12,16 V20";

    private readonly ConfigStore _configStore;
    private readonly AuthService _authService;
    private readonly TunnelManager _tunnelManager;
    private readonly int _port;
    private readonly DispatcherTimer _toastTimer;

    private string _currentToken = string.Empty;
    private bool _allowClose;
    private bool _updatingUi;
    private int _activeTab;

    public MainWindow(ConfigStore configStore, AuthService authService, TunnelManager tunnelManager, int port)
    {
        InitializeComponent();

        _configStore = configStore;
        _authService = authService;
        _tunnelManager = tunnelManager;
        _port = port;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.3) };
        _toastTimer.Tick += (_, _) => HideToast();

        SourceInitialized += (_, _) => WindowStyleHelper.ApplyWindows11Frame(this);
        Loaded += (_, _) => PlayFadeIn();

        _updatingUi = true;
        CmbTunnelProvider.SelectedIndex = _configStore.GetSnapshot().TunnelProvider == "cloudflared" ? 1 : 0;
        TxtSharedDir.Text = _configStore.GetSnapshot().SharedDirectory;
        TxtConfigPath.Text = $"Конфиг: {_configStore.ConfigPath}";
        ChkAutoStart.IsChecked = AutoStartService.IsEnabled();
        BtnFirewall.Content = $"Разрешить порт TCP {_port}";
        _updatingUi = false;

        _authService.StateChanged += OnAuthStateChanged;
        _tunnelManager.StateChanged += OnTunnelStateChanged;

        RefreshEndpoints();
        SyncAuthUi();
        UpdateTunnelControls();
    }

    public void AllowClose() => _allowClose = true;

    public void SyncExternalState()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(SyncExternalState);
            return;
        }

        _updatingUi = true;
        try
        {
            ChkAutoStart.IsChecked = AutoStartService.IsEnabled();
            SyncAuthUi();
            UpdateTunnelControls();
        }
        finally
        {
            _updatingUi = false;
        }
    }

    public void ShowAndAnimate()
    {
        SyncExternalState();
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
        PlayFadeIn();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _authService.StateChanged -= OnAuthStateChanged;
        _tunnelManager.StateChanged -= OnTunnelStateChanged;
        _toastTimer.Stop();
        base.OnClosing(e);
    }

    private void PlayFadeIn()
    {
        var anim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, anim);
    }

    private void SwitchTab(int index)
    {
        if (index == _activeTab)
            return;

        _activeTab = index;
        var slide = new DoubleAnimation(index * 116, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        TabIndicatorTransform.BeginAnimation(TranslateTransform.XProperty, slide);

        var activeBrush = (SolidColorBrush)FindResource("TextBrush");
        var mutedBrush = (SolidColorBrush)FindResource("MutedBrush");
        BtnTabConnect.Foreground = index == 0 ? activeBrush : mutedBrush;
        BtnTabDevices.Foreground = index == 1 ? activeBrush : mutedBrush;
        BtnTabSettings.Foreground = index == 2 ? activeBrush : mutedBrush;

        ShowPanel(PanelConnect, PanelConnectShift, index == 0);
        ShowPanel(PanelDevices, PanelDevicesShift, index == 1);
        ShowPanel(PanelSettings, PanelSettingsShift, index == 2);

        if (index == 1)
            RefreshDevicesList();
    }

    private static void ShowPanel(UIElement panel, TranslateTransform shift, bool visible)
    {
        if (!visible)
        {
            panel.Visibility = Visibility.Collapsed;
            return;
        }

        panel.Opacity = 0;
        shift.Y = 14;
        panel.Visibility = Visibility.Visible;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    private void ShowToast(string message)
    {
        TxtToast.Text = message;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ToastBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
        ToastShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        ToastBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)));
        ToastShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(20, TimeSpan.FromMilliseconds(220)));
    }

    private void OnAuthStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(SyncAuthUi);
            return;
        }
        SyncAuthUi();
    }

    private void OnTunnelStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(UpdateTunnelControls);
            return;
        }
        UpdateTunnelControls();
    }

    private void SyncAuthUi()
    {
        bool paused = _authService.IsPaused;
        var sessions = _authService.GetActiveSessions();

        TxtStatusBadge.Text = paused ? "Пауза" : $"Онлайн · :{_port}";
        if (paused)
        {
            StatusPill.Background = new SolidColorBrush(MediaColor.FromRgb(42, 31, 14));
            StatusPill.BorderBrush = new SolidColorBrush(MediaColor.FromRgb(102, 73, 24));
            StatusDot.Fill = (SolidColorBrush)FindResource("WarnBrush");
            TxtStatusBadge.Foreground = (SolidColorBrush)FindResource("WarnBrush");
        }
        else
        {
            StatusPill.Background = new SolidColorBrush(MediaColor.FromRgb(19, 41, 36));
            StatusPill.BorderBrush = new SolidColorBrush(MediaColor.FromRgb(31, 81, 67));
            StatusDot.Fill = (SolidColorBrush)FindResource("MintBrush");
            TxtStatusBadge.Foreground = (SolidColorBrush)FindResource("MintBrush");
        }

        string pin = _authService.CurrentPin;
        TxtPin.Text = pin.Length == 6 ? $"{pin[..3]} {pin[3..]}" : pin;

        _updatingUi = true;
        ChkPause.IsChecked = paused;
        _updatingUi = false;

        BtnTabDevices.Content = $"Устройства ({sessions.Count})";
        RefreshDevicesList(sessions);
    }

    private void RefreshDevicesList(IReadOnlyList<DeviceSession>? preloaded = null)
    {
        var sessions = preloaded ?? _authService.GetActiveSessions();
        var items = sessions.Select(s =>
        {
            bool isMobile = s.DeviceName.Contains("iPhone", StringComparison.OrdinalIgnoreCase)
                || s.DeviceName.Contains("iPad", StringComparison.OrdinalIgnoreCase)
                || s.DeviceName.Contains("Android", StringComparison.OrdinalIgnoreCase);

            string created = s.CreatedAt.ToLocalTime().ToString("dd.MM HH:mm");
            string lastSeen = s.LastSeenAt.ToLocalTime().ToString("dd.MM HH:mm");
            return new DeviceViewItem(
                s.Id,
                s.DeviceName,
                $"{s.Ip} · Добавлен: {created} · Активен: {lastSeen}",
                isMobile ? PhoneIconData : DesktopIconData);
        }).ToArray();

        DevicesList.ItemsSource = items;
        DevicesEmpty.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnRevokeAll.IsEnabled = items.Length > 0;
        TxtDevicesSummary.Text = items.Length == 0
            ? "Доверенные устройства запоминаются на 1 год и переживают перезагрузку ПК"
            : $"Активно доверенных устройств: {items.Length} · запоминаются на 1 год";
    }

    private void UpdateTunnelControls()
    {
        bool cloudflareSelected = CmbTunnelProvider.SelectedIndex == 1;
        bool hasCloudflared = TunnelManager.FindCloudflaredExecutable() is not null;

        switch (_tunnelManager.Status)
        {
            case TunnelStatus.Starting:
                BtnTunnelToggle.Content = "Остановить";
                BtnTunnelToggle.Style = (Style)FindResource("DangerButton");
                TunnelDot.Fill = (SolidColorBrush)FindResource("WarnBrush");
                TxtTunnelStatus.Text = $"Запуск {_tunnelManager.Provider}...";
                TxtTunnelStatus.Foreground = (SolidColorBrush)FindResource("WarnBrush");
                BtnDownloadCloudflared.Visibility = Visibility.Collapsed;
                break;

            case TunnelStatus.Running:
                BtnTunnelToggle.Content = "Остановить";
                BtnTunnelToggle.Style = (Style)FindResource("DangerButton");
                TunnelDot.Fill = (SolidColorBrush)FindResource("MintBrush");
                TxtTunnelStatus.Text = _tunnelManager.PublicUrl ?? "Туннель активен";
                TxtTunnelStatus.Foreground = (SolidColorBrush)FindResource("MintBrush");
                BtnDownloadCloudflared.Visibility = Visibility.Collapsed;
                RegenerateQr(newToken: false, animate: true);
                break;

            case TunnelStatus.Error:
                BtnTunnelToggle.Content = "Включить";
                BtnTunnelToggle.Style = (Style)FindResource("PrimaryButton");
                TunnelDot.Fill = (SolidColorBrush)FindResource("DangerBrush");
                TxtTunnelStatus.Text = _tunnelManager.LastError ?? "Ошибка туннеля";
                TxtTunnelStatus.Foreground = (SolidColorBrush)FindResource("DangerBrush");
                BtnDownloadCloudflared.Visibility = cloudflareSelected && !hasCloudflared ? Visibility.Visible : Visibility.Collapsed;
                break;

            default:
                BtnTunnelToggle.Content = "Включить";
                BtnTunnelToggle.Style = (Style)FindResource("PrimaryButton");
                TunnelDot.Fill = new SolidColorBrush(MediaColor.FromRgb(75, 88, 112));
                TxtTunnelStatus.Text = cloudflareSelected && !hasCloudflared
                    ? "cloudflared не установлен"
                    : "Туннель выключен";
                TxtTunnelStatus.Foreground = (SolidColorBrush)FindResource("MutedBrush");
                BtnDownloadCloudflared.Visibility = cloudflareSelected && !hasCloudflared ? Visibility.Visible : Visibility.Collapsed;
                RegenerateQr(newToken: false, animate: false);
                break;
        }
    }

    private void RefreshEndpoints()
    {
        _updatingUi = true;
        try
        {
            var cfg = _configStore.GetSnapshot();
            var endpoints = NetworkDiscovery.GetEndpoints(_port, cfg.CustomExternalUrl);
            CmbEndpoints.Items.Clear();
            foreach (var ep in endpoints)
                CmbEndpoints.Items.Add(new EndpointItem(ep));

            if (CmbEndpoints.Items.Count == 0)
            {
                var fallback = new NetworkEndpoint("lan", $"Локально (127.0.0.1:{_port})", "127.0.0.1", $"http://127.0.0.1:{_port}");
                CmbEndpoints.Items.Add(new EndpointItem(fallback));
            }
            CmbEndpoints.SelectedIndex = 0;
        }
        finally
        {
            _updatingUi = false;
        }
        RegenerateQr(newToken: string.IsNullOrEmpty(_currentToken), animate: false);
    }

    private void RegenerateQr(bool newToken, bool animate)
    {
        if (newToken || string.IsNullOrEmpty(_currentToken))
            _currentToken = _authService.GeneratePairingToken();

        string baseUrl = _tunnelManager.Status == TunnelStatus.Running && !string.IsNullOrEmpty(_tunnelManager.PublicUrl)
            ? _tunnelManager.PublicUrl!
            : (CmbEndpoints.SelectedItem as EndpointItem)?.Endpoint.Url ?? $"http://127.0.0.1:{_port}";

        string pairUrl = $"{baseUrl.TrimEnd('/')}/pair?token={_currentToken}";
        TxtPairUrl.Text = pairUrl;

        try
        {
            using var bmp = QrCodeGenerator.RenderBitmap(pairUrl, pixelsPerModule: 6, quietZone: 4);
            ImgQr.Source = ConvertToBitmapImage(bmp);

            if (animate)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                ImgQr.BeginAnimation(OpacityProperty, new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
                QrScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
                QrScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
            }
        }
        catch (Exception ex)
        {
            ShowToast($"Ошибка QR: {ex.Message}");
        }
    }

    private static BitmapImage ConvertToBitmapImage(Bitmap bitmap)
    {
        using var ms = new MemoryStream();
        bitmap.Save(ms, ImageFormat.Png);
        ms.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = ms;
        image.EndInit();
        image.Freeze();
        return image;
    }

    // Event handlers
    private void BtnTabConnect_Click(object sender, RoutedEventArgs e) => SwitchTab(0);
    private void BtnTabDevices_Click(object sender, RoutedEventArgs e) => SwitchTab(1);
    private void BtnTabSettings_Click(object sender, RoutedEventArgs e) => SwitchTab(2);
    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void BtnHideToTray_Click(object sender, RoutedEventArgs e) => Hide();

    private void CmbEndpoints_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingUi)
            RegenerateQr(newToken: false, animate: true);
    }

    private void BtnRefreshEndpoints_Click(object sender, RoutedEventArgs e)
    {
        RefreshEndpoints();
        ShowToast("Список сетей обновлён");
    }

    private void BtnCopyUrl_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(TxtPairUrl.Text))
        {
            Clipboard.SetText(TxtPairUrl.Text);
            ShowToast("Ссылка скопирована");
        }
    }

    private void BtnNewQr_Click(object sender, RoutedEventArgs e)
    {
        RegenerateQr(newToken: true, animate: true);
        ShowToast("Сгенерирован новый QR-токен");
    }

    private void CmbTunnelProvider_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingUi || CmbTunnelProvider.SelectedIndex < 0)
            return;

        string prov = CmbTunnelProvider.SelectedIndex == 1 ? "cloudflared" : "localhost.run";
        _configStore.Update(c => c.TunnelProvider = prov);
        UpdateTunnelControls();
    }

    private async void BtnTunnelToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_tunnelManager.Status is TunnelStatus.Running or TunnelStatus.Starting)
        {
            _tunnelManager.Stop();
            ShowToast("Туннель остановлен");
            return;
        }

        string provider = CmbTunnelProvider.SelectedIndex == 1 ? "cloudflared" : "localhost.run";
        BtnTunnelToggle.IsEnabled = false;
        try
        {
            await _tunnelManager.StartAsync(provider, _port);
        }
        finally
        {
            BtnTunnelToggle.IsEnabled = true;
        }
    }

    private async void BtnDownloadCloudflared_Click(object sender, RoutedEventArgs e)
    {
        BtnDownloadCloudflared.IsEnabled = false;
        TxtTunnelStatus.Text = "Скачивание 0%...";
        TxtTunnelStatus.Foreground = (SolidColorBrush)FindResource("WarnBrush");
        try
        {
            var progress = new Progress<double>(p =>
                TxtTunnelStatus.Text = $"Скачивание {Math.Round(p * 100)}%...");
            await _tunnelManager.DownloadCloudflaredAsync(progress);
            ShowToast("cloudflared скачан — можно включать");
        }
        catch (Exception ex)
        {
            ShowToast($"Ошибка загрузки: {ex.Message}");
        }
        finally
        {
            BtnDownloadCloudflared.IsEnabled = true;
            UpdateTunnelControls();
        }
    }

    private void BtnCopyPin_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_authService.CurrentPin);
        ShowToast("PIN-код скопирован");
    }

    private void BtnRegenPin_Click(object sender, RoutedEventArgs e)
    {
        _authService.RegeneratePin();
        ShowToast("PIN-код обновлён");
    }

    private void ChkPause_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;

        bool paused = ChkPause.IsChecked == true;
        _authService.SetPaused(paused);
        ShowToast(paused ? "Доступ поставлен на паузу" : "Доступ возобновлён");
    }

    private void BtnRevokeOne_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            if (_authService.RevokeSessionById(id))
                ShowToast("Устройство отозвано");
        }
    }

    private void BtnRevokeAll_Click(object sender, RoutedEventArgs e)
    {
        _authService.RevokeAllSessions();
        RegenerateQr(newToken: true, animate: true);
        ShowToast("Все доверенные устройства отозваны");
    }

    private void BtnOpenDir_Click(object sender, RoutedEventArgs e)
    {
        string dir = _configStore.GetSnapshot().SharedDirectory;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    private void BtnBrowseDir_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new WinForms.FolderBrowserDialog
        {
            Description = "Выберите папку обмена файлами для DeskLink",
            SelectedPath = _configStore.GetSnapshot().SharedDirectory,
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            Directory.CreateDirectory(dialog.SelectedPath);
            _configStore.Update(c => c.SharedDirectory = dialog.SelectedPath);
            TxtSharedDir.Text = dialog.SelectedPath;
            ShowToast("Папка обмена обновлена");
        }
    }

    private void ChkAutoStart_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;

        bool enabled = ChkAutoStart.IsChecked == true;
        AutoStartService.SetEnabled(enabled);
        ShowToast(enabled ? "Автозапуск включён" : "Автозапуск выключен");
    }

    private void BtnFirewall_Click(object sender, RoutedEventArgs e)
    {
        FirewallService.RequestOpenPort(_port, out string message);
        ShowToast(message);
    }

    private sealed record EndpointItem(NetworkEndpoint Endpoint)
    {
        public override string ToString() => Endpoint.Label;
    }

    private sealed record DeviceViewItem(string Id, string DeviceName, string Subtitle, string IconPath);
}
