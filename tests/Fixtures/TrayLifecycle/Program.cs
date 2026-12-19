using Microsoft.UI.Dispatching;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Pagurian;
using Pagurian.Sdk;
using System.Runtime.InteropServices;
using Windows.Graphics;
using static Microsoft.UI.Reactor.Factories;

ReactorApp.Run(_ =>
{
    ReactorApp.ShutdownPolicy = ShutdownPolicy.Explicit;
    if (Environment.GetCommandLineArgs().Any(a => a is "--right" or "--secondary-taskbar"))
    {
        new RightTrayHarness().Run();
        return;
    }
    if (Environment.GetCommandLineArgs().Contains("--overflow"))
    {
        new OverflowHarness().Run();
        return;
    }
    if (Environment.GetCommandLineArgs().Contains("--geometry"))
    {
        GeometryProbe.Run();
        return;
    }
    var harness = new Harness();
    Application.Current.UnhandledException += (_, e) => harness.Fail(e.Exception.ToString());
    harness.Run();
});

sealed class ProbeModel
{
    internal double Width = 60;
    internal Action<double>? Resize;
    internal int Mounts, Unmounts;
}
public sealed class ProbeShell : Shell
{
    internal ProbeModel Model = new();
    internal ProbeCell? Handle;
    public override void Startup() => Handle = AddCell(new ProbeCell(Model));
    public override void Shutdown() { if (Handle != null) RemoveCell(Handle); }
    internal void Add() => Handle = AddCell(new ProbeCell(new ProbeModel()));
    internal void Remove() { if (Handle != null) RemoveCell(Handle); }
}
public sealed class ProbeCell : ShellCell
{
    internal ProbeCell(ProbeModel model) => Model = model;
    internal ProbeModel Model { get; }
    public override string? GetTooltip() => "Fixture session\nProject: isolated\nStatus: Done\nWorking directory";
    public override Element CreateComponent() => View<ProbeCellView>();
}
public sealed class ProbeCellView : ShellCellView<ProbeCell>
{
    private static readonly SolidColorBrush Fill = new(Microsoft.UI.Colors.Teal);
    public override Element Render()
    {
        var model = UseCell().Model;
        var (width, setWidth) = UseState(model.Width);
        model.Resize = setWidth;
        UseEffect(() => { model.Mounts++; return () => model.Unmounts++; }, []);
        return Border(Body("TRAY").Foreground(Theme.TextBrush)).Width(width).Height(28)
            .Background(Fill);
    }
}
sealed class Background : Component
{
    private static readonly SolidColorBrush Fill = new(Microsoft.UI.Colors.Black);
    public override Element Render() => Border(null).Background(Fill);
}

public sealed class SizedProbeShell : Shell
{
    public override void Startup()
    {
        var width = InstanceId switch { "2001" => 50.25, "2002" => 60.5, "2003" => 70.75, _ => 80.25 };
        AddCell(new ProbeCell(new ProbeModel { Width = width }));
    }
}

sealed class OverflowHarness
{
    private readonly CellTooltipController _tooltip = new();
    private nint _tooltipForeground;
    private DispatcherQueueTimer _timer = null!;
    private ReactorWindow _parent = null!;
    private TrayWindowSession _session = null!;
    private OverflowTraySession? _overflow;
    private TaskbarTrayPlacement.Surface _surface;
    private TaskbarInterop.RECT _parentRect;
    private SurfaceKey _surfaceKey;
    private nint _parentHwnd;
    private readonly Queue<(TrayEdge Edge, double Scale, bool RoundLayout)> _cases = new(
        from edge in new[] { TrayEdge.Left, TrayEdge.Right }
        from scale in new[] { 1.0, 1.25, 1.5, 2.0 }
        from roundLayout in new[] { true, false }
        select (edge, scale, roundLayout));
    private int _phase, _ticks, _completed;
    private bool _roundLayout;
    private double _oldWidth;
    private DateTime _deadline;
    private ThemeService _theme = new();
    private static TrayConfig.Entry Entry(string id) => new(typeof(SizedProbeShell).FullName!, id, null);

