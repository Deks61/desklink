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
using DeskLink.Server;
using DeskLink.Service;
using WinForms = System.Windows.Forms;
using MediaColor = System.Windows.Media.Color;

namespace DeskLink.UI;

public partial class MainWindow : Window
{
    private const string PhoneIconData = "M7,2 H17 A2,2 0 0,1 19,4 V20 A2,2 0 0,1 17,22 H7 A2,2 0 0,1 5,20 V4 A2,2 0 0,1 7,2 Z M11,18 H13";
    private const string DesktopIconData = "M3,4 H21 V16 H3 Z M8,20 H16 M12,16 V20";

    private readonly Action<IDeskLinkController> _switchControllerCallback;
    private readonly DispatcherTimer _toastTimer;
    private IDeskLinkController _controller;

    private string _currentToken = string.Empty;
    private UpdateReleaseInfo? _pendingUpdate;
    private bool _allowClose;
    private bool _updatingUi;
    private bool _startupIntroPlayed;
    private int _activeTab;

    public MainWindow(IDeskLinkController controller, Action<IDeskLinkController> switchControllerCallback)
    {
        InitializeComponent();

        _controller = controller;
        _switchControllerCallback = switchControllerCallback;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
        _toastTimer.Tick += (_, _) => HideToast();

        SourceInitialized += (_, _) => WindowStyleHelper.ApplyWindows11Frame(this);
        Loaded += (_, _) =>
        {
            if (!_startupIntroPlayed)
            {
                _startupIntroPlayed = true;
                PlayStartupIntro();
            }
            else
            {
                PlayFadeIn();
            }
            _ = SilentUpdateCheckAsync();
        };

        _controller.StateChanged += OnControllerStateChanged;

        LoadSettingsFields();
        RefreshEndpoints();
        SyncAuthUi();
        UpdateTunnelControls();
        UpdateServiceUi();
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
            UpdateServiceUi();
        }
        finally
        {
            _updatingUi = false;
        }
    }

    public void ShowAndAnimate()
    {
        SyncExternalState();
        IntroOverlay.Visibility = Visibility.Collapsed;
        MainShellGrid.Opacity = 1;
        MainShellScale.ScaleX = 1;
        MainShellScale.ScaleY = 1;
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

        _controller.StateChanged -= OnControllerStateChanged;
        _toastTimer.Stop();
        base.OnClosing(e);
    }

    private void LoadSettingsFields()
    {
        _updatingUi = true;
        try
        {
            var cfg = _controller.GetConfigSnapshot();
            CmbTunnelProvider.SelectedIndex = cfg.TunnelProvider == "cloudflared" ? 1 : 0;
            TxtSharedDir.Text = cfg.SharedDirectory;
            TxtVersionLabel.Text = $"DeskLink v{AppVersion.Current}";
            TxtUpdateStatus.Text = $"Текущая версия: v{AppVersion.Current}";
            TxtConfigPath.Text = $"Конфиг: {_controller.ConfigPath}";
            ChkAutoStart.IsChecked = AutoStartService.IsEnabled();
            BtnFirewall.Content = $"Разрешить порт TCP {_controller.Port}";
            TxtTgToken.Text = cfg.TelegramBotToken;
            TxtTgChatId.Text = cfg.TelegramChatId;
            ChkTgNotify.IsChecked = cfg.TelegramNotifyOnStart;
            ChkTgQuickLogin.IsChecked = cfg.TelegramIncludeQuickLogin;
        }
        finally
        {
            _updatingUi = false;
        }
    }

    private void UpdateServiceUi()
    {
        bool isSvc = _controller.IsServiceMode;
        bool outdated = isSvc && ServiceInstaller.IsInstalledBinaryOutdated();
        ServiceBadge.Visibility = isSvc ? Visibility.Visible : Visibility.Collapsed;
        BtnServiceUpdate.Visibility = outdated ? Visibility.Visible : Visibility.Collapsed;
        if (isSvc)
        {
            ServiceDot.Fill = outdated
                ? (SolidColorBrush)FindResource("WarnBrush")
                : (SolidColorBrush)FindResource("MintBrush");
            TxtServiceStatus.Text = outdated
                ? "Служба активна · доступно обновление бинарника"
                : "Служба активна · работает до входа в Windows";
            BtnServiceToggle.Content = "Удалить службу";
            BtnServiceToggle.Style = (Style)FindResource("DangerButton");
        }
        else
        {
            ServiceDot.Fill = new SolidColorBrush(MediaColor.FromRgb(75, 88, 112));
            TxtServiceStatus.Text = "Обычный режим · работает после входа в Windows";
            BtnServiceToggle.Content = "Установить службу";
            BtnServiceToggle.Style = (Style)FindResource("PrimaryButton");
        }
    }

    private void PlayFadeIn()
    {
        var anim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, anim);
    }

    private void PlayStartupIntro()
    {
        IntroOverlay.Visibility = Visibility.Visible;
        IntroOverlay.Opacity = 1;
        IntroOverlayScale.ScaleX = 1;
        IntroOverlayScale.ScaleY = 1;

        MainShellGrid.Opacity = 0;
        MainShellScale.ScaleX = 0.94;
        MainShellScale.ScaleY = 0.94;

        var cubicOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var cubicInOut = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var popOut = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 };

        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)) { EasingFunction = cubicOut });

        // Beat 1 (0-420ms): Horizontal neon light beam sweep
        IntroBeamShift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(-820, 820, TimeSpan.FromMilliseconds(420)) { EasingFunction = cubicInOut });
        var beamOpacity = new DoubleAnimationUsingKeyFrames();
        beamOpacity.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        beamOpacity.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140))));
        beamOpacity.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(420))));
        IntroBeamGroup.BeginAnimation(OpacityProperty, beamOpacity);

        // Beat 2 (190-880ms): Core flash + dual blue/mint shockwaves + emblem pop
        var flashScale = new DoubleAnimation(0.2, 2.15, TimeSpan.FromMilliseconds(520))
        {
            BeginTime = TimeSpan.FromMilliseconds(190),
            EasingFunction = cubicOut
        };
        IntroFlashScale.BeginAnimation(ScaleTransform.ScaleXProperty, flashScale);
        IntroFlashScale.BeginAnimation(ScaleTransform.ScaleYProperty, flashScale);
        var flashOpacity = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(190) };
        flashOpacity.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        flashOpacity.KeyFrames.Add(new LinearDoubleKeyFrame(0.92, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90))));
        flashOpacity.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(520))));
        IntroFlash.BeginAnimation(OpacityProperty, flashOpacity);

        var waveBlueScale = new DoubleAnimation(0.48, 2.45, TimeSpan.FromMilliseconds(680))
        {
            BeginTime = TimeSpan.FromMilliseconds(200),
            EasingFunction = cubicOut
        };
        IntroWaveBlueScale.BeginAnimation(ScaleTransform.ScaleXProperty, waveBlueScale);
        IntroWaveBlueScale.BeginAnimation(ScaleTransform.ScaleYProperty, waveBlueScale);
        IntroWaveBlue.BeginAnimation(OpacityProperty, new DoubleAnimation(0.88, 0, TimeSpan.FromMilliseconds(680))
        {
            BeginTime = TimeSpan.FromMilliseconds(200),
            EasingFunction = cubicOut
        });

        var waveMintScale = new DoubleAnimation(0.48, 2.15, TimeSpan.FromMilliseconds(640))
        {
            BeginTime = TimeSpan.FromMilliseconds(295),
            EasingFunction = cubicOut
        };
        IntroWaveMintScale.BeginAnimation(ScaleTransform.ScaleXProperty, waveMintScale);
        IntroWaveMintScale.BeginAnimation(ScaleTransform.ScaleYProperty, waveMintScale);
        IntroWaveMint.BeginAnimation(OpacityProperty, new DoubleAnimation(0.82, 0, TimeSpan.FromMilliseconds(640))
        {
            BeginTime = TimeSpan.FromMilliseconds(295),
            EasingFunction = cubicOut
        });

        IntroLogoTile.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240))
        {
            BeginTime = TimeSpan.FromMilliseconds(210),
            EasingFunction = cubicOut
        });
        var logoScale = new DoubleAnimation(0.5, 1.0, TimeSpan.FromMilliseconds(420))
        {
            BeginTime = TimeSpan.FromMilliseconds(210),
            EasingFunction = popOut
        };
        IntroLogoScale.BeginAnimation(ScaleTransform.ScaleXProperty, logoScale);
        IntroLogoScale.BeginAnimation(ScaleTransform.ScaleYProperty, logoScale);

        // Beat 3 (330-780ms): Brand title + center-expanding neon divider
        IntroTextWrap.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320))
        {
            BeginTime = TimeSpan.FromMilliseconds(330),
            EasingFunction = cubicOut
        });
        IntroTextShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(320))
        {
            BeginTime = TimeSpan.FromMilliseconds(330),
            EasingFunction = cubicOut
        });
        IntroDividerScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(380))
        {
            BeginTime = TimeSpan.FromMilliseconds(380),
            EasingFunction = cubicOut
        });

        // Beat 4 (900-1220ms): Console zoom into the dashboard
        var dismissTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        dismissTimer.Tick += (_, _) =>
        {
            dismissTimer.Stop();

            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(300)) { EasingFunction = cubicInOut };
            fadeOut.Completed += (_, _) => IntroOverlay.Visibility = Visibility.Collapsed;
            IntroOverlay.BeginAnimation(OpacityProperty, fadeOut);

            var overlayZoom = new DoubleAnimation(1.0, 1.24, TimeSpan.FromMilliseconds(300)) { EasingFunction = cubicInOut };
            IntroOverlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, overlayZoom);
            IntroOverlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, overlayZoom);

            MainShellGrid.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(340)) { EasingFunction = cubicOut });
            var shellZoom = new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(340)) { EasingFunction = cubicOut };
            MainShellScale.BeginAnimation(ScaleTransform.ScaleXProperty, shellZoom);
            MainShellScale.BeginAnimation(ScaleTransform.ScaleYProperty, shellZoom);

            StaggerCardIn(CardQr, CardQrShift, 40);
            StaggerCardIn(CardTunnel, CardTunnelShift, 95);
            StaggerCardIn(CardPin, CardPinShift, 150);
        };
        dismissTimer.Start();
    }

    private static void StaggerCardIn(UIElement card, TranslateTransform shift, int delayMs)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        card.Opacity = 0;
        shift.Y = 16;
        card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300))
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            EasingFunction = ease
        });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(300))
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            EasingFunction = ease
        });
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
        if (index == 2)
            UpdateServiceUi();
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

    private void OnControllerStateChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() =>
            {
                SyncAuthUi();
                UpdateTunnelControls();
                UpdateServiceUi();
            });
            return;
        }
        SyncAuthUi();
        UpdateTunnelControls();
        UpdateServiceUi();
    }

    private void SyncAuthUi()
    {
        bool paused = _controller.IsPaused;
        var sessions = _controller.GetActiveSessions();

        TxtStatusBadge.Text = paused ? "Пауза" : $"Онлайн · :{_controller.Port}";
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

        string pin = _controller.CurrentPin;
        TxtPin.Text = pin.Length == 6 ? $"{pin[..3]} {pin[3..]}" : pin;

        _updatingUi = true;
        ChkPause.IsChecked = paused;
        _updatingUi = false;

        BtnTabDevices.Content = $"Устройства ({sessions.Count})";
        RefreshDevicesList(sessions);
    }

    private void RefreshDevicesList(IReadOnlyList<DeviceSession>? preloaded = null)
    {
        var sessions = preloaded ?? _controller.GetActiveSessions();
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

        switch (_controller.TunnelStatus)
        {
            case TunnelStatus.Starting:
                BtnTunnelToggle.Content = "Остановить";
                BtnTunnelToggle.Style = (Style)FindResource("DangerButton");
                TunnelDot.Fill = (SolidColorBrush)FindResource("WarnBrush");
                TxtTunnelStatus.Text = $"Запуск {_controller.TunnelProvider}...";
                TxtTunnelStatus.Foreground = (SolidColorBrush)FindResource("WarnBrush");
                BtnDownloadCloudflared.Visibility = Visibility.Collapsed;
                break;

            case TunnelStatus.Running:
                BtnTunnelToggle.Content = "Остановить";
                BtnTunnelToggle.Style = (Style)FindResource("DangerButton");
                TunnelDot.Fill = (SolidColorBrush)FindResource("MintBrush");
                TxtTunnelStatus.Text = _controller.PublicUrl ?? "Туннель активен";
                TxtTunnelStatus.Foreground = (SolidColorBrush)FindResource("MintBrush");
                BtnDownloadCloudflared.Visibility = Visibility.Collapsed;
                RegenerateQr(newToken: false, animate: false);
                break;

            case TunnelStatus.Error:
                BtnTunnelToggle.Content = "Включить";
                BtnTunnelToggle.Style = (Style)FindResource("PrimaryButton");
                TunnelDot.Fill = (SolidColorBrush)FindResource("DangerBrush");
                TxtTunnelStatus.Text = _controller.TunnelError ?? "Ошибка туннеля";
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
            var cfg = _controller.GetConfigSnapshot();
            var endpoints = NetworkDiscovery.GetEndpoints(_controller.Port, cfg.CustomExternalUrl);
            CmbEndpoints.Items.Clear();
            foreach (var ep in endpoints)
                CmbEndpoints.Items.Add(new EndpointItem(ep));

            if (CmbEndpoints.Items.Count == 0)
            {
                var fallback = new NetworkEndpoint("lan", $"Локально (127.0.0.1:{_controller.Port})", "127.0.0.1", $"http://127.0.0.1:{_controller.Port}");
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
            _currentToken = _controller.GeneratePairingToken();

        string baseUrl = _controller.TunnelStatus == TunnelStatus.Running && !string.IsNullOrEmpty(_controller.PublicUrl)
            ? _controller.PublicUrl!
            : (CmbEndpoints.SelectedItem as EndpointItem)?.Endpoint.Url ?? $"http://127.0.0.1:{_controller.Port}";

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

    private void AttachController(IDeskLinkController next)
    {
        _controller.StateChanged -= OnControllerStateChanged;
        _controller = next;
        _controller.StateChanged += OnControllerStateChanged;
        _switchControllerCallback(next);

        _currentToken = string.Empty;
        LoadSettingsFields();
        RefreshEndpoints();
        SyncAuthUi();
        UpdateTunnelControls();
        UpdateServiceUi();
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
        _controller.UpdateConfig(c => c.TunnelProvider = prov);
        UpdateTunnelControls();
    }

    private async void BtnTunnelToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_controller.TunnelStatus is TunnelStatus.Running or TunnelStatus.Starting)
        {
            _controller.StopTunnel();
            ShowToast("Туннель остановлен");
            return;
        }

        string provider = CmbTunnelProvider.SelectedIndex == 1 ? "cloudflared" : "localhost.run";
        BtnTunnelToggle.IsEnabled = false;
        try
        {
            await _controller.StartTunnelAsync(provider);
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
            var helper = new TunnelManager();
            var progress = new Progress<double>(p =>
                TxtTunnelStatus.Text = $"Скачивание {Math.Round(p * 100)}%...");
            await helper.DownloadCloudflaredAsync(progress);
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
        Clipboard.SetText(_controller.CurrentPin);
        ShowToast("PIN-код скопирован");
    }

    private void BtnRegenPin_Click(object sender, RoutedEventArgs e)
    {
        _controller.RegeneratePin();
        ShowToast("PIN-код обновлён");
    }

    private void ChkPause_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingUi)
            return;

        bool paused = ChkPause.IsChecked == true;
        _controller.SetPaused(paused);
        ShowToast(paused ? "Доступ поставлен на паузу" : "Доступ возобновлён");
    }

    private void BtnRevokeOne_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string id)
        {
            if (_controller.RevokeSessionById(id))
                ShowToast("Устройство отозвано");
        }
    }

    private void BtnRevokeAll_Click(object sender, RoutedEventArgs e)
    {
        _controller.RevokeAllSessions();
        RegenerateQr(newToken: true, animate: true);
        ShowToast("Все доверенные устройства отозваны");
    }

    private async void BtnServiceUpdate_Click(object sender, RoutedEventArgs e)
    {
        BtnServiceUpdate.IsEnabled = false;
        BtnServiceToggle.IsEnabled = false;
        try
        {
            string srcConfig = _controller.ConfigPath;
            string sharedDir = _controller.GetConfigSnapshot().SharedDirectory;
            var res = await Task.Run(() => ServiceInstaller.LaunchElevatedInstaller(install: true, srcConfig, sharedDir));
            if (res.Ok)
            {
                await Task.Delay(500);
                AttachController(new ServiceDeskLinkController());
                ShowToast("Служба обновлена и перезапущена");
            }
            else
            {
                ShowToast(res.Message);
            }
        }
        finally
        {
            BtnServiceUpdate.IsEnabled = true;
            BtnServiceToggle.IsEnabled = true;
            UpdateServiceUi();
        }
    }

    private async void BtnServiceToggle_Click(object sender, RoutedEventArgs e)
    {
        BtnServiceToggle.IsEnabled = false;
        try
        {
            if (!_controller.IsServiceMode)
            {
                string srcConfig = _controller.ConfigPath;
                string sharedDir = _controller.GetConfigSnapshot().SharedDirectory;

                // Stop local server before elevated service grabs the port.
                await _controller.StopLocalServerAsync();

                var res = await Task.Run(() => ServiceInstaller.LaunchElevatedInstaller(install: true, srcConfig, sharedDir));
                if (res.Ok)
                {
                    await Task.Delay(500);
                    AttachController(new ServiceDeskLinkController());
                    ShowToast("Служба установлена — работает на экране блокировки");
                }
                else
                {
                    // Restore local server if user cancelled UAC or install failed.
                    StartLocalFallbackController(srcConfig);
                    ShowToast(res.Message);
                }
            }
            else
            {
                string userConfig = ConfigStore.ResolveConfigPath();
                var res = await Task.Run(() => ServiceInstaller.LaunchElevatedInstaller(install: false, userConfig, string.Empty));
                if (res.Ok)
                {
                    StartLocalFallbackController(userConfig);
                    ShowToast("Служба удалена — вернулись в обычный режим");
                }
                else
                {
                    ShowToast(res.Message);
                }
            }
        }
        finally
        {
            BtnServiceToggle.IsEnabled = true;
            UpdateServiceUi();
        }
    }

    private void StartLocalFallbackController(string configPath)
    {
        try
        {
            var cfgStore = new ConfigStore(configPath);
            var cfg = cfgStore.GetSnapshot();
            var auth = new AuthService(cfgStore);
            var files = new FileShareService(() => cfgStore.GetSnapshot().SharedDirectory);
            var desktop = new LocalDesktopBridge(
                new InputService(),
                new ScreenCaptureService(),
                new AudioService(),
                new ClipboardService(),
                new PowerService());
            var tunnel = new TunnelManager();
            var webHost = new WebHostRunner(cfgStore, auth, files, desktop);
            webHost.StartAsync(cfg.Port).GetAwaiter().GetResult();
            AttachController(new LocalDeskLinkController(cfgStore, auth, tunnel, webHost));
        }
        catch (Exception ex)
        {
            ShowToast($"Не удалось перезапустить сервер: {ex.Message}");
        }
    }

    private async void BtnTgDetect_Click(object sender, RoutedEventArgs e)
    {
        string token = TxtTgToken.Text.Trim();
        BtnTgDetect.IsEnabled = false;
        try
        {
            var res = await _controller.DetectTelegramChatAsync(token);
            if (res.Ok && !string.IsNullOrWhiteSpace(res.ChatId))
                TxtTgChatId.Text = res.ChatId;
            ShowToast(res.Message);
        }
        finally
        {
            BtnTgDetect.IsEnabled = true;
        }
    }

    private void BtnTgSave_Click(object sender, RoutedEventArgs e)
    {
        string token = TxtTgToken.Text.Trim();
        string chatId = TxtTgChatId.Text.Trim();
        bool notify = ChkTgNotify.IsChecked == true;
        bool quickLogin = ChkTgQuickLogin.IsChecked == true;

        _controller.UpdateConfig(c =>
        {
            c.TelegramBotToken = token;
            c.TelegramChatId = chatId;
            c.TelegramNotifyOnStart = notify;
            c.TelegramIncludeQuickLogin = quickLogin;
            if (notify && !string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(chatId))
                c.AutoStartTunnel = true;
        });

        ShowToast(notify
            ? "Telegram сохранён · авто-туннель включён"
            : "Настройки Telegram сохранены");
    }

    private async void BtnTgTest_Click(object sender, RoutedEventArgs e)
    {
        BtnTgTest.IsEnabled = false;
        try
        {
            var res = await _controller.TestTelegramAsync(TxtTgToken.Text.Trim(), TxtTgChatId.Text.Trim());
            ShowToast(res.Message);
        }
        finally
        {
            BtnTgTest.IsEnabled = true;
        }
    }

    private void BtnOpenDir_Click(object sender, RoutedEventArgs e)
    {
        string dir = _controller.GetConfigSnapshot().SharedDirectory;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    private void BtnBrowseDir_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new WinForms.FolderBrowserDialog
        {
            Description = "Выберите папку обмена файлами для DeskLink",
            SelectedPath = _controller.GetConfigSnapshot().SharedDirectory,
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog() == WinForms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            Directory.CreateDirectory(dialog.SelectedPath);
            _controller.UpdateConfig(c => c.SharedDirectory = dialog.SelectedPath);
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
        FirewallService.RequestOpenPort(_controller.Port, out string message);
        ShowToast(message);
    }

    private async Task SilentUpdateCheckAsync()
    {
        try
        {
            await Task.Delay(3000);
            if (_allowClose)
                return;
            await CheckUpdatesAsync(silent: true);
        }
        catch { }
    }

    private async Task CheckUpdatesAsync(bool silent)
    {
        BtnCheckUpdate.IsEnabled = false;
        if (!silent)
        {
            TxtUpdateStatus.Text = "Проверка обновлений...";
            TxtUpdateStatus.Foreground = (SolidColorBrush)FindResource("MutedBrush");
        }

        try
        {
            var res = await AppUpdater.CheckLatestAsync();
            if (!res.Ok || res.Release is null)
            {
                if (!silent)
                {
                    TxtUpdateStatus.Text = res.Message;
                    TxtUpdateStatus.Foreground = (SolidColorBrush)FindResource("DangerBrush");
                    ShowToast(res.Message);
                }
                return;
            }

            if (res.Release.IsNewer)
            {
                _pendingUpdate = res.Release;
                TxtUpdateStatus.Text = $"Доступна версия {res.Release.TagName} (у вас v{AppVersion.Current})";
                TxtUpdateStatus.Foreground = (SolidColorBrush)FindResource("MintBrush");
                BtnApplyUpdate.Visibility = Visibility.Visible;
                BtnTabSettings.Content = "Настройки •";
                ShowToast($"Доступно обновление DeskLink {res.Release.TagName}");
            }
            else
            {
                _pendingUpdate = null;
                TxtUpdateStatus.Text = $"Установлена последняя версия (v{AppVersion.Current})";
                TxtUpdateStatus.Foreground = (SolidColorBrush)FindResource("TextBrush");
                BtnApplyUpdate.Visibility = Visibility.Collapsed;
                BtnTabSettings.Content = "Настройки";
                if (!silent)
                    ShowToast(res.Message);
            }
        }
        finally
        {
            BtnCheckUpdate.IsEnabled = true;
        }
    }

    private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        await CheckUpdatesAsync(silent: false);
    }

    private async void BtnApplyUpdate_Click(object sender, RoutedEventArgs e)
    {
        var release = _pendingUpdate;
        if (release is null)
            return;

        BtnApplyUpdate.IsEnabled = false;
        BtnCheckUpdate.IsEnabled = false;
        TxtUpdateStatus.Text = "Скачивание обновления 0%...";
        TxtUpdateStatus.Foreground = (SolidColorBrush)FindResource("WarnBrush");

        try
        {
            var progress = new Progress<double>(p =>
                TxtUpdateStatus.Text = $"Скачивание обновления {Math.Round(p * 100)}%...");
            string downloaded = await AppUpdater.DownloadAndVerifyExeAsync(release, progress);

            TxtUpdateStatus.Text = "SHA-256 проверен — перезапуск...";
            if (AppUpdater.LaunchSelfReplaceScript(downloaded, out string msg))
            {
                ShowToast(msg);
                await Task.Delay(300);
                AllowClose();
                Close();
                System.Windows.Application.Current.Shutdown();
            }
            else
            {
                TxtUpdateStatus.Text = msg;
                TxtUpdateStatus.Foreground = (SolidColorBrush)FindResource("DangerBrush");
                ShowToast(msg);
            }
        }
        catch (Exception ex)
        {
            TxtUpdateStatus.Text = $"Ошибка обновления: {ex.Message}";
            TxtUpdateStatus.Foreground = (SolidColorBrush)FindResource("DangerBrush");
            ShowToast($"Ошибка обновления: {ex.Message}");
        }
        finally
        {
            BtnApplyUpdate.IsEnabled = true;
            BtnCheckUpdate.IsEnabled = true;
        }
    }

    private sealed record EndpointItem(NetworkEndpoint Endpoint)
    {
        public override string ToString() => Endpoint.Label;
    }

    private sealed record DeviceViewItem(string Id, string DeviceName, string Subtitle, string IconPath);
}
