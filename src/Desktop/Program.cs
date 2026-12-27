namespace LowerPING;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            return args[0] switch
            {
                "--worker" => Worker.RunAsync(args).GetAwaiter().GetResult(),
                "--service" when args.Length == 1 => Service(),
                "--recover" when args.Length == 1 => Worker.EmergencyAsync(uninstall: false).GetAwaiter().GetResult(),
                "--restore-uninstall" when args.Length == 1 => Worker.EmergencyAsync(uninstall: true).GetAwaiter().GetResult(),
                "--ui-smoke" when args.Length == 1 => Window(["--smoke"]),
                "--demo" or "--smoke" or "--shots" or "--tools" => Window(args),
                _ => 2
            };
        }
        return Window(args);
    }

    private static int Service() { Worker.RunService(); return 0; }

    private static int Window(string[] args) =>
        App.BetaHost.Run(args, Worker.Installed, Worker.CreateTweakEngine, Worker.LaunchAsync);
}
