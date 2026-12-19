using Pagurian;
using Pagurian.Sdk;
using Microsoft.UI.Reactor;

// Bridge mode: "Pagurian.exe post {shell_id} <cmd> [args...]" delivers a
// message to a shell of the running app over a named pipe, then exits —
// never starts WinUI and always exits 0 (callers like the Copilot preToolUse
// hook are fail-closed).
if (args is ["post", .. var postArgs])
{
    PostBridge.Run(postArgs);
    return;
}

SingleInstanceGuard? instanceGuard;
var guardFailed = false;
try
{
    instanceGuard = SingleInstanceGuard.TryAcquire(
        SingleInstanceGuard.InstanceName,
        TimeSpan.FromSeconds(3));
}
catch (Exception ex)
{
    PagurianLog.HostError("single-instance guard failed; continuing startup", ex);
    instanceGuard = null;
    guardFailed = true;
}

if (instanceGuard is null && !guardFailed)
{
    PagurianLog.Host("duplicate launch; exiting");
    MessageBoxes.Show("Pagurian is already running.", "Pagurian");
    return;
}

using var keepInstanceGuard = instanceGuard;

ReactorApp.Run(_ =>
{
    ReactorApp.ShutdownPolicy = ShutdownPolicy.Explicit;

    PagurianLog.Initialize();
    CrashDiagnostics.Initialize();

    // Last-resort crash logging: XAML fail-fasts normally leave no trace in
    // the console or WER, so log before the process goes down.
    AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        PagurianLog.Host($"FATAL unhandled exception: {e.ExceptionObject}");
    Microsoft.UI.Xaml.Application.Current?.UnhandledException += (_, e) =>
        PagurianLog.Host($"FATAL XAML unhandled exception: {e.Exception}");

    ModuleLoader.LoadAll();
    TrayManager.LoadFromConfig(TrayConfig.Load());
    ShellMessageServer.Start();

    var tray = ReactorApp.OpenTrayIcon(new TrayIconSpec(
        Icon: WindowIcon.FromPath(AppAssets.ApplicationIconPath),
        Tooltip: "Pagurian",
        Key: WindowKey.Of("pagurian-tray"),
        IsVisible: true));

    TraySurfaceController.Start();

    tray.DoubleClick += (_, _) => SettingsWindow.OpenOrActivate(SettingsPage.Shells);

    tray.RightClick += (_, _) =>
    {
        var cmd = TaskbarInterop.ShowTrayMenu(TraySurfaceController.TrayWindowHwnd());
        if (cmd == TaskbarInterop.EditShellsCommandId)
        {
            SettingsWindow.OpenOrActivate(SettingsPage.Shells);
            return;
        }
        if (cmd == TaskbarInterop.SettingsCommandId)
        {
            SettingsWindow.OpenOrActivate(SettingsPage.General);
            return;
        }
        if (cmd != TaskbarInterop.QuitCommandId)
            return;

        // ReactorApp.Exit(0) only calls WinUI's Application.Exit(), which closes
        // the windows but leaves this process running, so finish the job once
        // the WinUI unwind has been kicked off.
        TraySurfaceController.Stop();
        ShellMessageServer.Stop();
        SettingsWindow.CloseIfOpen();
        TrayManager.ShutdownAll();
        ModuleLoader.ShutdownAll();
        tray.Close();
        ReactorApp.Exit(0);
        ShellNavigationDiagnostics.CompleteAllForExit();
        PagurianLog.FlushNavigationOnExit();
        Environment.Exit(0);
    };
});