    internal void Run()
    {
        try
        {
            TrayPresentationTests.Run();
            _parent = ReactorApp.OpenWindow(new WindowSpec
            {
                Title = "Overflow isolated parent", Width = 800, Height = 120,
                ActivateOnOpen = false, Style = WindowStyle.None, NoActivate = true,
                ShowInTaskbar = false, ShowInSwitcher = false,
                StartPosition = WindowStartPosition.Manual, ManualPosition = (180, 180),
            }, () => new Background());
            _parent.Show();
            _parentHwnd = WinRT.Interop.WindowNative.GetWindowHandle(_parent.NativeWindow);
            Require(TaskbarInterop.TryGetWindowRect(_parentHwnd, out _parentRect), "parent geometry unavailable");
            ModuleLoader.Catalog[typeof(SizedProbeShell).FullName!] = new ShellAttribute { ShellType = typeof(SizedProbeShell) };
            _timer = ReactorApp.UIDispatcher!.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(50);
            _timer.Tick += (_, _) => Tick();
            StartCase();
            _timer.Start();
        }
        catch (Exception ex) { Finish(ex); }
    }

    private void StartCase()
    {
        var (edge, scale, roundLayout) = _cases.Dequeue();
        _roundLayout = roundLayout;
        _surfaceKey = new("overflow-fixture", edge);
        var rect = _parentRect with { Bottom = _parentRect.Top + (int)(48 * scale) };
        _surface = new(rect, _parentRect, true, scale, edge, rect.Right);
        SetCapacity(360);
        TrayManager.SetTopology([
            new Pagurian.DisplayInfo(_surfaceKey.DisplayKey, "Overflow fixture", "\\\\.\\DISPLAY999",
                0, _parentRect, _parentRect, true, _parentHwnd),
        ]);
        TrayManager.ApplyConfig([new(new TrayId(_surfaceKey.DisplayKey, edge),
            [Entry("2001"), Entry("2002"), Entry("2003"), Entry("2004")])]);
        _session = new(() => _surface, () => _parentHwnd,
            capture: r => Task.FromResult<byte[]?>(Enumerable.Repeat((byte)24, r.Width * r.Height * 4).ToArray()),
            log: Console.WriteLine, themeSink: _theme.Apply,
            content: layout => new TaskbarTrayWindow(layout, _surfaceKey),
            windowKey: WindowKey.Of($"overflow-fixture-{edge}-{scale}-{roundLayout}"));
        _session.Start();
        ((FrameworkElement)_session.Window!.NativeWindow.Content).UseLayoutRounding = roundLayout;
        Next(0);
    }

    private void SetCapacity(double capacity)
    {
        var island = _surface.ContentRect;
        if (_surface.Edge == TrayEdge.Left)
            island.Left += (int)((capacity + 16) * _surface.Scale);
        else
            island.Right -= (int)((capacity + 16) * _surface.Scale);
        _surface = _surface with { TaskContentRect = island };
    }

    private void Next(int phase)
    {
        _phase = phase;
        _ticks = 0;
        _deadline = DateTime.UtcNow.AddSeconds(8);
    }

    private bool Ready(bool overflow) => _ticks >= 2 &&
        _session.State == TrayWindowSessionState.Visible &&
        _session.Snapshot is { } snapshot && snapshot.Plan.Overflow == overflow;

