// Phoenix VPN for Windows — main window (Phoenix-like, minimal).
// Connect/Disconnect, status, current endpoint. First run imports the
// user's existing PC .conf (wgcf) — private key never leaves this PC.

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using Microsoft.Win32;
using PhoenixVpnWindows.Core;

namespace PhoenixVpnWindows;

public partial class MainWindow : Window
{
    private readonly VpnController _vpn = new();
    private UpdateInfo? _update;
    private readonly System.Windows.Threading.DispatcherTimer _transferTimer;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private bool _allowClose; // only the tray Exit handler sets this true

    public MainWindow()
    {
        InitializeComponent();
        _vpn.Changed += UpdateUi;
        UpdateUi();
        if (!_vpn.HasIdentity)
        {
            StatusText.Text = "Tap Connect — a fresh config is fetched automatically";
        }
        _ = CheckForUpdateAsync();

        // Transfer counter: live 1s refresh while connected (no-ops otherwise).
        _transferTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _transferTimer.Tick += TransferTimer_Tick;
        _transferTimer.Start();

        // System tray icon: PGuard lives in the tray. × only hides the
        // window; only tray → Exit quits the app.
        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Text = "PGuard",
            Visible = true,
        };
        var iconStream = System.Windows.Application.GetResourceStream(new Uri("pguard.ico", UriKind.Relative));
        if (iconStream is not null)
            _trayIcon.Icon = new System.Drawing.Icon(iconStream.Stream);
        var menu = new System.Windows.Forms.ContextMenuStrip();
        var exitItem = new System.Windows.Forms.ToolStripMenuItem("Exit");
        exitItem.Click += TrayExit_Click;
        menu.Items.Add(exitItem);
        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.Click += TrayIcon_Click;
        _trayIcon.DoubleClick += TrayIcon_Click;
        Closing += MainWindow_Closing;
    }

    /// <summary>Check GitHub for a newer app release (like Phoenix VPN's updater).</summary>
    private async Task CheckForUpdateAsync()
    {
        try
        {
            var current = Assembly.GetExecutingAssembly()
                .GetName().Version?.ToString(3) ?? "1.0.0";
            _update = await UpdateChecker.CheckAsync(current).ConfigureAwait(false);
            if (_update is not null)
            {
                Dispatcher.Invoke(() =>
                {
                    UpdateText.Text = $"Update available: v{_update.Version} — tap to download";
                });
            }
        }
        catch { /* update check is best-effort; never blocks the app */ }
    }

    private void UpdateText_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_update is not null)
        {
            Process.Start(new ProcessStartInfo(_update.DownloadUrl) { UseShellExecute = true });
        }
    }

    private void UpdateUi()
    {
        Dispatcher.Invoke(() =>
        {
            StatusText.Text = _vpn.Status == VpnStatus.Disconnected ? "" : _vpn.StatusMessage;
            EndpointText.Text = _vpn.CurrentEndpoint is null
                ? ""
                : $"Endpoint: {_vpn.CurrentEndpoint}";
            ConnectButton.Content = _vpn.Status switch
            {
                VpnStatus.Connected => "Disconnect",
                VpnStatus.Probing or VpnStatus.Connecting => "Connecting…",
                _ => "Connect",
            };
            ConnectButton.IsEnabled = _vpn.Status is not (VpnStatus.Probing or VpnStatus.Connecting);
            RefreshButton.IsEnabled = _vpn.Status == VpnStatus.Connected;
        });
    }

    private void TransferTimer_Tick(object? sender, EventArgs e)
    {
        if (_vpn.Status != VpnStatus.Connected)
        {
            TransferText.Text = "";
            return;
        }
        var t = _vpn.GetTransferBytes();
        TransferText.Text = t is null
            ? ""
            : $"Transfer: Received {FormatBytes(t.Value.RxBytes)} · Sent {FormatBytes(t.Value.TxBytes)}";
    }

    private static string FormatBytes(ulong bytes)
    {
        const double KB = 1024.0;
        const double MB = KB * 1024.0;
        const double GB = MB * 1024.0;
        return bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => $"{bytes / KB:F1} KB",
            < 1024 * 1024 * 1024 => $"{bytes / MB:F1} MB",
            _ => $"{bytes / GB:F1} GB",
        };
    }

    /// <summary>Tray icon click/double-click: restore the hidden window.</summary>
    private void TrayIcon_Click(object? sender, EventArgs e)
    {
        Show();
        ShowInTaskbar = true;
        WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>Tray → Exit: the only way to quit the app.</summary>
    private async void TrayExit_Click(object? sender, EventArgs e)
    {
        _allowClose = true;
        if (_vpn.Status == VpnStatus.Connected)
            await _vpn.DisconnectAsync();
        Close();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_allowClose)
        {
            // × only hides the window; the app keeps running in the tray
            // (VPN stays connected if connected).
            e.Cancel = true;
            Hide();
            ShowInTaskbar = false;
            return;
        }
        // Actually quitting (tray → Exit): remove the tray icon.
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
    }

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_vpn.Status == VpnStatus.Connected)
        {
            await _vpn.DisconnectAsync();
            return;
        }
        // No .conf yet: Connect auto-fetches a fresh one from pguard.val.run.
        // (Import .conf is for using your existing wgcf config instead.)
        await _vpn.ConnectAsync();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await _vpn.DisconnectAsync();
        await _vpn.ConnectAsync();
    }

    private void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Import your WireGuard .conf",
            Filter = "WireGuard config (*.conf)|*.conf|All files (*.*)|*.*",
        };
        if (dlg.ShowDialog() != true)
            return;
        try
        {
            var text = File.ReadAllText(dlg.FileName);
            if (_vpn.ImportConf(text))
            {
                StatusText.Text = "Imported — tap Connect";
            }
            else
            {
                System.Windows.MessageBox.Show("Could not parse that .conf (needs [Interface] PrivateKey + Address and [Peer] PublicKey).",
                    "PGuard", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"Import failed: {ex.Message}",
                "PGuard", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
