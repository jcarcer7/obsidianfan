using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace ObsidianFan;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        bool createdNew;
        _singleInstanceMutex = new Mutex(true, @"Global\ObsidianFanPro_SingleInstance", out createdNew);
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
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
