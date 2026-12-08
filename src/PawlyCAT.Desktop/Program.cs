using Avalonia;
using PawlyCAT.Cli;

namespace PawlyCAT.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "--cli", StringComparison.OrdinalIgnoreCase))
        {
            var cliArgs = args[1..];
            Environment.ExitCode = CliApplication.RunAsync(cliArgs, Console.Out, Console.Error)
                .GetAwaiter()
                .GetResult();
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
