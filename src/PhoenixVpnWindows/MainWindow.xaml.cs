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
            StatusText.Text = _vpn.StatusMessage;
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
        var dlg = new OpenFileDialog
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
                MessageBox.Show("Could not parse that .conf (needs [Interface] PrivateKey + Address and [Peer] PublicKey).",
                    "Phoenix VPN", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Import failed: {ex.Message}",
                "Phoenix VPN", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
