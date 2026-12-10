using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using CLEAN_Util.Helpers;
using CLEAN_Util.Views;

namespace CLEAN_Util;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Without sudo privileges CLEAN-Util cannot run system cleanup
            // modules, so warn before asking for a password that would never work.
            if (!SudoEnvironment.CurrentUserHasSudo())
            {
                desktop.ShutdownMode = ShutdownMode.OnLastWindowClose;
                desktop.MainWindow = new SudoRequiredWindow(() => new MainWindow().Show());
            }
            else
            {
                desktop.MainWindow = new MainWindow();
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
