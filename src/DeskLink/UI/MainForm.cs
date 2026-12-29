using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using DeskLink.Core;
using DeskLink.Native;
using DeskLink.Network;
using DeskLink.Security;

namespace DeskLink.UI;

public sealed class MainForm : Form
{
    private static readonly Color BgColor = Color.FromArgb(17, 21, 30);
    private static readonly Color CardColor = Color.FromArgb(27, 34, 48);
    private static readonly Color Surface2Color = Color.FromArgb(37, 46, 64);
    private static readonly Color BorderColor = Color.FromArgb(52, 65, 88);
    private static readonly Color TextColor = Color.FromArgb(236, 241, 248);
    private static readonly Color MutedColor = Color.FromArgb(148, 163, 184);
    private static readonly Color AccentColor = Color.FromArgb(79, 140, 255);
    private static readonly Color GreenColor = Color.FromArgb(56, 217, 169);
    private static readonly Color WarnColor = Color.FromArgb(245, 165, 36);
    private static readonly Color DangerColor = Color.FromArgb(239, 71, 111);

    private readonly ConfigStore _configStore;
    private readonly AuthService _authService;
    private readonly TunnelManager _tunnelManager;
    private readonly int _port;

    private readonly Label _lblServerStatus;
    private readonly Label _lblDevices;
    private readonly PictureBox _qrBox;
    private readonly TextBox _txtPairUrl;
    private readonly ComboBox _cmbEndpoints;
    private readonly ComboBox _cmbTunnelProvider;
    private readonly Button _btnTunnelToggle;
    private readonly Button _btnDownloadCloudflared;
    private readonly Label _lblTunnelStatus;
    private readonly Label _lblPin;
    private readonly Button _btnPause;
    private readonly TextBox _txtSharedDir;
    private readonly CheckBox _chkAutoStart;

    private Bitmap? _qrBitmap;
    private string _currentToken = string.Empty;
    private bool _allowClose;
    private bool _updatingUi;

