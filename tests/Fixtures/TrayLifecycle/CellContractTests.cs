using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Pagurian.Sdk;
using Pagurian;
using Windows.Foundation;
using static Microsoft.UI.Reactor.Factories;
using XamlGrid = Microsoft.UI.Xaml.Controls.Grid;
using XamlStack = Microsoft.UI.Xaml.Controls.StackPanel;
using XamlText = Microsoft.UI.Xaml.Controls.TextBlock;

sealed class CellContractTests
{
    private sealed class TestShell : Shell
    {
        internal T Register<T>(T cell) where T : ShellFace => AddCell(cell);
        internal void Remove(ShellFace cell) => RemoveCell(cell);
    }

    private sealed class TestTheme : IThemeService
    {
        private Action? _changed;
        internal int Subscribers;
        public bool IsDark { get; private set; }
        public Brush TextBrush { get; } = new SolidColorBrush(Microsoft.UI.Colors.White);
        public event Action? Changed
        {
            add { _changed += value; Subscribers++; }
            remove { _changed -= value; Subscribers--; }
        }
        internal void Flip() { IsDark = !IsDark; _changed?.Invoke(); }
    }

    private sealed class Channel : IShellHostChannel
    {
        internal int Changes, Shows, Hides, Toggles;
        public void NotifyCellsChanged() => Changes++;
        public void ShowBillboard(ShellFace cell) => Shows++;
        public void HideBillboard(ShellFace cell) => Hides++;
        public void ToggleBillboard(ShellFace cell) => Toggles++;
    }

    internal sealed class TestCell : ShellFace
    {
        internal string Text = "initial";
        internal string? RegionText = "region";
        internal readonly List<FrameworkElement> Labels = [];
        internal readonly List<FrameworkElement> Wrappers = [];
        internal bool ThrowTooltip;
        internal CellTooltipContent? FormattedTooltip;
        internal int Mounts, Unmounts, Renders;
        internal void Change() { Text = "changed"; RegionText = "changed region"; NotifyChanged(); }
        internal void ClearRegion() { RegionText = null; NotifyChanged(); }
        internal void Show() => ShowBillboard();
        internal void Hide() => HideBillboard();
        public override string? GetTooltip() => ThrowTooltip ? throw new InvalidOperationException("fixture") : Text;
        public override CellTooltipContent? GetTooltipContent() => FormattedTooltip;
        protected internal override Billboard? CreateBillboard() => new TestBillboard();
        public override Element CreateComponent() => View<TestView>();
    }

    private sealed class CustomClickCell : ShellFace
    {
        internal int Clicks;
        public override void OnClicked() => Clicks++;
        public override Element CreateComponent() => Border(null);
    }

    private sealed class TestBillboard : Billboard
    {
        public override double WidthDip => 100;
        public override double HeightDip => 100;
        public override Element Render() => Border(null);
    }

    public sealed class TestView : ShellFaceView<TestCell>
    {
        public override Element Render()
        {
            var cell = UseCell();
            cell.Renders++;
            UseEffect(() =>
            {
                cell.Mounts++;
                return () => cell.Unmounts++;
            }, cell);
            return Border(TextBlock(cell.Text)
                    .CellTooltip(cell.RegionText)
                    .HAlign(HorizontalAlignment.Left)
                    .VAlign(VerticalAlignment.Top)
                    .OnMountAdd(element => cell.Labels.Add(element)))
                .Width(100).Height(48)
                .OnMountAdd(element => cell.Wrappers.Add(element));
        }
    }

    private sealed class TestHost(TestCell cell) : Component
    {
        public override Element Render() =>
            HStack(0, cell.CreateComponent().WithKey("main"), cell.CreateComponent().WithKey("overflow"));
    }

    private readonly TestCell _cell = new();
    private readonly TestTheme _theme = new();
    private ReactorWindow _window = null!;
    private int _renders;
    private readonly CellTooltipController _tooltip = new();