    private void Tick()
    {
        try
        {
            Require(_session.CheckEnvironment(), "overflow session lost parent");
            _ticks++;
            Require(DateTime.UtcNow < _deadline, $"overflow phase {_phase} timed out");
            switch (_phase)
            {
                case 0:
                    if (!Ready(false)) break;
                    CheckGeometry();
                    OpenTooltip(_session.Layout.ElementFor(_session.Snapshot!.Cells[0].Key)!,
                        TrayManager.FindCell(_session.Snapshot.Cells[0].Key)!);
                    Next(10);
                    break;
                case 10:
                    CheckTooltip();
                    SetCapacity(204);
                    Next(1);
                    break;
                case 1:
                    if (!Ready(true)) break;
                    var snapshot = _session.Snapshot!;
                    CheckGeometry();
                    Require(snapshot.Plan.Overflow && snapshot.OverflowArrowBoundsPx != null,
                        "narrow capacity did not enter overflow");
                    Require(snapshot.Cells.Select(cell => cell.Key).Count() == 2,
                        "overflow main cells did not stop at the first non-fit");
                    Require(snapshot.Plan.OverflowCells.Select(cell => cell.Key).Count() == 2,
                        "overflow set changed");
                    var arrow = snapshot.OverflowArrowBoundsPx!.Value;
                    var arrowCenter = new TaskbarInterop.POINT
                    {
                        X = (arrow.Left + arrow.Right) / 2,
                        Y = (arrow.Top + arrow.Bottom) / 2,
                    };
                    Require(!snapshot.Cells.Any(cell => cell.BoundsPx.Contains(arrowCenter)),
                        "arrow center was picked as a shell cell");
                    Require(TaskbarInterop.TryGetMonitorWorkArea(arrow, out var workArea), "overflow work area unavailable");
                    Require(arrow.Right <= workArea.Right && arrow.Left >= workArea.Left, "arrow left system area");
                    _overflow = new OverflowTraySession(
                        () => _session.Snapshot?.OverflowArrowBoundsPx is { } current
                            ? new OverflowAnchor(current, workArea, _surface.Scale, _surface.Edge)
                            : null,
                        () => _session.Snapshot?.Plan.OverflowCells ?? [],
                        _theme, _surfaceKey, Console.WriteLine);
                    _overflow.Start();
                    Next(2);
                    break;
                case 2:
                    if (_overflow is not { State: OverflowTrayState.Visible } overflow) break;
                    var bounds = overflow.BoundsPx;
                    var expectedHeight = (int)Math.Round(TaskbarTrayWindow.WindowHeightDip * _surface.Scale);
                    Require(Math.Abs(bounds.Height - expectedHeight) <= 1, "overflow height left taskbar thickness");
                    Require(bounds.Y < _surface.ContentRect.Top, "overflow did not open above the taskbar");
                    Require(overflow.Snapshot!.Cells.Length == 2, "overflow cell count changed");
                    Require(overflow.Snapshot.Cells[0].Key != overflow.Snapshot.Cells[1].Key,
                        "overflow duplicated a cell key");
                    Require(overflow.Snapshot.Cells.All(cell =>
                        cell.BoundsPx.Left >= bounds.X && cell.BoundsPx.Right <= bounds.X + bounds.Width),
                        "overflow cell rect escaped the window");
                    var key = overflow.Snapshot.Cells[0].Key;
                    OpenTooltip(overflow.Layout.ElementFor(key)!, TrayManager.FindCell(key)!);
                    Next(20);
                    break;
                case 20:
                    CheckTooltip();
                    _overflow!.Close();
                    _overflow = null;
                    SetCapacity(360);
                    Next(3);
                    break;
                case 3:
                    if (!Ready(false)) break;
                    CheckGeometry();
                    var first = _session.Snapshot!.Cells[0];
                    _oldWidth = first.WidthDip;
                    var model = ((ProbeCell)TrayManager.FindCell(first.Key)!).Model;
                    model.Width += 9.25;
                    model.Resize!(model.Width);
                    Next(4);
                    break;
                case 4:
                    if (!Ready(false) || _session.Snapshot!.Cells[0].WidthDip <= _oldWidth) break;
                    CheckGeometry();
                    SetCapacity(204);
                    Next(5);
                    break;
                case 5:
                    if (!Ready(true)) break;
                    CheckGeometry();
                    SetCapacity(32);
                    Next(6);
                    break;
                case 6:
                    if (!Ready(true) || !_session.Snapshot!.Cells.IsEmpty) break;
                    Require(_session.Snapshot.OverflowArrowBoundsPx != null, "arrow-only geometry missing");
                    CheckGeometry();
                    SetCapacity(31);
                    Next(7);
                    break;
                case 7:
                    if (_session.Snapshot is not { Cells.IsEmpty: true, OverflowArrowBoundsPx: null }) break;
                    Require(_session.State == TrayWindowSessionState.Preparing, "unaffordable arrow remained visible");
                    SetCapacity(360);
                    Next(8);
                    break;
                case 8:
                    if (!Ready(false)) break;
                    CheckGeometry();
                    Require(_session.Layout.MountCount == 4 && _session.Layout.UnmountCount == 0,
                        "presentation transitions remounted main cell controls");
                    Console.WriteLine($"Overflow geometry passed: edge={_surface.Edge} scale={_surface.Scale} " +
                        $"windowScale={_session.Snapshot!.WindowScale} roundLayout={_roundLayout}");
                    _completed++;
                    _session.Close();
                    TrayManager.ShutdownAll();
                    if (_cases.Count > 0) StartCase();
                    else Finish();
                    break;
            }
        }

        catch (Exception ex) { Finish(ex); }
    }

