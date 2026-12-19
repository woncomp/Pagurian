using System.Collections.Immutable;
using Microsoft.UI.Reactor.Input;
using Pagurian.Sdk;

namespace Pagurian;

internal sealed record TrayCellLayout(string Key, double WidthDip, TaskbarInterop.RECT BoundsPx);
internal sealed record TrayLayoutSnapshot(long Version, ImmutableArray<TrayCellLayout> Cells,
    double WidthDip, double Scale, double WindowScale, TaskbarInterop.RECT BoundsPx,
    TaskbarInterop.RECT? OverflowArrowBoundsPx, TrayPresentationPlan Plan);

// References belong to one window, not to a global polling feedback loop.
internal sealed class TaskbarTrayLayout
{
    private readonly Dictionary<string, ElementRef> _refs = new();
    private readonly TrayPresentationPlanner _presentation;
    private readonly Dictionary<(string Key, bool Simple), int> _modeAttempts = new();
    private ShellCell[] _cells = [];
    private bool? _overflow;
    private bool _presentationRendered;

    internal TaskbarTrayLayout()
    {
        _presentation = new(TaskbarTrayWindow.OverflowArrowWidthDip);
    }
    internal int MountCount { get; private set; }
    internal int UnmountCount { get; private set; }
    internal event Action<string>? Diagnostic;
    internal event Action? PresentationChanged;
    internal bool Overflow => _overflow == true;
    internal ImmutableArray<string> MainKeys { get; private set; } = [];
    internal TrayPresentationPlan? PendingPlan { get; private set; }
    internal void PresentationRendered() => _presentationRendered = true;
    internal void Mounted(string key)
    {
        MountCount++;
        TaskbarTrayWindow.BrushMounted(key);
        Diagnostic?.Invoke($"mount key={key}");
    }
    internal void Unmounted(string key)
    {
        UnmountCount++;
        TaskbarTrayWindow.BrushUnmounted(key);
        Diagnostic?.Invoke($"unmount key={key}");
    }
    internal void SetCells(ShellCell[] cells)
    {
        _cells = cells;
        var keys = cells.Select(c => c.Key).ToHashSet();
        foreach (var key in _refs.Keys.Where(k => !keys.Contains(k)).ToArray()) _refs.Remove(key);
        foreach (var attempt in _modeAttempts.Keys.Where(k => !keys.Contains(k.Key)).ToArray())
            _modeAttempts.Remove(attempt);
    }
    internal ElementRef RefFor(string key)
    {
        if (!_refs.TryGetValue(key, out var reference)) _refs[key] = reference = new();
        return reference;
    }
    internal Microsoft.UI.Xaml.FrameworkElement? ElementFor(string key) =>
        _refs.TryGetValue(key, out var reference) ? reference.Current : null;
    internal void ApplyRequests(TrayPresentationPlan plan)
    {
        foreach (var request in plan.Requests)
        {
            var cell = _cells.FirstOrDefault(candidate => candidate.Key == request.Key);
            if (cell is not IShellCellSimpleMode mode) continue;
            // A stale plan can predate a cell status change. Never push Simple
            // into a cell that has become ineligible; the next measurement asks
            // it back to Normal instead of marking the mode broken.
            if (request.Simple && cell is IShellCellSimpleModePolicy policy &&
                !policy.CanUseSimpleMode)
                continue;
            var attemptKey = (request.Key, request.Simple);
            try
            {
                if (mode.IsSimpleMode == request.Simple)
                {
                    _modeAttempts.Remove(attemptKey);
                    continue;
                }
                mode.SetSimpleMode(request.Simple);
                if (mode.IsSimpleMode != request.Simple)
                {
                    var attempts = _modeAttempts.GetValueOrDefault(attemptKey) + 1;
                    _modeAttempts[attemptKey] = attempts;
                    if (attempts >= 4)
                    {
                        if (request.Simple) _presentation.MarkSimpleUnsupported(request.Key);
                        else _presentation.MarkModeStuck(request.Key);
                        _modeAttempts.Remove(attemptKey);
                        Diagnostic?.Invoke($"simple-mode request stalled key={request.Key} simple={request.Simple}");
                    }
                }
                else _modeAttempts.Remove(attemptKey);
            }
            catch (Exception ex)
            {
                _presentation.MarkSimpleUnsupported(request.Key);
                _modeAttempts.Remove(attemptKey);
                Diagnostic?.Invoke($"simple-mode request failed key={request.Key}: {ex.Message}");
            }
        }
    }
    internal TrayLayoutSnapshot? Measure(long version, TaskbarTrayPlacement.Surface surface, double windowScale)
    {
        var widths = new List<(ShellCell Cell, double Width)>();
        foreach (var cell in _cells)
        {
            // DesiredSize includes the host Border's margins; no double counting.
            if (!_refs.TryGetValue(cell.Key, out var reference) || reference.Current is not { } control)
                return null;
            double width = control.DesiredSize.Width;
            if (!double.IsFinite(width) || width < 0) return null;
            widths.Add((cell, width));
        }
        var plan = _presentation.Measure(widths, surface.AvailableWidthDip);
        if (plan.Pending)
        {
            PendingPlan = plan;
            return null;
        }
        PendingPlan = null;
        if (_overflow != plan.Overflow || !MainKeys.SequenceEqual(plan.MainKeys))
        {
            _overflow = plan.Overflow;
            MainKeys = plan.MainKeys;
            _presentationRendered = false;
            PresentationChanged?.Invoke();
        }
        if (!_presentationRendered) return null;

        double total = plan.MainWidthDip;
        var visible = plan.MainKeys.ToHashSet();
        var bounds = surface.Place(total);
        var cells = ImmutableArray.CreateBuilder<TrayCellLayout>(widths.Count(c => visible.Contains(c.Cell.Key)));
        // Keep the right anchor through fractional-pixel window rounding, and
        // share each rounded boundary between adjoining hit targets.
        double left = surface.Edge == TrayEdge.Right ? bounds.Right - total * surface.Scale : bounds.Left;
        int Boundary(double position) => Math.Clamp((int)Math.Round(position), bounds.Left, bounds.Right);
        TaskbarInterop.RECT Rect(int start, int end) => new()
        {
            Left = start, Right = end, Top = bounds.Top, Bottom = bounds.Bottom,
        };
        TaskbarInterop.RECT? arrow = null;
        if (plan.HasArrow && surface.Edge == TrayEdge.Left)
        {
            left += plan.ArrowWidthDip * surface.Scale;
            arrow = Rect(bounds.Left, Boundary(left));
        }
        foreach (var (cell, width) in widths)
        {
            if (!visible.Contains(cell.Key)) continue;
            double right = left + width * surface.Scale;
            var last = cells.Count == cells.Capacity - 1;
            cells.Add(new(cell.Key, width, Rect(cells.Count == 0 && arrow == null ? bounds.Left : Boundary(left),
                last && (!plan.HasArrow || surface.Edge == TrayEdge.Left) ? bounds.Right : Boundary(right))));
            left = right;
        }

        if (plan.HasArrow && surface.Edge == TrayEdge.Right)
            arrow = Rect(Boundary(left), bounds.Right);
        return new(version, cells.MoveToImmutable(), total, surface.Scale, windowScale, bounds,
            arrow, plan);
    }
    internal static bool Equivalent(TrayLayoutSnapshot? a, TrayLayoutSnapshot b) =>
        a != null && a.BoundsPx.Equals(b.BoundsPx) && a.Scale == b.Scale && a.WindowScale == b.WindowScale &&
        Math.Abs(a.WidthDip - b.WidthDip) < 0.001 && a.Cells.SequenceEqual(b.Cells) &&
        a.OverflowArrowBoundsPx.Equals(b.OverflowArrowBoundsPx) && a.Plan.Equals(b.Plan);
}