    internal void Start()
    {
        var channel = new Channel();
        var shell = new TestShell { Theme = _theme, Channel = channel };
        shell.Register(_cell);
        Require(ReferenceEquals(_cell.Owner, shell) && channel.Changes == 1, "cell registration lost ownership");
        foreach (var owner in new[] { shell, new TestShell() })
        {
            bool rejected = false;
            try { owner.Register(_cell); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected, "duplicate cell registration was accepted");
        }
        _cell.OnClicked();
        _cell.Show();
        _cell.Hide();
        Require(channel.Toggles == 1 && channel.Shows == 1 && channel.Hides == 1,
            "default click or billboard helpers did not reach the host channel");
        var custom = shell.Register(new CustomClickCell());
        custom.OnClicked();
        Require(custom.Clicks == 1 && channel.Toggles == 1, "custom click invoked default toggle");
        Require(_cell.CreateBillboard() is TestBillboard, "overridden billboard factory was ignored");
        shell.Remove(_cell);
        Require(channel.Hides == 2 && !shell.Cells.Contains(_cell), "cell removal did not dismiss its billboard");
        _window = ReactorApp.OpenWindow(new WindowSpec
        {
            Title = "Persistent cell isolated fixture", Width = 200, Height = 48,
            ActivateOnOpen = false, NoActivate = true, ShowInTaskbar = false,
            ShowInSwitcher = false, Style = WindowStyle.None,
        }, () => new TestHost(_cell));
        _window.Show();
    }

    internal void Change()
    {
        Require(_cell.Mounts == 2 && _theme.Subscribers == 2, "one cell did not mount two independent views");
        _renders = _cell.Renders;
        CheckTooltips();
        _cell.Change();
        Require(_cell.GetTooltip() == "changed", "tooltip did not read current cell state");
    }

    internal void FlipTheme()
    {
        Require(_cell.Renders >= _renders + 2, "NotifyChanged did not rerender both views");
        Require(_cell.Labels.All(label => CellTooltip.GetText(label) == "changed region"),
            "tooltip region did not update during reconciliation");
        _renders = _cell.Renders;
        _theme.Flip();
        _cell.ClearRegion();
    }

    internal void Close()
    {
        Require(_cell.Renders >= _renders + 2, "theme change did not rerender both views");
        Require(_cell.Labels.All(label => CellTooltip.GetText(label) == null),
            "clearing tooltip region left stale text");
        Require(CellTooltipController.Resolve(_cell, _cell.Wrappers[0], PointIn(_cell.Labels[0]))?.Text == "changed",
            "cleared region did not fall back to cell tooltip");
        _tooltip.Hide();
        _window.Close();
    }

    internal void VerifyClosed()
    {
        Require(_cell.Unmounts == 2 && _theme.Subscribers == 0, "cell view subscriptions leaked on unmount");
        _renders = _cell.Renders;
        _cell.Change();
        _theme.Flip();
        Require(_cell.Renders == _renders, "unmounted cell view rerendered");
        Require(_cell.Labels.All(label => CellTooltip.GetText(label) == null),
            "tooltip region retained data after unmount");
        Console.WriteLine("Persistent cell contract passed: ownership, callbacks, removal, two live views, changes and teardown.");
        Console.WriteLine("Cell tooltip contract passed: tag reconciliation, hit testing, fallback, dwell, retargeting, suppression and failures.");
    }

    private static Point PointIn(FrameworkElement element) =>
        element.TransformToVisual(null).TransformPoint(new Point(2, 2));

