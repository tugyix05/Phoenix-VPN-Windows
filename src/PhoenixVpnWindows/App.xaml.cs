// Phoenix VPN for Windows — application entry.
// Handles the "/service <configfile> <ui-pid>" mode (the tunnel runs as a
// Windows service; this same exe is the service binary — see Tunnel.Service).

using System.Diagnostics;
using System.Windows;
using Tunnel;

namespace PhoenixVpnWindows;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // Service mode: this process IS the tunnel service.
        // args: /service "<configfile>" <ui-pid>
        if (e.Args.Length == 3 && e.Args[0] == "/service")
        {
            var t = new Thread(() =>
            {
                try
                {
                    var current = Process.GetCurrentProcess();
                    var ui = Process.GetProcessById(int.Parse(e.Args[2]));
                    if (ui.MainModule?.FileName != current.MainModule?.FileName)
                        return;
                    ui.WaitForExit();
                    Service.Remove(e.Args[1], false);
                }
                catch { /* UI already gone */ }
            });
            t.Start();
            Service.Run(e.Args[1]);
            t.Interrupt();
            Shutdown();
            return;
        }

        base.OnStartup(e);
    }
}
