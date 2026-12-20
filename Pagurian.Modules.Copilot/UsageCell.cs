using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Core.V1Protocol;
using Microsoft.UI.Reactor.Core.V1Protocol.Descriptor;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Pagurian.Sdk;
using Windows.Foundation;
using static Microsoft.UI.Reactor.Factories;

namespace Pagurian.Modules.Copilot;

sealed class UsageCell(CopilotUsageModel model) : ShellFace
{
    public CopilotUsageModel Model { get; } = model;

    public override Element CreateComponent() => View<UsageCellView>();

    public override string? GetTooltip() => "GitHub Copilot Usage";

    protected override Billboard? CreateBillboard() => new UsageBillboard(Model);
}

class UsageCellView : ShellFaceView<UsageCell>
{
    public override Element Render()
    {
        var model = UseCell().Model;
        var (_, setVersion) = UseState(0);
        var tick = UseRef(0);
        var scheme = UseColorScheme();
        UseEffect(() =>
        {
            void Changed() => setVersion(++tick.Current);
            model.Changed += Changed;
            return () => model.Changed -= Changed;
        }, model);
        var state = model.State;
        var category = state.Usage.PremiumInteractions;
        var percent = state.Status == CopilotUsageStatus.Ready && !state.IsLoggingIn &&
            category is { IsUnlimited: false, UsedPercentage: { } value } ? Math.Clamp(value, 0, 100) : (double?)null;
        var highContrast = scheme == ColorScheme.HighContrast;
        var tint = UsageTint.BrushFor(model.Pace.RoundedBalance, Theme.IsDark, highContrast);
        var percentageForeground = highContrast ? tint : Theme.TextBrush;
        var percentageText = percent is not null ? category!.PercentageText : "--";
        Element indicator = model.Schedule.TrayStyle == CopilotUsageTrayStyle.Emoji
            ? new UsageEmojiElement().Set(UsageBalanceEmoji.For(model.Pace.RoundedBalance))
                .AccessibilityHidden()
            : new UsagePulseElement().Set(pulse => pulse.Tint = tint).AccessibilityHidden();
        return Border(FlexColumn(
                Progress(percent ?? 0).Height(3).Margin(0, 0, 0, 2)
                    .Set(bar =>
                    {
                        // Top gauge continues to mean Credits used, never pace.
                        bar.Foreground = UsageTint.BrushFor(6, Theme.IsDark, highContrast);
                        bar.Background = highContrast ? UsageTint.SystemBrush("SystemColorWindowColorBrush")
                            : new SolidColorBrush(Theme.IsDark
                                ? Windows.UI.Color.FromArgb(255, 72, 72, 72)
                                : Windows.UI.Color.FromArgb(255, 214, 214, 214));
                    }),
                indicator,
                TextBlock(percentageText)
                    .FontSize(12).TextAlignment(TextAlignment.Center)
                    .Foreground(percentageForeground))
                .VerticalAlignment(VerticalAlignment.Center))
            .Padding(6, 0, 6, 0)
            .AutomationName($"Credits used {percentageText}. {model.Pace.BalanceText}");
    }
}

internal static class UsageBalanceEmoji
{
    internal static string For(int? roundedBalance)
    {
        if (roundedBalance is not { } balance) return "?";
        return Math.Clamp(balance, -6, 6) switch
        {
            -6 => "😭",
            -5 or -4 => "😢",
            -3 or -2 => "☹️",
            -1 => "😑",
            0 => "😐",
            1 => "😏",
            2 or 3 => "😊",
            4 or 5 => "😄",
            6 => "😆",
            _ => throw new InvalidOperationException("Clamped Copilot usage balance is outside the emoji map."),
        };
    }
}

internal sealed record UsageEmojiElement : Element
{
    internal Action<UsageEmoji>[] Setters { get; init; } = [];
    static UsageEmojiElement() => ControlRegistry.Register<UsageEmojiElement, UsageEmoji>(
        static () => new DescriptorHandler<UsageEmojiElement, UsageEmoji>(
            new ControlDescriptor<UsageEmojiElement, UsageEmoji> { GetSetters = static e => e.Setters }));
    internal UsageEmojiElement Set(string emoji) =>
        this with { Setters = [control => control.Emoji = emoji] };
}

