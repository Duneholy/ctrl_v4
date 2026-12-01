using System.IO;
using System.IO.Pipes;
using System.Windows;

namespace CtrlWheel;

/// <summary>
/// CtrlWheel: hold Ctrl+V a moment longer and a wheel of ways to paste blooms around the mouse (as a
/// table, plain, as a list, or one of the last 10 copies); aim at one and let go of V. A quick Ctrl+V
/// pastes exactly as before. A tray app; a second launch (or CtrlWheel.exe --quit / --reload) talks to the
/// running copy over the "CtrlWheel" pipe, which only this Windows user can reach.
/// </summary>
internal static class Program
{
    public const string PipeName = "CtrlWheel";

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--export-icon")
        {
            AppIcon.Export(args[1]);
            return;
        }
        if (args.Length == 1 && args[0] is "--quit" or "--reload")
        {
            Send(args[0][2..]);
            return;
        }

        using var single = new Mutex(true, @"Local\CtrlWheel.SingleInstance", out bool first);
        if (!first)
        {
            // Already running: say so (people double-click again when nothing seems to happen).
            Send("hello");
            return;
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) => { Log.Write($"error: {e.Exception}"); e.Handled = true; };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"crash: {e.ExceptionObject}");
        PasteApp? paste = null;
        app.Startup += (_, _) => paste = new PasteApp(app, atStartup: args.Contains("--startup"));
        app.Exit += (_, _) => paste?.Dispose();
        app.Run();
    }

    static void Send(string command)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(1000);
            using var w = new StreamWriter(pipe);
            w.Write(command + "\n");
        }
        catch { /* not running */ }
    }
}