    private void CheckTooltips()
    {
        var wrapper = _cell.Wrappers[0];
        var label = _cell.Labels[0];
        var point = PointIn(label);
        Require(CellTooltip.GetText(label) == "region", "tooltip tag was not mounted");
        Require(Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(label) == null,
            "region created a second native tooltip");
        Require(CellTooltipController.Resolve(_cell, wrapper, point)?.Target == label,
            "tagged label did not win the tooltip hit test");
        var fallbackPoint = wrapper.TransformToVisual(null).TransformPoint(new Point(90, 40));
        CellTooltip.SetText(wrapper, "outer");
        Require(CellTooltipController.Resolve(_cell, wrapper, point)?.Text == "region" &&
            CellTooltipController.Resolve(_cell, wrapper, fallbackPoint)?.Text == "outer",
            $"nested region: label={CellTooltipController.Resolve(_cell, wrapper, point)?.Text}, " +
                $"blank={CellTooltipController.Resolve(_cell, wrapper, fallbackPoint)?.Text}");
        CellTooltip.SetText(wrapper, null);
        Require(CellTooltipController.Resolve(_cell, wrapper, fallbackPoint)?.Text == "initial",
            "untagged area lost the whole-cell fallback");
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_window.NativeWindow);
        var screen = new TaskbarInterop.POINT { X = (int)Math.Round(point.X * wrapper.XamlRoot.RasterizationScale),
            Y = (int)Math.Round(point.Y * wrapper.XamlRoot.RasterizationScale) };
        Require(ClientToScreen(hwnd, ref screen), "fixture screen coordinate unavailable");
        var converted = CellTooltipController.CursorInRoot(hwnd, wrapper, screen)!.Value;
        Require(Math.Abs(converted.X - point.X) <= 1 && Math.Abs(converted.Y - point.Y) <= 1,
            "screen to root DPI conversion changed the hit point");
        void Update(FrameworkElement owner, Point cursor, bool suppressed = false) =>
            _tooltip.Update(_cell, owner, cursor, true, suppressed, ex => throw ex);
        for (int i = 0; i < 7; i++) Update(wrapper, point);
        Require(!_tooltip.Tip.IsOpen, "tooltip opened before dwell");
        Update(wrapper, point);
        Require(_tooltip.Tip.IsOpen && Equals(_tooltip.Tip.Content, "region"),
            "tooltip did not open at dwell");
        Update(wrapper, fallbackPoint);
        Require(_tooltip.Tip.IsOpen && Equals(_tooltip.Tip.Content, "initial") &&
            _tooltip.Tip.PlacementTarget == wrapper, "region switch did not immediately show fallback");
        _tooltip.Update(new TestCell { Text = "other cell" }, wrapper, fallbackPoint, true, false, ex => throw ex);
        Require(_tooltip.Tip.IsOpen && Equals(_tooltip.Tip.Content, "other cell"),
            "switching logical cells restarted dwell");
        Update(_cell.Wrappers[1], PointIn(_cell.Labels[1]));
        Require(_tooltip.Tip.IsOpen && _tooltip.Tip.PlacementTarget == _cell.Labels[1],
            "second live view did not retarget immediately");
        Update(wrapper, point, suppressed: true);
        Require(!_tooltip.Tip.IsOpen && Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(wrapper) == null &&
            Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(_cell.Labels[1]) == null,
            "click/billboard suppression left a tooltip registered");
        for (int i = 0; i < 8; i++) Update(wrapper, fallbackPoint);
        _cell.Text = "live fallback";
        Update(wrapper, fallbackPoint);
        Require(Equals(_tooltip.Tip.Content, "live fallback"), "visible fallback did not refresh");
        _cell.FormattedTooltip = new("Summary", [new("Milestone · in 2 days", "Friday, 18 December 2026")]);
        Update(wrapper, fallbackPoint);
        var formatted = _tooltip.Tip.Content as XamlStack;
        Require(formatted?.Children[0] is XamlText heading &&
            heading.Text == "Summary" && heading.FontWeight.Weight == FontWeights.Bold.Weight &&
            formatted.Children[1] is XamlGrid item &&
            item.Children[0] is XamlText { Text: "•" } &&
            item.Children[1] is XamlStack lines && XamlGrid.GetColumn(lines) == 1 &&
            lines.Children[0] is XamlText { Text: "Milestone · in 2 days" } &&
            lines.Children[1] is XamlText { Text: "Friday, 18 December 2026" },
            "formatted fallback lost its bold heading or indented event details");
        Update(wrapper, fallbackPoint);
        Require(ReferenceEquals(formatted, _tooltip.Tip.Content), "unchanged formatted content was remounted");
        Update(wrapper, point);
        Require(Equals(_tooltip.Tip.Content, "region"), "formatted fallback overrode a tagged region");
        _cell.FormattedTooltip = null;
        Update(wrapper, fallbackPoint);
        Require(Equals(_tooltip.Tip.Content, "live fallback"), "clearing formatted content did not restore plain text");
        _tooltip.Update(null, null, default, false, false, ex => throw ex);
        Require(!_tooltip.Tip.IsOpen, "leaving/removing cell did not hide tooltip");
        _cell.ThrowTooltip = true;
        int failures = 0;
        for (int i = 0; i < 20; i++)
            _tooltip.Update(_cell, wrapper, fallbackPoint, true, false, _ => failures++);
        Require(failures == 1 && !_tooltip.Tip.IsOpen, "tooltip exception retried or left stale popup");
        _cell.ThrowTooltip = false;
        _cell.Text = "initial";
        _tooltip.Hide();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint hwnd, ref TaskbarInterop.POINT point);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