    private void OpenTooltip(FrameworkElement wrapper, ShellCell cell)
    {
        _tooltipForeground = GetForegroundWindow();
        var origin = wrapper.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point());
        for (int i = 0; i < 8; i++)
            _tooltip.Update(cell, wrapper, new(origin.X + 2, origin.Y + 2), _theme.IsDark, false,
                ex => throw new InvalidOperationException("tooltip opening failed", ex));
        Require(_tooltip.Tip.IsOpen, "host did not open native tooltip");
    }

    private void CheckTooltip()
    {
        Require(_tooltip.Tip.IsLoaded && _tooltip.Tip.ActualWidth > 0 &&
            _tooltip.Tip.ActualHeight > 26, "native multiline tooltip did not render");
        Require(GetForegroundWindow() == _tooltipForeground, "tooltip stole foreground activation");
        _tooltip.Hide();
        Require(!_tooltip.Tip.IsOpen && _tooltip.Tip.PlacementTarget == null,
            "tooltip did not detach on hide");
    }

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();

    private void CheckGeometry()
    {
        var snapshot = _session.Snapshot!;
        CheckPartition(snapshot, _surface.Edge);
        if (!_roundLayout && !snapshot.Cells.IsEmpty)
            Require(snapshot.Cells.Any(cell => Math.Abs(cell.WidthDip - Math.Round(cell.WidthDip)) > .01),
                "fractional DIP width coverage was rounded away");
        Require(TaskbarInterop.TryGetWindowRect(_session.Hwnd, out var actual) && actual.Equals(snapshot.BoundsPx),
            "snapshot/native geometry disagree");
        var root = (UIElement)_session.Window!.NativeWindow.Content;
        foreach (var cell in snapshot.Cells)
        {
            var control = _session.Layout.RefFor(cell.Key).Current!;
            var (left, right) = Slot(control);
            Require(Math.Abs(left - cell.BoundsPx.Left) <= 1.01 && Math.Abs(right - cell.BoundsPx.Right) <= 1.01,
                $"rendered cell disagrees with snapshot edge={_surface.Edge} scale={_surface.Scale} key={cell.Key} " +
                $"actual={left:F2}-{right:F2} snapshot={cell.BoundsPx.Left}-{cell.BoundsPx.Right}");
        }
        foreach (var cell in snapshot.Plan.OverflowCells)
        {
            var (left, right) = Slot(_session.Layout.RefFor(cell.Key).Current!);
            Require(Math.Min(right, actual.Right) - Math.Max(left, actual.Left) <= 1.01,
                "measurement-only cell remained visible in the main window");
        }
        if (snapshot.OverflowArrowBoundsPx is { } arrow)
        {
            var control = FindArrow(root) ?? throw new InvalidOperationException("rendered arrow missing");
            var (left, right) = Slot(control);
            Require(Math.Abs(left - arrow.Left) <= 1.01 && Math.Abs(right - arrow.Right) <= 1.01,
                "rendered arrow disagrees with snapshot");
        }
        var shifted = _session.Layout.Measure(snapshot.Version, _surface with
        {
            ContentRect = Shift(_surface.ContentRect),
            ParentRect = Shift(_surface.ParentRect),
            TaskContentRect = Shift(_surface.TaskContentRect!.Value),
            SystemAreaLeftPx = _surface.SystemAreaLeftPx - 4000,
        }, snapshot.WindowScale) ?? throw new InvalidOperationException("negative-origin geometry unavailable");
        CheckPartition(shifted, _surface.Edge);
        for (int i = 0; i < snapshot.Cells.Length; i++)
            Require(Math.Abs(shifted.Cells[i].BoundsPx.Left + 4000 - snapshot.Cells[i].BoundsPx.Left) <= 1 &&
                Math.Abs(shifted.Cells[i].BoundsPx.Right + 4000 - snapshot.Cells[i].BoundsPx.Right) <= 1,
                "negative origin changed cell placement");

        (double Left, double Right) Slot(FrameworkElement control)
        {
            var margin = control.Margin;
            var slot = control.TransformToVisual(root).TransformBounds(new Windows.Foundation.Rect(
                -margin.Left, 0, control.ActualWidth + margin.Left + margin.Right, control.ActualHeight));
            return (actual.Left + slot.Left * snapshot.WindowScale, actual.Left + slot.Right * snapshot.WindowScale);
        }
    }

    private static TaskbarInterop.RECT Shift(TaskbarInterop.RECT rect) =>
        rect with { Left = rect.Left - 4000, Right = rect.Right - 4000 };

    private static FrameworkElement? FindArrow(DependencyObject root)
    {
        if (root is FrameworkElement element &&
            Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(element) == "Show overflowed cells")
            return element;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindArrow(VisualTreeHelper.GetChild(root, i)) is { } arrow) return arrow;
        return null;
    }

    private static void CheckPartition(TrayLayoutSnapshot snapshot, TrayEdge edge)
    {
        Require(snapshot.Cells.Select(cell => cell.Key).SequenceEqual(snapshot.Plan.MainKeys),
            "main cell key order disagrees with plan");
        Require(snapshot.Cells.All(cell => cell.BoundsPx.Left >= snapshot.BoundsPx.Left &&
            cell.BoundsPx.Right <= snapshot.BoundsPx.Right && cell.BoundsPx.Width > 0),
            "cell hit target escaped the viewport");
        if (snapshot.OverflowArrowBoundsPx is { } arrow)
            Require(snapshot.Plan.HasArrow && arrow.Width > 0 &&
                (edge == TrayEdge.Left ? arrow.Left == snapshot.BoundsPx.Left : arrow.Right == snapshot.BoundsPx.Right),
                "arrow lost its anchored edge");
        for (int x = snapshot.BoundsPx.Left; x < snapshot.BoundsPx.Right; x++)
        {
            var point = new TaskbarInterop.POINT { X = x, Y = (snapshot.BoundsPx.Top + snapshot.BoundsPx.Bottom) / 2 };
            int hits = snapshot.Cells.Count(cell => cell.BoundsPx.Contains(point)) +
                (snapshot.OverflowArrowBoundsPx is { } bounds && bounds.Contains(point) ? 1 : 0);
            Require(hits == 1, $"pixel {x} has {hits} hit targets (expected one)");
        }
    }

    private void Finish(Exception? error = null)
    {
        _timer?.Stop();
        _overflow?.Close();
        _session?.Close();
        _parent?.Close();
        TrayManager.ShutdownAll();
        if (error != null) Console.Error.WriteLine(error);
        else Console.WriteLine($"Tray lifecycle passed: overflow presentation geometry and session ({_completed} edge/DPI cases).");
        Environment.Exit(error == null ? 0 : 1);
    }
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
sealed class Harness
{
    private readonly Queue<(int Delay, Action Action)> _steps = new();
    private DispatcherQueueTimer _timer = null!;
    private ReactorWindow _parent = null!;
    private TrayWindowSession _session = null!;
    private TaskbarTrayPlacement.Surface _surface;
    private nint _parentHwnd, _originalHwnd;
    private ProbeModel[] _models = [];
    private int _checks, _publications, _commits, _measures, _themeFailures;
    private bool _realTaskbar, _failTheme;
    private TaskCompletionSource<byte[]?>? _delayed;
    private TrayBackgroundSampler? _sampler;
    private int _captures, _samples;
    private readonly ThemeService _theme = new();
    private static TrayConfig.Entry Entry(string id) => new(typeof(ProbeShell).FullName!, id, null);
    private static TrayConfig.TrayGroup Group(params TrayConfig.Entry[] entries) => new(TrayId.PrimaryLeft, entries);
    internal void Run()
    {
        try
        {
            _realTaskbar = Environment.GetCommandLineArgs().Contains("--taskbar");
            SystemAreaTests.Run();
            TrayPresentationTests.Run();
            _parent = ReactorApp.OpenWindow(new WindowSpec
            {
                Title = "Tray lifecycle isolated parent", Width = 800, Height = 48,
                ActivateOnOpen = false, Style = WindowStyle.None, NoActivate = true,
                ShowInTaskbar = false, ShowInSwitcher = false, Level = WindowLevel.AlwaysOnTop,
                StartPosition = WindowStartPosition.Manual, ManualPosition = (180, 180),
            }, () => new Background());
            _parent.Show();
            _parentHwnd = WinRT.Interop.WindowNative.GetWindowHandle(_parent.NativeWindow);
            TaskbarInterop.TryGetWindowRect(_parentHwnd, out var r);
            _surface = new(r, r, true, r.Height / 48.0, TaskContentRect: RightIsland(r, 400));
            if (_realTaskbar && TaskbarTrayPlacement.TryGetSurface(out var real))
            {
                var region = real.ContentRect;
                region.Left += (int)(300 * real.Scale);
                region.Right = Math.Min(region.Right, region.Left + (int)(800 * real.Scale));
                // This fixture locks widths/click geometry, not live taskbar
                // occupancy; give the shifted strip an isolated content island.
                _surface = real with { ContentRect = region, TaskContentRect = RightIsland(region, 1) };
                _parentHwnd = TaskbarInterop.FindTaskbar();
                _parent.Hide();
            }
            Console.WriteLine($"Capture region: {_surface.ContentRect.Left},{_surface.ContentRect.Top},{_surface.ContentRect.Width},{_surface.ContentRect.Height} hwnd={_parentHwnd}");
            ModuleLoader.Catalog[typeof(ProbeShell).FullName!] = new ShellAttribute { ShellType = typeof(ProbeShell) };
            TrayManager.Changed += () => _publications++;
            TrayManager.ApplyConfig([Group(Entry("1001"), Entry("1002"), Entry("1003"))]);
            _models = TrayManager.Shells.Cast<ProbeShell>().Select(s => s.Model).ToArray();
            Require(_publications == 1, "initial cells were published more than once");
            _session = Create();
            _session.Start();
            _originalHwnd = _session.Hwnd;
            Require(_session.State == TrayWindowSessionState.Preparing, "window was exposed during startup");
            Step(2000, () =>
            {
                Visible(198);
                Require(_session.Injected, "child window injection failed");
                Require(_session.Layout.MountCount == 3, "initial cells not mounted exactly once");
                _publications = 0;
                TrayManager.ApplyConfig([Group(Entry("1001"), Entry("1003"))]);
                Require(_publications == 1, "shutdown published intermediate lists");
            });
            Step(180, () =>
            {
                Visible(132);
                Require(_models[0].Mounts == 1 && _models[2].Mounts == 1, "survivors remounted on middle deletion");
                Require(_models[1].Unmounts == 1, "deleted cell did not unmount");
                Require(_session.Hwnd == _originalHwnd, "ordinary deletion replaced HWND");
                TrayManager.ApplyConfig([Group(Entry("1003"))]);
            });
            Step(180, () => { Visible(66); _models[2].Resize!(117); });
            Step(180, () =>
            {
                Visible(123);
                _commits = _session.CommitCount; _measures = _session.MeasureCount;
            });
            Step(600, () =>
            {
                Require(_session.CommitCount == _commits, "idle tray kept committing geometry");
                Require(_session.MeasureCount == _measures, "color sampling caused idle measurement");
                _publications = 0;
                var shell = (ProbeShell)TrayManager.Shells[0];
                shell.Add(); shell.Remove(); shell.Add();
            });
            Step(200, () =>
            {
                Require(_publications == 1, "dynamic cell edits were not coalesced");
                Visible(189);
                TrayManager.ApplyConfig([]);
            });
            Step(180, () =>
            {
                Require(_session.State == TrayWindowSessionState.Preparing && !IsWindowVisible(_session.Hwnd), "empty tray remained visible");
                TrayManager.ApplyConfig([Group(Entry("1004"))]);
            });
            Step(350, () =>
            {
                Visible(66);
                Require(_session.Hwnd == _originalHwnd, "empty-to-nonempty replaced HWND");
                _surface = _surface with { ContentRect = Shift(_surface.ContentRect, 20) };
                _session.CheckEnvironment();
            });
            Step(200, () =>
            {
                Visible(66);
                Require(_session.Snapshot!.BoundsPx.Left == _surface.Place(66).Left, "taskbar movement did not re-anchor");
                _session.Close();
                _session = Create(capture: _ => Task.FromResult<byte[]?>(null));
                _session.Start();
            });
            Step(250, () => Require(_session.State == TrayWindowSessionState.Preparing, "failed capture skipped initial color deadline"));
            Step(450, () =>
            {
                Visible(66);
                _session.Close();
                // A WinRT failure while applying the background must not escape
                // a dispatcher callback: CoreMessaging turns it into a fail-fast
                // (stowed E_UNEXPECTED) that kills the process. No sample ever
                // arrives here, so the failure lands in the fallback timer tick.
                _session = Create(capture: _ => Task.FromResult<byte[]?>(null), themeSink: FailingTheme);
                _session.Start();
            });
            Step(150, () => _failTheme = true);
            Step(700, () =>
            {
                Require(_themeFailures > 0, "theme failure was not injected into the fallback");
                Visible(66);
                _failTheme = false;
                _session.Close();
                // Same failure, delivered by the sampler's dispatcher callback.
                _themeFailures = 0;
                _session = Create(capture: r => Task.FromResult<byte[]?>(Pixels(r, 24)), themeSink: FailingTheme);
                _session.Start();
            });
            Step(350, () => _failTheme = true);
            Step(700, () =>
            {
                Require(_themeFailures > 0, "theme failure was not injected into the sampler callback");
                Visible(66);
                _failTheme = false;
                _session.Close();
                _session = Create(capture: r => Task.FromResult<byte[]?>(Pixels(r, 239)));
                _session.Start();
            });
            Step(500, () =>
            {
                Visible(66);
                Require(!_theme.IsDark, "light sample did not select light text theme");
                _session.Close();
                _session = Create(capture: r => Task.FromResult<byte[]?>(Pixels(r, 24)));
                _session.Start();
            });
            Step(500, () =>
            {
                Visible(66);
                Require(_theme.IsDark, "dark sample did not select dark text theme");
                _session.Close();
                _session = Create(capture: _ => { _delayed = new(); return _delayed.Task; });
                _session.Start();
            });
            Step(80, () =>
            {
                _session.Close();
                _delayed?.SetResult(null);
            });
            Step(150, () =>
            {
                Require(_session.State == TrayWindowSessionState.Closed, "late callback revived closed session");
                _session = Create(parent: () => 0);
                _session.Start();
            });
            Step(700, () => { Visible(66); Require(!_session.Injected, "floating fallback unexpectedly injected"); _session.Close(); TestStaleSamples(); });
            Step(100, () =>
            {
                Require(_sampler!.DiscardedSamples == 1 && _samples == 1, "stale sample was applied or fresh sample was lost");
                var captures = _captures;
                _sampler.SetSurface(_surface with
                {
                    ContentRect = Shift(_surface.ContentRect, 40),
                    Edge = TrayEdge.Right, SystemAreaLeftPx = _surface.ContentRect.Right - 83,
                });
                Require(_sampler.HasSample && _captures == captures, "anchor-only change discarded spatial background");
                _sampler.Dispose();
                _session = Create(); _session.Start();
            });
            Step(700, () =>
            {
                Visible(66);
                if (!_realTaskbar)
                {
                    _parent.Close();
                    Require(!_session.CheckEnvironment(), "destroyed parent was not detected");
                }
                _session.Close();
                _session = Create(parent: () => 0);
                _session.Start();
            });
            Step(700, () =>
            {
                Visible(66);
                _session.Close();
                TrayManager.ShutdownAll();
                if (_realTaskbar) _parent.Close();
            });
            var cellContract = new CellContractTests();
            Step(100, cellContract.Start);
            Step(300, cellContract.Change);
            Step(200, cellContract.FlipTheme);
            Step(200, cellContract.Close);
            Step(100, () =>
            {
                cellContract.VerifyClosed();
                Console.WriteLine($"Tray lifecycle passed: {_checks} assertions.");
                Environment.Exit(0);
            });
            _timer = ReactorApp.UIDispatcher!.CreateTimer();
            _timer.IsRepeating = false;
            _timer.Tick += (_, _) => Next();
            Next();
        }
        catch (Exception ex) { Fail(ex.ToString()); }
    }
    private TrayWindowSession Create(Func<nint>? parent = null, Func<TaskbarInterop.RECT, Task<byte[]?>>? capture = null,
        Action<bool>? themeSink = null)
    {
        var session = new TrayWindowSession(() => _surface, parent ?? (() => _parentHwnd), capture, Console.WriteLine, themeSink ?? _theme.Apply);
        session.Revealed += () =>
        {
            Require(session.Snapshot is { Cells.IsEmpty: false }, "revealed an empty snapshot");
            Require(!IsCloaked(session.Hwnd), "revealed window remains cloaked");
        };
        return session;
    }
    private void FailingTheme(bool dark)
    {
        if (_failTheme) { _themeFailures++; throw new COMException("injected theme failure", unchecked((int)0x8000FFFF)); }
        _theme.Apply(dark);
    }
    private void TestStaleSamples()
    {
        var pending = new TaskCompletionSource<byte[]?>();
        TaskbarInterop.RECT oldRegion = default;
        _sampler = new(ReactorApp.UIDispatcher!, rect =>
        {
            _captures++;
            if (_captures == 1) { oldRegion = rect; return pending.Task; }
            return Task.FromResult<byte[]?>(Pixels(rect, 24));
        });
        _sampler.Changed += () => _samples++;
        _sampler.SetSurface(_surface);
        _sampler.SetSurface(_surface with { ContentRect = Shift(_surface.ContentRect, 40) });
        pending.SetResult(Pixels(oldRegion, 240));
    }
    private static byte[] Pixels(TaskbarInterop.RECT r, byte value) => Enumerable.Repeat(value, r.Width * r.Height * 4).ToArray();
    private static TaskbarInterop.RECT Shift(TaskbarInterop.RECT r, int x) => new() { Left = r.Left + x, Right = r.Right + x, Top = r.Top, Bottom = r.Bottom };
    private static TaskbarInterop.RECT RightIsland(TaskbarInterop.RECT r, int width) => new()
    { Left = r.Right - width, Right = r.Right, Top = r.Top, Bottom = r.Bottom };
    private void Visible(double width)
    {
        Require(_session.State == TrayWindowSessionState.Visible, $"expected Visible, got {_session.State}");
        var s = _session.Snapshot!;
        // Desired-size rounding can differ by one physical pixel on scaled
        // displays; compare in surface DIPs with that same tolerance.
        Require(Math.Abs(s.WidthDip - width) < 1 / s.Scale + .01,
            $"natural width {s.WidthDip}, expected {width}, cells=[{string.Join(",", s.Cells.Select(c => $"{c.WidthDip:F3}"))}]");
        TaskbarInterop.TryGetWindowRect(_session.Hwnd, out var actual);
        Require(actual.Equals(s.BoundsPx), $"native bounds disagree with snapshot: {actual.Left},{actual.Top},{actual.Width},{actual.Height}");
        Require(s.Cells[0].BoundsPx.Left == actual.Left && s.Cells[^1].BoundsPx.Right == actual.Right, "hit-test cells do not fill native width");
        Require(IsWindowVisible(_session.Hwnd), "visible session has hidden HWND");
    }
    private void Step(int delay, Action action) => _steps.Enqueue((delay, action));
    private Action? _action;
    private void Next()
    {
        try
        {
            _action?.Invoke();
            if (_steps.TryDequeue(out var step))
            {
                _action = step.Action;
                _timer.Interval = TimeSpan.FromMilliseconds(step.Delay);
                _timer.Start();
            }
        }
        catch (Exception ex) { Fail(ex.ToString()); }
    }
    private void Require(bool condition, string message) { _checks++; if (!condition) throw new Exception(message); }
    internal void Fail(string message)
    {
        Console.Error.WriteLine(message);
        try { _session?.Close(); _parent?.Close(); } catch { }
        Environment.Exit(1);
    }
    private static bool IsCloaked(nint hwnd) { DwmGetWindowAttribute(hwnd, 14, out int value, 4); return value != 0; }
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attr, out int value, int size);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
}

