namespace ClipInstant;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args) => Bootstrap.AppHost.Run(args);
}
