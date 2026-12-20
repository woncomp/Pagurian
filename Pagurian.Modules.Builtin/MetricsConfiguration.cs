using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Pagurian.Sdk;
using ReactorTheme = Microsoft.UI.Reactor.Core.Theme;
using static Microsoft.UI.Reactor.Factories;

namespace Pagurian.Modules.Builtin;

abstract class MetricsConfiguration : ShellConfiguration
{
    protected abstract string MetricName { get; }
    protected abstract int DefaultTopProcesses { get; }

    public override Element Render()
    {
        var count = MetricsSettings.TopProcesses(Settings, DefaultTopProcesses);
        return FlexColumn(
            Body($"Choose how many processes the {MetricName} billboard displays.")
                .TextWrapping(Microsoft.UI.Xaml.TextWrapping.WrapWholeWords)
                .Foreground(ReactorTheme.SecondaryText),
            NumberBox(
                    count,
                    value =>
                    {
                        if (!double.IsFinite(value))
                            return;
                        SetSettings(MetricsSettings.Write(
                            (int)Math.Round(value, MidpointRounding.AwayFromZero)));
                    },
                    header: "Number of top processes")
                .AutomationName($"{MetricName} top process count")
                .Range(
                    MetricsSettings.MinTopProcesses,
                    MetricsSettings.MaxTopProcesses)
                .SpinButtons()
                .MinWidth(220)
                .HorizontalAlignment(Microsoft.UI.Xaml.HorizontalAlignment.Left)
                .Margin(0, 8, 0, 0));
    }
}

class CpuConfiguration : MetricsConfiguration
{
    protected override string MetricName => "CPU";
    protected override int DefaultTopProcesses => MetricsSettings.DefaultCpuTopProcesses;
}

class MemConfiguration : MetricsConfiguration
{
    protected override string MetricName => "memory";
    protected override int DefaultTopProcesses => MetricsSettings.DefaultMemoryTopProcesses;
}
