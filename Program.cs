using Avalonia;
using Avalonia.Media;
using CLEAN_Util.Helpers;
using System;
using System.Threading.Tasks;

namespace CLEAN_Util;

class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static async Task Main(string[] args)
    {
        bool hasDisplay = Environment.GetEnvironmentVariable("DISPLAY") != null ||
                          Environment.GetEnvironmentVariable("WAYLAND_DISPLAY") != null;
        bool isTerminal = !Console.IsInputRedirected && !Console.IsOutputRedirected;

        // CLI explícita (cualquier argumento) o ejecución sin entorno gráfico.
        if (args.Length > 0 || (!hasDisplay && isTerminal))
        {
            await CliApp.RunAsync(args);
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            // Fija la fuente Inter incluida para no depender de fontconfig.
            .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
            .LogToTrace();
}
