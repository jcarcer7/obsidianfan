using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace ObsidianFan;

public partial class App : System.Windows.Application
{
    public const string ExitRequestEventName = @"Local\ObsidianFanPro_ExitRequest";

    private Mutex? _singleInstanceMutex;
    private bool _ownsMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Graceful shutdown signal for installer / uninstaller: tells the running instance
        // to restore hardware fans to Automatic and exit cleanly without MessageBox or hard kill.
        if (e.Args.Any(a => a.Equals("--shutdown", StringComparison.OrdinalIgnoreCase) ||
                            a.Equals("/shutdown", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var evt = EventWaitHandle.OpenExisting(ExitRequestEventName);
                evt.Set();
            }
            catch
            {
                // No running instance listening
            }
            Shutdown(0);
            return;
        }

        bool createdNew;
        try
        {
            _singleInstanceMutex = new Mutex(true, @"Global\ObsidianFanPro_SingleInstance", out createdNew);
        }
        catch (UnauthorizedAccessException)
        {
            // Another elevated instance owns the Global mutex -> treat as already running
            createdNew = false;
        }

        _ownsMutex = createdNew;
        if (!createdNew)
        {
            System.Windows.MessageBox.Show(
                "ObsidianFan Pro ya se encuentra abierto en segundo plano.\n\nRevisa el icono de temperatura junto al reloj en la barra de tareas.",
                "ObsidianFan Pro activo",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += App_DispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;

        base.OnStartup(e);
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (MainWindow is MainWindow mw)
            mw.SafeEmergencyHardwareRestore();
    }

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        try
        {
            if (MainWindow is MainWindow mw)
                mw.SafeEmergencyHardwareRestore();
        }
        catch { }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsMutex)
        {
            try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
            _ownsMutex = false;
        }
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