static class GeometryProbe
{
    internal static void Run()
    {
        if (!TaskbarTrayPlacement.TryGetSurface(out var raw))
        {
            Console.Error.WriteLine("geometry probe: taskbar unavailable");
            Environment.Exit(1);
        }
        using var observer = new TaskbarSystemAreaObserver(log: Console.WriteLine);
        var observed = observer.Observe(TaskbarInterop.FindTaskbar(),
            TaskbarInterop.WindowProcessId(TaskbarInterop.FindTaskbar()), raw);
        if (!SpinWait.SpinUntil(() => observer.Observe(TaskbarInterop.FindTaskbar(),
            TaskbarInterop.WindowProcessId(TaskbarInterop.FindTaskbar()), raw).TaskContentRect != null, 5000))
        {
            var failed = TaskbarClockAutomation.Read(TaskbarInterop.FindTaskbar(),
                TaskbarInterop.WindowProcessId(TaskbarInterop.FindTaskbar()), raw.ContentRect);
            Console.Error.WriteLine(
                $"geometry probe: content island unavailable reason={failed.Reason} " +
                $"bounds={(failed.ContentBounds is { } bounds ? $"{bounds.Left}-{bounds.Right}" : "none")}");
            Environment.Exit(1);
        }
        observed = observer.Observe(TaskbarInterop.FindTaskbar(),
            TaskbarInterop.WindowProcessId(TaskbarInterop.FindTaskbar()), raw);
        Console.WriteLine(
            $"geometry probe: content={observed.TaskContentRect!.Value.Left}-{observed.TaskContentRect.Value.Right} " +
            $"systemArea={observed.SystemAreaLeftPx?.ToString() ?? "unknown"} " +
            $"leftCapacity={new TaskbarTrayPlacement.Surface(observed.ContentRect, observed.ParentRect, true, observed.Scale, TrayEdge.Left, TaskContentRect: observed.TaskContentRect).AvailableWidthDip:F2}DIP");
        Console.WriteLine("Tray lifecycle passed: live taskbar geometry.");
        Environment.Exit(0);
    }
}
