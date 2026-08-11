using System.Configuration;
using System.Data;
using System.Windows;
using ProxyClient.Core;

namespace ProxyClient.App;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var probe = new WindowsDesktopRuntimeProbe();
        var runtimeCheck = probe.ValidateLocalPort("127.0.0.1", 3128);

        if (!runtimeCheck.CanBindLocalPort && runtimeCheck.RequiresElevationForPort)
        {
            MessageBox.Show(
                "This desktop app needs elevated permissions to bind the requested privileged local port. " +
                "Use a non-privileged port or run the app with admin rights.",
                "Windows runtime check",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}