    public MainForm(ConfigStore configStore, AuthService authService, TunnelManager tunnelManager, int port, Icon appIcon)
    {
        _configStore = configStore;
        _authService = authService;
        _tunnelManager = tunnelManager;
        _port = port;

        Text = "DeskLink — Пульт ПК с телефона";
        Icon = appIcon;
        BackColor = BgColor;
        ForeColor = TextColor;
        Font = new Font("Segoe UI", 9.5f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(760, 560);

        // Header
        var header = new Panel { Location = new Point(16, 12), Size = new Size(728, 42), BackColor = BgColor };
        var lblTitle = new Label
        {
            Text = "DeskLink",
            Font = new Font("Segoe UI", 16f, FontStyle.Bold),
            ForeColor = TextColor,
            AutoSize = true,
            Location = new Point(0, 4)
        };
        _lblServerStatus = new Label
        {
            Text = $"● Работает на порту {_port}",
            ForeColor = GreenColor,
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold),
            AutoSize = true,
            Location = new Point(125, 13)
        };
        _lblDevices = new Label
        {
            Text = "Устройств: 0",
            ForeColor = MutedColor,
            TextAlign = ContentAlignment.MiddleRight,
            Size = new Size(160, 26),
            Location = new Point(568, 9)
        };
        header.Controls.AddRange([lblTitle, _lblServerStatus, _lblDevices]);
        Controls.Add(header);

        // Left card: QR
        var qrCard = CreateCard(16, 62, 290, 480);
        var lblQrTitle = CreateSectionTitle("Сканируйте телефоном", 16, 14);
        _qrBox = new PictureBox
        {
            Location = new Point(25, 44),
            Size = new Size(240, 240),
            BackColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle
        };
        _qrBox.Paint += QrBox_Paint;

        var lblQrHint = new Label
        {
            Text = "Одноразовая ссылка действует 5 минут.\nНа телефоне можно добавить на экран как приложение.",
            ForeColor = MutedColor,
            Font = new Font("Segoe UI", 8.2f),
            Location = new Point(16, 292),
            Size = new Size(258, 38)
        };

        _txtPairUrl = new TextBox
        {
            Location = new Point(16, 336),
            Size = new Size(258, 26),
            ReadOnly = true,
            BackColor = Surface2Color,
            ForeColor = TextColor,
            BorderStyle = BorderStyle.FixedSingle
        };

        var btnCopyUrl = CreateButton("Копировать ссылку", 16, 372, 258, 34, AccentColor);
        btnCopyUrl.Click += (_, _) =>
        {
            if (!string.IsNullOrEmpty(_txtPairUrl.Text))
            {
                Clipboard.SetText(_txtPairUrl.Text);
                MessageBox.Show(this, "Ссылка скопирована в буфер обмена.", "DeskLink", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };

        var btnNewToken = CreateButton("Новый QR-токен", 16, 414, 258, 34, Surface2Color);
        btnNewToken.Click += (_, _) => RegenerateQr(newToken: true);

        qrCard.Controls.AddRange([lblQrTitle, _qrBox, lblQrHint, _txtPairUrl, btnCopyUrl, btnNewToken]);
        Controls.Add(qrCard);

        // Right column: Network & Tunnel
        var netCard = CreateCard(320, 62, 424, 186);
        var lblNetTitle = CreateSectionTitle("Подключение (Wi-Fi / VPN)", 16, 12);

        _cmbEndpoints = new ComboBox
        {
            Location = new Point(16, 38),
            Size = new Size(300, 28),
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Surface2Color,
            ForeColor = TextColor
        };
        _cmbEndpoints.SelectedIndexChanged += (_, _) =>
        {
            if (!_updatingUi)
                RegenerateQr(newToken: false);
        };

        var btnRefreshNet = CreateButton("Обновить", 322, 36, 86, 30, Surface2Color);
        btnRefreshNet.Click += (_, _) => RefreshEndpoints();

        var lblTunnelTitle = CreateSectionTitle("Удалённый доступ (4G/5G, бесплатно)", 16, 78);
        _cmbTunnelProvider = new ComboBox
        {
            Location = new Point(16, 104),
            Size = new Size(258, 28),
            DropDownStyle = ComboBoxStyle.DropDownList,
            BackColor = Surface2Color,
            ForeColor = TextColor
        };
        _cmbTunnelProvider.Items.Add("localhost.run (SSH, без установки)");
        _cmbTunnelProvider.Items.Add("Cloudflare Tunnel (быстрее для видео)");
        _cmbTunnelProvider.SelectedIndex = _configStore.GetSnapshot().TunnelProvider == "cloudflared" ? 1 : 0;
        _cmbTunnelProvider.SelectedIndexChanged += (_, _) =>
        {
            string prov = _cmbTunnelProvider.SelectedIndex == 1 ? "cloudflared" : "localhost.run";
            _configStore.Update(c => c.TunnelProvider = prov);
            UpdateTunnelControls();
        };

        _btnTunnelToggle = CreateButton("Включить", 282, 102, 126, 30, AccentColor);
        _btnTunnelToggle.Click += async (_, _) => await ToggleTunnelAsync();

        _btnDownloadCloudflared = CreateButton("Скачать cloudflared", 16, 140, 160, 28, Surface2Color);
        _btnDownloadCloudflared.Visible = false;
        _btnDownloadCloudflared.Click += async (_, _) => await DownloadCloudflaredAsync();

        _lblTunnelStatus = new Label
        {
            Text = "Туннель выключен",
            ForeColor = MutedColor,
            Location = new Point(16, 144),
            Size = new Size(392, 34),
            Font = new Font("Segoe UI", 8.5f)
        };

        netCard.Controls.AddRange([
            lblNetTitle, _cmbEndpoints, btnRefreshNet,
            lblTunnelTitle, _cmbTunnelProvider, _btnTunnelToggle,
            _btnDownloadCloudflared, _lblTunnelStatus
        ]);
        Controls.Add(netCard);

        // Security card
        var secCard = CreateCard(320, 260, 424, 124);
        var lblSecTitle = CreateSectionTitle("Безопасность и PIN-код", 16, 12);

        _lblPin = new Label
        {
            Text = FormatPin(_authService.CurrentPin),
            Font = new Font("Consolas", 22f, FontStyle.Bold),
            ForeColor = GreenColor,
            AutoSize = true,
            Location = new Point(16, 38)
        };

        var btnRegenPin = CreateButton("Сменить PIN", 190, 40, 112, 32, Surface2Color);
        btnRegenPin.Click += (_, _) => _authService.RegeneratePin();

        _btnPause = CreateButton("Пауза доступа", 16, 80, 190, 32, WarnColor);
        _btnPause.ForeColor = Color.FromArgb(20, 20, 20);
        _btnPause.Click += (_, _) => _authService.SetPaused(!_authService.IsPaused);

        var btnKickAll = CreateButton("Кикнуть все устройства", 216, 80, 192, 32, DangerColor);
        btnKickAll.Click += (_, _) =>
        {
            _authService.RevokeAllSessions();
            RegenerateQr(newToken: true);
        };

        secCard.Controls.AddRange([lblSecTitle, _lblPin, btnRegenPin, _btnPause, btnKickAll]);
        Controls.Add(secCard);

        // Settings card
        var cfgCard = CreateCard(320, 396, 424, 146);
        var lblCfgTitle = CreateSectionTitle("Папка обмена и система", 16, 12);

        _txtSharedDir = new TextBox
        {
            Location = new Point(16, 38),
            Size = new Size(254, 26),
            ReadOnly = true,
            BackColor = Surface2Color,
            ForeColor = TextColor,
            BorderStyle = BorderStyle.FixedSingle,
            Text = _configStore.GetSnapshot().SharedDirectory
        };

        var btnOpenDir = CreateButton("Открыть", 276, 36, 64, 28, Surface2Color);
        btnOpenDir.Click += (_, _) => OpenSharedDir();

        var btnBrowseDir = CreateButton("...", 346, 36, 62, 28, Surface2Color);
        btnBrowseDir.Click += (_, _) => ChooseSharedDir();

        _chkAutoStart = new CheckBox
        {
            Text = "Запускать DeskLink вместе с Windows",
            Checked = AutoStartService.IsEnabled(),
            ForeColor = TextColor,
            AutoSize = true,
            Location = new Point(16, 76)
        };
        _chkAutoStart.CheckedChanged += (_, _) =>
        {
            if (!_updatingUi)
                AutoStartService.SetEnabled(_chkAutoStart.Checked);
        };

        var btnFirewall = CreateButton("Разрешить порт в Firewall (для Wi-Fi)", 16, 106, 392, 30, Surface2Color);
        btnFirewall.Click += (_, _) =>
        {
            bool ok = FirewallService.RequestOpenPort(_port, out string msg);
            MessageBox.Show(this, msg, "DeskLink", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        };

        cfgCard.Controls.AddRange([lblCfgTitle, _txtSharedDir, btnOpenDir, btnBrowseDir, _chkAutoStart, btnFirewall]);
        Controls.Add(cfgCard);

        _authService.StateChanged += OnServiceStateChanged;
        _tunnelManager.StateChanged += OnTunnelStateChanged;

        RefreshEndpoints();
        SyncAuthUi();
        UpdateTunnelControls();
    }

    public void AllowClose() => _allowClose = true;

    public void SyncExternalState()
    {
        if (InvokeRequired)
        {
            BeginInvoke(SyncExternalState);
            return;
        }
        _updatingUi = true;
        try
        {
            _chkAutoStart.Checked = AutoStartService.IsEnabled();
            SyncAuthUi();
            UpdateTunnelControls();
        }
        finally
        {
            _updatingUi = false;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_allowClose && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _authService.StateChanged -= OnServiceStateChanged;
        _tunnelManager.StateChanged -= OnTunnelStateChanged;
        _qrBitmap?.Dispose();
        _qrBitmap = null;
        base.OnFormClosing(e);
    }

    private void QrBox_Paint(object? sender, PaintEventArgs e)
    {
        e.Graphics.Clear(Color.White);
        if (_qrBitmap is null)
            return;

        e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half;
        e.Graphics.DrawImage(_qrBitmap, new Rectangle(0, 0, _qrBox.Width, _qrBox.Height));
    }

    private void OnServiceStateChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(SyncAuthUi); return; }
        SyncAuthUi();
    }

    private void OnTunnelStateChanged()
    {
        if (IsDisposed) return;
        if (InvokeRequired) { BeginInvoke(UpdateTunnelControls); return; }
        UpdateTunnelControls();
    }

    private void SyncAuthUi()
    {
        bool paused = _authService.IsPaused;
        _lblServerStatus.Text = paused ? "● Доступ на паузе" : $"● Работает на порту {_port}";
        _lblServerStatus.ForeColor = paused ? WarnColor : GreenColor;
        _lblDevices.Text = $"Устройств: {_authService.GetActiveSessions().Count}";
        _lblPin.Text = FormatPin(_authService.CurrentPin);
        _btnPause.Text = paused ? "Возобновить доступ" : "Пауза доступа";
        _btnPause.BackColor = paused ? GreenColor : WarnColor;
    }

    private void UpdateTunnelControls()
    {
        bool cloudflareSelected = _cmbTunnelProvider.SelectedIndex == 1;
        bool hasCloudflared = TunnelManager.FindCloudflaredExecutable() is not null;

        switch (_tunnelManager.Status)
        {
            case TunnelStatus.Starting:
                _btnTunnelToggle.Text = "Остановить";
                _btnTunnelToggle.BackColor = DangerColor;
                _lblTunnelStatus.Text = $"Запуск {_tunnelManager.Provider}...";
                _lblTunnelStatus.ForeColor = WarnColor;
                _btnDownloadCloudflared.Visible = false;
                _lblTunnelStatus.Location = new Point(16, 144);
                _lblTunnelStatus.Size = new Size(392, 34);
                break;

            case TunnelStatus.Running:
                _btnTunnelToggle.Text = "Остановить";
                _btnTunnelToggle.BackColor = DangerColor;
                _lblTunnelStatus.Text = $"Активен: {_tunnelManager.PublicUrl}";
                _lblTunnelStatus.ForeColor = GreenColor;
                _btnDownloadCloudflared.Visible = false;
                _lblTunnelStatus.Location = new Point(16, 144);
                _lblTunnelStatus.Size = new Size(392, 34);
                RegenerateQr(newToken: false);
                break;

            case TunnelStatus.Error:
                _btnTunnelToggle.Text = "Включить";
                _btnTunnelToggle.BackColor = AccentColor;
                _lblTunnelStatus.Text = _tunnelManager.LastError ?? "Ошибка туннеля";
                _lblTunnelStatus.ForeColor = DangerColor;
                ShowDownloadBtnIfNeeded(cloudflareSelected && !hasCloudflared);
                break;

            default:
                _btnTunnelToggle.Text = "Включить";
                _btnTunnelToggle.BackColor = AccentColor;
                _lblTunnelStatus.Text = cloudflareSelected && !hasCloudflared
                    ? "cloudflared не установлен"
                    : "Туннель выключен";
                _lblTunnelStatus.ForeColor = MutedColor;
                ShowDownloadBtnIfNeeded(cloudflareSelected && !hasCloudflared);
                RegenerateQr(newToken: false);
                break;
        }
    }

    private void ShowDownloadBtnIfNeeded(bool show)
    {
        _btnDownloadCloudflared.Visible = show;
        if (show)
        {
            _lblTunnelStatus.Location = new Point(184, 144);
            _lblTunnelStatus.Size = new Size(224, 34);
        }
        else
        {
            _lblTunnelStatus.Location = new Point(16, 144);
            _lblTunnelStatus.Size = new Size(392, 34);
        }
    }

    private async Task ToggleTunnelAsync()
    {
        if (_tunnelManager.Status is TunnelStatus.Running or TunnelStatus.Starting)
        {
            _tunnelManager.Stop();
            return;
        }

        string provider = _cmbTunnelProvider.SelectedIndex == 1 ? "cloudflared" : "localhost.run";
        _btnTunnelToggle.Enabled = false;
        try
        {
            await _tunnelManager.StartAsync(provider, _port);
        }
        finally
        {
            _btnTunnelToggle.Enabled = true;
        }
    }

    private async Task DownloadCloudflaredAsync()
    {
        _btnDownloadCloudflared.Enabled = false;
        _lblTunnelStatus.Text = "Скачивание 0%...";
        _lblTunnelStatus.ForeColor = WarnColor;
        try
        {
            var progress = new Progress<double>(p =>
            {
                if (!IsDisposed)
                    _lblTunnelStatus.Text = $"Скачивание {Math.Round(p * 100)}%";
            });
            await _tunnelManager.DownloadCloudflaredAsync(progress);
            _lblTunnelStatus.Text = "cloudflared скачан — можно включать";
            _lblTunnelStatus.ForeColor = GreenColor;
        }
        catch (Exception ex)
        {
            _lblTunnelStatus.Text = $"Ошибка: {ex.Message}";
            _lblTunnelStatus.ForeColor = DangerColor;
        }
        finally
        {
            _btnDownloadCloudflared.Enabled = true;
            UpdateTunnelControls();
        }
    }

    private void RefreshEndpoints()
    {
        _updatingUi = true;
        try
        {
            var cfg = _configStore.GetSnapshot();
            var endpoints = NetworkDiscovery.GetEndpoints(_port, cfg.CustomExternalUrl);
            _cmbEndpoints.Items.Clear();
            foreach (var ep in endpoints)
                _cmbEndpoints.Items.Add(new EndpointItem(ep));

            if (_cmbEndpoints.Items.Count == 0)
            {
                var fallback = new NetworkEndpoint("lan", $"Локально (127.0.0.1:{_port})", "127.0.0.1", $"http://127.0.0.1:{_port}");
                _cmbEndpoints.Items.Add(new EndpointItem(fallback));
            }

            _cmbEndpoints.SelectedIndex = 0;
        }
        finally
        {
            _updatingUi = false;
        }
        RegenerateQr(newToken: string.IsNullOrEmpty(_currentToken));
    }

    private void RegenerateQr(bool newToken)
    {
        if (newToken || string.IsNullOrEmpty(_currentToken))
            _currentToken = _authService.GeneratePairingToken();

        string baseUrl = _tunnelManager.Status == TunnelStatus.Running && !string.IsNullOrEmpty(_tunnelManager.PublicUrl)
            ? _tunnelManager.PublicUrl!
            : (_cmbEndpoints.SelectedItem as EndpointItem)?.Endpoint.Url ?? $"http://127.0.0.1:{_port}";

        string pairUrl = $"{baseUrl.TrimEnd('/')}/pair?token={_currentToken}";
        _txtPairUrl.Text = pairUrl;

        try
        {
            var nextBmp = QrCodeGenerator.RenderBitmap(pairUrl, pixelsPerModule: 6, quietZone: 4);
            var prev = _qrBitmap;
            _qrBitmap = nextBmp;
            prev?.Dispose();
            _qrBox.Invalidate();
        }
        catch (Exception ex)
        {
            _lblTunnelStatus.Text = $"Ошибка QR: {ex.Message}";
            _lblTunnelStatus.ForeColor = DangerColor;
        }
    }

    private void OpenSharedDir()
    {
        string dir = _configStore.GetSnapshot().SharedDirectory;
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo { FileName = dir, UseShellExecute = true });
    }

    private void ChooseSharedDir()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Выберите папку обмена файлами для DeskLink",
            SelectedPath = _configStore.GetSnapshot().SharedDirectory,
            UseDescriptionForTitle = true
        };
        if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            Directory.CreateDirectory(dialog.SelectedPath);
            _configStore.Update(c => c.SharedDirectory = dialog.SelectedPath);
            _txtSharedDir.Text = dialog.SelectedPath;
        }
    }

    private static string FormatPin(string pin) =>
        pin.Length == 6 ? $"{pin[..3]} {pin[3..]}" : pin;

    private static Panel CreateCard(int x, int y, int w, int h)
    {
        var p = new Panel
        {
            Location = new Point(x, y),
            Size = new Size(w, h),
            BackColor = CardColor
        };
        p.Paint += (_, e) =>
        {
            using var pen = new Pen(BorderColor);
            e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
        };
        return p;
    }

    private static Label CreateSectionTitle(string text, int x, int y) => new()
    {
        Text = text,
        ForeColor = MutedColor,
        Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
        AutoSize = true,
        Location = new Point(x, y)
    };

    private static Button CreateButton(string text, int x, int y, int w, int h, Color bg)
    {
        var btn = new Button
        {
            Text = text,
            Location = new Point(x, y),
            Size = new Size(w, h),
            BackColor = bg,
            ForeColor = TextColor,
            FlatStyle = FlatStyle.Flat,
            Font = new Font("Segoe UI", 8.8f, FontStyle.Bold),
            Cursor = Cursors.Hand
        };
        btn.FlatAppearance.BorderColor = BorderColor;
        btn.FlatAppearance.BorderSize = bg == Surface2Color ? 1 : 0;
        return btn;
    }

    private sealed record EndpointItem(NetworkEndpoint Endpoint)
    {
        public override string ToString() => Endpoint.Label;
    }
}
