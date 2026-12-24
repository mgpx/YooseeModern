using System.Windows;
using YooseeModern.Core;

namespace YooseeModern;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        YooseeAppIdentity.InitializeEnvironment();
        base.OnStartup(e);
        MainWindow = new MainWindow(demo: e.Args.Contains("--demo"));
        MainWindow.Show();
    }
}
