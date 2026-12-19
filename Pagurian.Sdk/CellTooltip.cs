using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;

namespace Pagurian.Sdk;

/// <summary>Region text for the host-managed tray tooltip, not ToolTipService.</summary>
public static class CellTooltip
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(CellTooltip), new PropertyMetadata(null));

    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);

    public static void SetText(DependencyObject element, string? text)
    {
        if (string.IsNullOrEmpty(text)) element.ClearValue(TextProperty);
        else element.SetValue(TextProperty, text);
    }
}

public static class CellTooltipExtensions
{
    public static TextBlockElement CellTooltip(this TextBlockElement element, string? text) =>
        element.Set(control => Sdk.CellTooltip.SetText(control, text))
            .OnUnmountAdd(control => control.ClearValue(Sdk.CellTooltip.TextProperty));

    public static BorderElement CellTooltip(this BorderElement element, string? text) =>
        element.Set(control => Sdk.CellTooltip.SetText(control, text))
            .OnUnmountAdd(control => control.ClearValue(Sdk.CellTooltip.TextProperty));
}
