using Pagurian.Sdk;

namespace Pagurian.Modules.Builtin;

[Shell(
    DisplayName = "Memory Load",
    PreviewIcon = "Assets/mem.png",
    ConfigurationView = typeof(MemConfiguration))]
public sealed class MemShell : Shell
{
    public override void Startup()
    {
        BuiltinModule.Instance.ShellStarted();
        AddCell(new MemMetricsCell());
    }

    public override void OnSettingsChanged() => SystemMetricsTracker.NotifyChanged();

    public override void Shutdown() => BuiltinModule.Instance.ShellStopped();
}
