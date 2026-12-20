using System.Runtime.CompilerServices;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using XamlRadioButton = Microsoft.UI.Xaml.Controls.RadioButton;
using XamlText = Microsoft.UI.Xaml.Controls.TextBlock;
using static Microsoft.UI.Reactor.Factories;

namespace Pagurian.Modules.Copilot;

internal static class UsageTrayStylePicker
{
    private static readonly ConditionalWeakTable<XamlRadioButton, UsageTrayPulsePreview> PulsePreviews = new();
    private static readonly ConditionalWeakTable<XamlRadioButton, UsageTrayEmojiPreview> EmojiPreviews = new();

    internal static Element Render(
        string instanceId,
        CopilotUsageTrayStyle selected,
        Action<CopilotUsageTrayStyle> onSelect,
        bool dark,
        bool highContrast)
    {
        var groupName = $"UsageTrayStyle-{instanceId}";
        return VStack(8,
                BodyStrong("Tray indicator").HeadingLevel(AutomationHeadingLevel.Level2),
                RadioButton(
                        "",
                        isChecked: selected == CopilotUsageTrayStyle.Pulse,
                        onIsCheckedChanged: isChecked =>
                        {
                            if (isChecked) onSelect(CopilotUsageTrayStyle.Pulse);
                        },
                        groupName: groupName)
                    .HorizontalAlignment(HorizontalAlignment.Stretch)
                    .Set(button =>
                    {
                        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                        var preview = PulsePreviews.GetValue(button, _ => new UsageTrayPulsePreview());
                        preview.Update(dark, highContrast);
                        button.Content = preview;
                    })
                    .AutomationId("UsageTrayStylePulse")
                    .AutomationName("Tinted pulse icon (-6 to +6)"),
                RadioButton(
                        "",
                        isChecked: selected == CopilotUsageTrayStyle.Emoji,
                        onIsCheckedChanged: isChecked =>
                        {
                            if (isChecked) onSelect(CopilotUsageTrayStyle.Emoji);
                        },
                        groupName: groupName)
                    .HorizontalAlignment(HorizontalAlignment.Stretch)
                    .Set(button =>
                    {
                        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                        var preview = EmojiPreviews.GetValue(button, _ => new UsageTrayEmojiPreview());
                        button.Content = preview;
                    })
                    .AutomationId("UsageTrayStyleEmoji")
                    .AutomationName("Emoji (-6 to +6)"))
            .AutomationId("UsageTrayStyleSection");
    }
}

// Shrink only when the available width is narrower than the 13-level row so
// the preview always stays on a single line without wrapping or clipping.
internal abstract class UsageTrayStylePreview : Panel
{
    protected const double SlotWidth = 24;
    private readonly StackPanel _row = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 4,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly Viewbox _viewbox;

    protected UsageTrayStylePreview()
    {
        _viewbox = new Viewbox
        {
            Child = _row,
            Stretch = Stretch.Uniform,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Children.Add(_viewbox);
    }

    protected StackPanel Row => _row;

    protected override Size MeasureOverride(Size availableSize)
    {
        _row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var natural = _row.DesiredSize;
        var maxWidth = double.IsInfinity(availableSize.Width) ? natural.Width : availableSize.Width;
        var scale = natural.Width > 0 ? Math.Min(1, maxWidth / natural.Width) : 1;
        var scaled = new Size(natural.Width * scale, natural.Height * scale);
        _viewbox.Measure(scaled);
        return new Size(
            double.IsInfinity(availableSize.Width) ? scaled.Width : Math.Max(scaled.Width, availableSize.Width),
            scaled.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = Math.Min(finalSize.Width, _viewbox.DesiredSize.Width);
        var height = Math.Min(finalSize.Height, _viewbox.DesiredSize.Height);
        var top = Math.Max(0, (finalSize.Height - height) / 2);
        _viewbox.Arrange(new Rect(0, top, width, height));
        return finalSize;
    }
}

internal sealed class UsageTrayPulsePreview : UsageTrayStylePreview
{
    private readonly List<(UsagePulse Pulse, int Balance)> _items = [];

    internal UsageTrayPulsePreview()
    {
        for (int balance = -6; balance <= 6; balance++)
        {
            var pulse = new UsagePulse
            {
                Compact = true,
                Width = SlotWidth,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAccessibilityView(pulse, AccessibilityView.Raw);
            Row.Children.Add(pulse);
            _items.Add((pulse, balance));
        }
    }

    internal IReadOnlyList<(UsagePulse Pulse, int Balance)> Items => _items;

    internal void Update(bool dark, bool highContrast)
    {
        foreach (var (pulse, balance) in _items)
            pulse.Tint = UsageTint.BrushFor(balance, dark, highContrast);
    }
}

internal sealed class UsageTrayEmojiPreview : UsageTrayStylePreview
{
    private readonly List<(XamlText Text, int Balance)> _items = [];

    internal UsageTrayEmojiPreview()
    {
        var font = new FontFamily("Segoe UI Emoji");
        for (int balance = -6; balance <= 6; balance++)
        {
            var text = new XamlText
            {
                Text = UsageBalanceEmoji.For(balance),
                FontFamily = font,
                FontSize = UsageEmoji.GlyphFontSize,
                Width = SlotWidth,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetAccessibilityView(text, AccessibilityView.Raw);
            Row.Children.Add(text);
            _items.Add((text, balance));
        }
    }

    internal IReadOnlyList<(XamlText Text, int Balance)> Items => _items;
}