internal sealed class UsageEmoji : Panel
{
    internal const double GlyphFontSize = 16;
    private readonly Microsoft.UI.Xaml.Controls.TextBlock _lineMeasure = new() { Text = "100%", FontSize = 12 };
    private readonly Microsoft.UI.Xaml.Controls.TextBlock _emoji = new()
    {
        FontFamily = new FontFamily("Segoe UI Emoji"),
        FontSize = GlyphFontSize,
        TextAlignment = TextAlignment.Center,
    };

    internal string Emoji { set => _emoji.Text = value; }
    internal Microsoft.UI.Xaml.Controls.TextBlock EmojiText => _emoji;

    public UsageEmoji() => Children.Add(_emoji);

    protected override Size MeasureOverride(Size availableSize)
    {
        _lineMeasure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _emoji.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new Size(Math.Max(32, _lineMeasure.DesiredSize.Width), _lineMeasure.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = _emoji.DesiredSize;
        _emoji.Arrange(new Rect(
            (finalSize.Width - size.Width) / 2,
            (finalSize.Height - size.Height) / 2,
            size.Width,
            size.Height));
        return finalSize;
    }
}

// Native-owned BitmapIcon, not a declarative panel children slot.
internal sealed record UsagePulseElement : Element
{
    internal Action<UsagePulse>[] Setters { get; init; } = [];
    static UsagePulseElement() => ControlRegistry.Register<UsagePulseElement, UsagePulse>(
        static () => new DescriptorHandler<UsagePulseElement, UsagePulse>(
            new ControlDescriptor<UsagePulseElement, UsagePulse> { GetSetters = static e => e.Setters }));
    internal UsagePulseElement Set(Action<UsagePulse> action) => this with { Setters = [action] };
}

// Original asset is 50x50, alpha bounds [5,45) x [12,36). The monochrome
// BitmapIcon retains every antialiased source pixel. Crop the transparent
// padding geometrically, not by replacing the silhouette or modifying the PNG.
internal sealed class UsagePulse : Panel
{
    private readonly BitmapIcon _icon = new()
    {
        UriSource = new Uri(CopilotModule.UsageIconPath),
        ShowAsMonochrome = true,
    };
    private readonly Microsoft.UI.Xaml.Controls.TextBlock _lineMeasure = new() { Text = "100%", FontSize = 12 };
    public UsagePulse() { Children.Add(_icon); }
    internal Brush Tint { set => _icon.Foreground = value; }
    internal bool Compact { get; set; }
    internal Rect VisibleBounds { get; private set; }
    protected override Size MeasureOverride(Size availableSize)
    {
        _lineMeasure.Style = Compact ? (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] : null;
        if (Compact) _lineMeasure.ClearValue(Microsoft.UI.Xaml.Controls.TextBlock.FontSizeProperty);
        else _lineMeasure.FontSize = 12;
        _lineMeasure.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = Compact ? _lineMeasure.DesiredSize.Height : Math.Max(32, _lineMeasure.DesiredSize.Width);
        var height = _lineMeasure.DesiredSize.Height;
        _icon.Measure(new Size(width * 50 / 40, height * 50 / 24));
        return new Size(width, height);
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        var scale = Math.Min(finalSize.Width / 40, finalSize.Height / 24);
        var left = (finalSize.Width - 40 * scale) / 2;
        var top = (finalSize.Height - 24 * scale) / 2;
        _icon.Arrange(new Rect(left - 5 * scale, top - 12 * scale, 50 * scale, 50 * scale));
        Clip = new RectangleGeometry { Rect = new Rect(0, 0, finalSize.Width, finalSize.Height) };
        VisibleBounds = new Rect(left, top, 40 * scale, 24 * scale);
        return finalSize;
    }
}
