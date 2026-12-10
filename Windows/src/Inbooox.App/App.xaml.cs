using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace Inbooox.App;

public partial class App : Application
{
    public static AppModel Model { get; private set; } = null!;

    public App()
    {
        // Tema Fluent di Windows 11, chiaro o scuro come il sistema.
        ThemeMode = ThemeMode.System;
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { Log.Write(e.Exception); e.SetObserved(); };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            Model = new AppModel();
            Theme.Apply(Model.Settings.AccentHex);
            // Doppio clic su un file .eml: si apre solo il messaggio, senza la finestra principale.
            var files = e.Args.Where(a => a.EndsWith(".eml", StringComparison.OrdinalIgnoreCase) && File.Exists(a)).ToList();
            if (files.Count > 0)
            {
                foreach (var f in files) new EmlWindow(f).Show();
                return;
            }
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
            Model.Start();
        }
        catch (Exception ex)
        {
            Log.Write(ex);
            MessageBox.Show($"Inbooox non è riuscito ad avviarsi:\n\n{ex.Message}\n\nDettagli in {Log.FilePath}", "Inbooox",
                            MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Write(e.Exception);
        e.Handled = true;
        Model?.Say("Si è verificato un errore: " + e.Exception.Message, error: true);
    }
}

/// <summary>Registro degli errori in %LOCALAPPDATA%\Inbooox\errori.log, da inviare in caso di problemi.</summary>
public static class Log
{
    public static string FilePath => Path.Combine(Paths.Local, "errori.log");

    public static void Write(Exception? e)
    {
        if (e is null) return;
        try { File.AppendAllText(FilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {e}\r\n\r\n"); } catch { }
    }
}
