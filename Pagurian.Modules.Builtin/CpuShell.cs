using Pagurian.Sdk;

namespace Pagurian.Modules.Builtin;

[Shell(
    DisplayName = "CPU Load",
    PreviewIcon = "Assets/cpu.png",
    ConfigurationView = typeof(CpuConfiguration))]
public sealed class CpuShell : Shell
{
    public override void Startup()
    {
        BuiltinModule.Instance.ShellStarted();
        AddCell(new CpuMetricsCell());
    }

    public override void OnSettingsChanged() => SystemMetricsTracker.NotifyChanged();

    public override void Shutdown() => BuiltinModule.Instance.ShellStopped();
}
