using Pagurian.Sdk;

namespace Pagurian.Modules.Metrics;

[Shell(
    DisplayName = "CPU Load",
    PreviewIcon = "Assets/cpu.png",
    ConfigurationView = typeof(CpuConfiguration))]
public sealed class CpuShell : Shell
{
    public override void Startup()
    {
        MetricsModule.Instance.ShellStarted();
        AddCell(new CpuMetricsCell());
    }

    public override void OnSettingsChanged() => SystemMetricsTracker.NotifyChanged();

    public override void Shutdown() => MetricsModule.Instance.ShellStopped();
}
