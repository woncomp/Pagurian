using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Pagurian.Sdk;
using Windows.Foundation;
using Windows.UI.ViewManagement;

namespace Pagurian;

// Polling owns timing and targeting; WinUI owns the popup, template and placement.
internal sealed class CellTooltipController
{
    private const int DwellTicks = 8;
    private readonly AccessibilitySettings _accessibility = new();
    internal ToolTip Tip { get; private set; } = CreateTip();

    private static ToolTip CreateTip() => new()
    {
        Placement = PlacementMode.Top,
        MaxWidth = 320,
        IsHitTestVisible = false,
    };
    private ShellFace? _cell;
    private FrameworkElement? _wrapper, _target;
    private int _ticks;
    private bool _failed;

    internal static Point? CursorInRoot(nint hwnd, FrameworkElement wrapper, TaskbarInterop.POINT cursor)
    {
        if (wrapper.XamlRoot is not { RasterizationScale: > 0 } root ||
            !ScreenToClient(hwnd, ref cursor))
            return null;
        return new Point(cursor.X / root.RasterizationScale, cursor.Y / root.RasterizationScale);
    }

    internal static (FrameworkElement Target, string Text)? Resolve(
        ShellFace cell, FrameworkElement wrapper, Point cursorInRoot)
    {
        (FrameworkElement Target, string Text)? region = null;
        foreach (var hit in VisualTreeHelper.FindElementsInHostCoordinates(cursorInRoot, wrapper, true))
            if (hit is FrameworkElement element && CellTooltip.GetText(element) is { Length: > 0 } text)
            {
                // The hit list can include a container before its descendants.
                // A nested tag overrides it; unrelated hits keep their z-order.
                if (region == null || IsDescendant(element, region.Value.Target))
                    region = (element, text);
            }
        if (region != null) return region;
            // A transparent cell wrapper has no native hit in its empty padding.
            if (CellTooltip.GetText(wrapper) is { Length: > 0 } wholeRegion)
                return (wrapper, wholeRegion);
        return cell.GetTooltip() is { Length: > 0 } fallback ? (wrapper, fallback) : null;
    }

    private static bool IsDescendant(DependencyObject element, DependencyObject ancestor)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent != null;
            parent = VisualTreeHelper.GetParent(parent))
            if (ReferenceEquals(parent, ancestor)) return true;
        return false;
    }

    internal void Update(ShellFace? cell, FrameworkElement? wrapper, Point cursorInRoot,
        bool dark, bool suppressed, Action<Exception> onError)
    {
        if (suppressed || cell == null || wrapper is not { IsLoaded: true, XamlRoot: not null })
        {
            Hide();
            return;
        }
        bool wasShown = _target != null;
        if (!ReferenceEquals(cell, _cell) || !ReferenceEquals(wrapper, _wrapper))
        {
            _cell = cell;
            _wrapper = wrapper;
            _ticks = 0;
            _failed = false;
        }
        if (_failed || (!wasShown && ++_ticks < DwellTicks)) return;
        try
        {
            var resolved = Resolve(cell, wrapper, cursorInRoot);
            if (resolved is not { } region)
            {
                ClosePopup();
                _ticks = 0;
                return;
            }
            if (!ReferenceEquals(region.Target, _target))
            {
                ClosePopup();
                _target = region.Target;
                Tip.XamlRoot = region.Target.XamlRoot;
                Tip.PlacementTarget = region.Target;
                // Register only while open, so idle regions have no native dwell timer.
                ToolTipService.SetToolTip(region.Target, Tip);
            }
            Tip.RequestedTheme = _accessibility.HighContrast ? ElementTheme.Default
                : dark ? ElementTheme.Dark : ElementTheme.Light;
            if (!Equals(Tip.Content, region.Text)) Tip.Content = region.Text;
            Tip.IsOpen = true;
        }
        catch (Exception ex)
        {
            ClosePopup();
            _failed = true;
            onError(ex);
        }
    }

    internal void Hide()
    {
        ClosePopup();
        _cell = null;
        _wrapper = null;
        _ticks = 0;
        _failed = false;
    }

    private void ClosePopup()
    {
        if (_target == null) return;
        Tip.IsOpen = false;
        ToolTipService.SetToolTip(_target, null);
        Tip.PlacementTarget = null;
        // WinUI does not permit changing a control's XamlRoot after assignment.
        // Drop the closed instance so retargeting to overflow/another surface is safe.
        Tip = CreateTip();
        _target = null;
    }

    [DllImport("user32.dll")]
    private static extern bool ScreenToClient(nint hwnd, ref TaskbarInterop.POINT point);
}
