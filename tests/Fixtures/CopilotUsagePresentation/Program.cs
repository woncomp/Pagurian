using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Pagurian;
using Pagurian.Modules.Copilot;
using Pagurian.Sdk;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using static Microsoft.UI.Reactor.Factories;
using XamlText = Microsoft.UI.Xaml.Controls.TextBlock;

// No production Startup, auth, settings IO, hook installation, taskbar injection,
// or SDK calls. Source snapshots and the host-style settings draft are in memory.
ReactorApp.Run(_ =>
{
    ReactorApp.ShutdownPolicy = ShutdownPolicy.Explicit;
    var harness = new Harness();
    Application.Current.UnhandledException += (_, e) => harness.Fail(e.Exception.ToString());
    harness.Start();
});

sealed class FakeSource : ICopilotUsageSource
{
    public CopilotUsageState State { get; private set; }
    private Action? _changed;
    public int Subscribers { get; private set; }
    public int Refreshes { get; private set; }
    public event Action? Changed
    {
        add { _changed += value; Subscribers++; }
        remove { _changed -= value; Subscribers--; }
    }
    public FakeSource(CopilotUsageState state) => State = state;
    public void Refresh() => Refreshes++;
    public void Publish(CopilotUsageState state) { State = state; _changed?.Invoke(); }
}

sealed class FixtureTheme : IThemeService
{
    public bool IsDark { get; private set; } = true;
    public Brush TextBrush { get; } = new SolidColorBrush(Microsoft.UI.Colors.White);
    private Action? _changed;
    public int Subscribers { get; private set; }
    public event Action? Changed
    {
        add { _changed += value; Subscribers++; }
        remove { _changed -= value; Subscribers--; }
    }
    public void Set(bool dark)
    {
        IsDark = dark;
        ((SolidColorBrush)TextBrush).Color = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        _changed?.Invoke();
    }
}
sealed class FixtureShell : Shell
{
    internal T Register<T>(T cell) where T : ShellFace => AddCell(cell);
}

sealed class DraftHost : Component
{
    internal static Harness Owner = null!;
    public override Element Render()
    {
        var h = Owner;
        var (_, setVersion) = UseState(0);
        var version = UseRef(0);
        UseEffect(() =>
        {
            void Changed() => setVersion(++version.Current);
            h.Changed += Changed;
            return () => h.Changed -= Changed;
        }, h);
        if (h.Terminal) return TextBlock("Completing disposal checks");
        return Border(Grid([GridSize.Star(2), GridSize.Star()], [GridSize.Auto, GridSize.Star(), GridSize.Auto],
            Subtitle("Isolated Copilot Usage fixture — fake account / in-memory draft")
                .Grid(row: 0, columnSpan: 2),
            ScrollViewer(h.Mounted
                ? new ComponentElement(typeof(UsageConfiguration),
                    new ShellConfigurationProps("fixture-a", h.Draft, h.SetDraft, h.Theme, h.Log))
                    .Provide(UsageConfigurationContext.Source, h.ConfigurationSource)
                : Caption("Draft discarded; editor unmounted"))
                .HorizontalContentAlignment(HorizontalAlignment.Stretch)
                .Set(scroll => scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled)
                .Grid(row: 1, column: 0),
            ScrollViewer(VStack(8,
                    Component<UsagePaceCard, UsagePaceCardProps>(new(h.SavedA.Pace, h.Dark, h.HighContrast)),
                    HStack(8,
                        Border(h.Cell.CreateComponent())
                            .Height(48).OnMount(root => h.CellRoot = root),
                        // Exact Metrics typography/layout baseline, no sampler start.
                        Border(FlexColumn(
                            Progress(50).Height(3).Margin(0, 0, 0, 2),
                            TextBlock("100%").FontSize(12),
                            TextBlock("CPU").FontSize(12))
                            .VerticalAlignment(VerticalAlignment.Center))
                            .Padding(6, 0, 6, 0).Height(48)
                            .OnMount(root => h.MetricsRoot = root)),
                    Caption("Top: Credits · Pulse: workday balance · Bottom: used %"),
                    h.HighContrast
                        ? UsageCalendarView.BalanceRow(h.SavedA.Pace, h.Dark, true)
                            .AutomationId("FixtureHighContrastBalance")
                        : null,
                    h.HighContrast
                        ? UsageHistoryCard.Render(h.SavedA.History, h.Dark, true, 2, _ => { })
                        : null,
                    Caption("No SDK start or credential/configuration IO.")))
                .HorizontalContentAlignment(HorizontalAlignment.Stretch)
                .Set(scroll => scroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled)
                .Grid(row: 1, column: 1),
            HStack(8,
                Button("Save draft", h.Save),
                Button("Revert draft", h.Revert),
                Button("Discard draft", h.Discard),
                Button("Reopen editor", h.Reopen),
                Caption(h.Dirty ? "Unsaved changes" : "Saved"))
                .Grid(row: 2, columnSpan: 2)))
            .Padding(16)
            .Background(h.HighContrast ? UsageTint.SystemBrush("SystemColorWindowColorBrush")
                : UsageBalanceTooltip.ThemeBrush("SolidBackgroundFillColorBaseBrush", h.Dark))
            .RequestedTheme(h.Dark ? ElementTheme.Dark : ElementTheme.Light);
    }
}

sealed class Harness
{
    internal DateTimeOffset Now = new(2026, 9, 10, 12, 0, 0, TimeSpan.FromHours(8));
    internal FixtureTheme Theme = new();
    internal Logger Log = (Logger)typeof(Logger).GetMethod("For", BindingFlags.NonPublic | BindingFlags.Static)!
        .Invoke(null, ["usage-ui-fixture"])!;
    internal CopilotUsageModel SavedA = null!, SavedB = null!;
    internal UsageConfigurationSource ConfigurationSource = null!;
    internal UsageCell Cell = null!;
    internal FrameworkElement? CellRoot, MetricsRoot;
    internal JsonElement? Saved, Draft;
    internal bool Mounted = true, Dark = true, HighContrast, Terminal;
    internal bool Dirty => Saved?.GetRawText() != Draft?.GetRawText();
    internal event Action? Changed;
    private FakeSource _source = null!;
    private CopilotUsageModel? _draftModel;
    private ReactorWindow _window = null!;
    private BillboardSession? _billboard;
    private BillboardSession? _coldBillboard;
    private CopilotUsageModel? _coldModel;
    private ReactorWindow _billboardWindow => _billboard!.Window!;
    private DispatcherQueueTimer? _timer;
    private readonly Queue<Func<Task>> _steps = new();
    private int _checks;
    private bool _finished, _busy;
    private double _calendarWidth;
    private (double X, double Y, double Width, double Height, double ScrollExtent,
        int WindowWidth, int WindowHeight)? _usageBillboardGeometry;
    private CopilotUsageState _readyUsageState = null!;
    private ToolTip? _openTip;
    private FrameworkElement? _tipOwner;
    private object? _tipValue;
    private FrameworkElement? _oldBalance;
    private UsageBalanceTooltip? _balanceController;
    private ToolTip? _observedBalanceTip;
    private int _balanceOpenEvents, _balanceCloseEvents;
    private UsageHistoryTooltip? _historyHover;
    private Microsoft.UI.Xaml.Controls.Border? _historyOwner, _historyOutline;
    private int _historyOpenEvents;
    private ResourceDictionary? _originalResources;
    private readonly string _output = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
        "..", "..", "..", "..", "..", "..", "..", ".vs", "artifacts", "copilot-usage-ui"));
    private FrameworkElement Root => (FrameworkElement)_window.NativeWindow.Content;
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById("China Standard Time");

    internal void SetDraft(JsonElement? value) { Draft = value; Changed?.Invoke(); }
    internal void Save() { Saved = Draft; SavedA.ApplySettings(Saved); Changed?.Invoke(); }
    internal void Revert() { Draft = Saved; Changed?.Invoke(); }
    internal void Discard() { Draft = Saved; Mounted = false; Changed?.Invoke(); }
    internal void Reopen() { Mounted = true; Changed?.Invoke(); }
    private CopilotUsageModel Model(JsonElement? settings) => new(_source, settings,
        message => throw new InvalidOperationException(message), action => action(),
        () => Now, () => _zone, observeClock: false);
    public void Start()
    {
        try
        {
            var reset = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);
            _source = new(new CopilotUsageState(CopilotUsageStatus.Ready,
                new("fixture-account", "github.com", "fake"),
                new(new(30, 100, false, 30.25, reset, reset, false, Now)), null, false, false, Now)
            {
                History = new([new(new DateTimeOffset(2026, 9, 1, 0, 0, 0, TimeSpan.Zero),
                    reset, 100,
                    [
                        new(new(2026, 9, 6, 8, 1, 0, TimeSpan.FromHours(8)), 5),
                        new(new(2026, 9, 7, 8, 1, 0, TimeSpan.FromHours(8)), 5),
                        new(new(2026, 9, 7, 20, 1, 0, TimeSpan.FromHours(8)), 10),
                        new(new(2026, 9, 8, 8, 1, 0, TimeSpan.FromHours(8)), 15),
                        new(new(2026, 9, 8, 20, 1, 0, TimeSpan.FromHours(8)), 20),
                        new(new(2026, 9, 10, 8, 1, 0, TimeSpan.FromHours(8)), 30),
                        new(new(2026, 9, 10, 12, 1, 0, TimeSpan.FromHours(8)), 34),
                    ])]),
            });
            _readyUsageState = _source.State;
            Saved = Draft = JsonSerializer.SerializeToElement(new { unrelated = "preserved" });
            SavedA = Model(Saved); SavedB = Model(null);
            ConfigurationSource = new((settings, _) => _draftModel = Model(settings), () => { });
            var shell = new FixtureShell();
            typeof(Shell).GetProperty(nameof(Shell.Theme))!.SetValue(shell, Theme);
            Cell = shell.Register(new UsageCell(SavedA));
            DraftHost.Owner = this;
            _window = ReactorApp.OpenWindow(new WindowSpec
            {
                Title = "Isolated Copilot Usage fixture", Width = 1180, Height = 900,
                NoActivate = true, ActivateOnOpen = false, ShowInTaskbar = false,
                ShowInSwitcher = false, Style = WindowStyle.None,
            }, () => new DraftHost());
            _window.Show();
            var billboard = new UsageBillboard(SavedA);
            typeof(Billboard).GetProperty("OwnerCell")!
                .SetValue(billboard, Cell);
            var work = Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea;
            var anchor = new BillboardAnchor(new Windows.Graphics.RectInt32(
                work.X + 32, work.Y + work.Height - 48, 100, 40), work);
            _billboard = new(BillboardSession.CreateSpec(billboard.Title, billboard.WidthDip, billboard.HeightDip),
                billboard, Theme, () => anchor, billboard.OnOpened, billboard.OnClosed, Console.WriteLine);
            _billboard.Start(); // Production host preparation; fake source Refresh only.
            _steps.Enqueue(() => Task.Run(() => UsageServiceFixture.RunAsync(Log)));
            Step(CheckInitial);
            Step(CheckCalendar);
            Step(CheckStableDateMeasurement);
            CaptureStep("01-dark-default");
            Step(CheckBalancePointerPaths);
            Step(() => OpenBalanceTip());
            CaptureStep("01a-dark-hover-label");
            CaptureStep("01c-dark-balance-tooltip", tooltip: true);
            Step(() =>
            {
                Require(_balanceOpenEvents == 1, "native popup did not open exactly once after production enter");
                _balanceController!.Exit(new Point(20, 12));
                _balanceController.Enter(new Point(60, 12));
            });
            Step(() => Require(_balanceOpenEvents == 1 && _balanceCloseEvents == 0 && _openTip!.IsOpen,
                "loaded popup flickered across child traversal"));
            Step(() => CloseTip());
            Step(() => Require(!_observedBalanceTip!.IsOpen && _balanceCloseEvents == 1 &&
                ToolTipService.GetToolTip(Balance) is null &&
                ((Microsoft.UI.Xaml.Controls.Border)Balance).BorderBrush is null,
                "native popup reopened after exit or retained hover state"));
            Step(() =>
            {
                _window.NativeWindow.AppWindow.Resize(new Windows.Graphics.SizeInt32(1380, 900));
            });
            Step(() =>
            {
                CheckCalendar();
                Require(Math.Abs(CalendarGrid.ActualWidth - _calendarWidth) < .1, "calendar stretched with parent growth");
                OpenDateTip(new(2026, 8, 30));
            });
            CaptureStep("01d-disabled-date-tooltip", tooltip: true);
            Step(() => CloseTip());
            Step(() =>
            {
                Require(_billboard.State == BillboardSessionState.Visible, "production billboard did not complete preparation");
                var root = _billboardWindow.NativeWindow.Content;
                var texts = Descendants<XamlText>(root).Select(t => t.Text).ToArray();
                Require(texts.Contains("Copilot Usage") && texts.Contains("Credits") &&
                    texts.Count(t => t == "Used Percentage") == 1 && !texts.Contains("Used percentage") &&
                    texts.Count(t => t == "History") == 1 &&
                    Array.IndexOf(texts, "History") > Array.IndexOf(texts, "Used Percentage"),
                    "billboard titles/card order or duplicate row");
                CheckUsageBillboardHeader("fixture-account");
                var plots = Descendants<Microsoft.UI.Xaml.Controls.Border>(root)
                    .Where(t => AutomationProperties.GetAutomationId(t).StartsWith("UsageHistory-"))
                    .ToArray();
                Require(plots.Length == 20 &&
                    AutomationProperties.GetAutomationId(plots[^1]) == "UsageHistory-2026-09-10" &&
                    AutomationProperties.GetAutomationId(plots[0]) == "UsageHistory-2026-08-22",
                    "most-recent page must contain 20 consecutive days ending with today");
                var estimate = plots.Single(t =>
                    AutomationProperties.GetAutomationId(t) == "UsageHistory-2026-09-09");
                Require(AutomationProperties.GetName(estimate)
                        .Contains("September 9, 2026 Wednesday Estimated 10.0 Credits used (?)") &&
                    HistoryTipText(estimate) ==
                        "September 9, 2026\nWednesday\nEstimated 10.0 Credits used (?)\nDay start: 20.0 Credits (estimated)" &&
                    Descendants<XamlText>(estimate).Any(t => t.Text == "?") &&
                    ((SolidColorBrush)Descendants<Microsoft.UI.Xaml.Controls.Border>(estimate)
                        .Single(t => t.Width == 12 &&
                            t.VerticalAlignment == VerticalAlignment.Bottom).Background).Color ==
                    UsageHistoryPalette.Estimate(true),
                    "estimated bar lacks weekday tooltip, marker or yellow fill");
                Require(AutomationProperties.GetName(plots.Single(t =>
                        AutomationProperties.GetAutomationId(t) == "UsageHistory-2026-09-10"))
                    .Contains("4 Credits used"), "today's latest sample is not rendered");
                var emptyDay = plots.Single(t => AutomationProperties.GetAutomationId(t) ==
                    "UsageHistory-2026-09-05");
                Require(emptyDay.ActualHeight >= 96 &&
                    emptyDay.Background is SolidColorBrush { Color.A: 0 } &&
                    HistoryTipText(emptyDay) ==
                        "September 5, 2026\nSaturday\nNo usage data\nDay start: Unavailable" &&
                    Descendants<XamlText>(emptyDay).All(text => ToolTipService.GetToolTip(text) is null),
                    "empty day's whole column must share one hit target and multiline tooltip");
                var zeroDay = plots.Single(t => AutomationProperties.GetAutomationId(t) ==
                    "UsageHistory-2026-09-06");
                Require(zeroDay.ActualHeight == emptyDay.ActualHeight &&
                    HistoryTipText(zeroDay) ==
                        "September 6, 2026\nSunday\n0 Credits used\nDay start: 5 Credits" &&
                    Descendants<Microsoft.UI.Xaml.Controls.Border>(zeroDay)
                        .Single(border => border.Width == 12).Height == 3,
                    "zero usage must retain the full-height hover target");
                var green = plots.Single(t => AutomationProperties.GetAutomationId(t) ==
                    "UsageHistory-2026-09-08");
                var red = plots.Single(t => AutomationProperties.GetAutomationId(t) ==
                    "UsageHistory-2026-09-07");
                var greenFill = Descendants<Microsoft.UI.Xaml.Controls.Border>(green).Single(t => t.Width == 12);
                var redFill = Descendants<Microsoft.UI.Xaml.Controls.Border>(red).Single(t => t.Width == 12);
                var todayFill = Descendants<Microsoft.UI.Xaml.Controls.Border>(plots[^1]).Single(t => t.Width == 12);
                Require(Math.Abs(greenFill.Height - 48) < .1 &&
                    Math.Abs(redFill.Height - 96) < .1 &&
                    Math.Abs(todayFill.Height - 38.4) < .1 &&
                    ((SolidColorBrush)greenFill.Background).Color == UsageTint.ColorFor(6, true) &&
                    ((SolidColorBrush)redFill.Background).Color == UsageTint.ColorFor(-6, true),
                    "bar heights or 5%/10% color endpoints are wrong");
                CheckWeekdayIcons(root, dark: true, highContrast: false);
                Require(Descendants<XamlText>(root).Any(t => t.Text == "Sep 1") &&
                    !texts.Any(t => t.Contains("Color: 0%")),
                    "weekday symbols/date markers or chart-only presentation missing");
                var marker = Descendants<XamlText>(root).Single(t => t.Text == "Sep 1");
                var sepFirst = plots.Single(t => AutomationProperties.GetAutomationId(t) ==
                    "UsageHistory-2026-09-01");
                var dateMarker = Descendants<UsageHistoryDateMarker>(sepFirst).Single();
                var dateTick = dateMarker.Tick;
                var labelCenter = marker.TransformToVisual(root)
                    .TransformPoint(new Point(marker.ActualWidth / 2, 0)).X;
                var tickCenter = dateTick.TransformToVisual(root).TransformPoint(new Point(1, 0)).X;
                Require(ReferenceEquals(marker, dateMarker.Label) &&
                    dateMarker.ActualWidth >= 18 && dateMarker.ActualWidth <= 20 &&
                    ToolTipService.GetToolTip(marker) is null &&
                    Math.Abs(labelCenter - tickCenter) < 1,
                    $"date label and tick must align within the shared day's hover region: label={labelCenter}, tick={tickCenter}, actual width={marker.ActualWidth}, marker width={dateMarker.ActualWidth}, tooltip={ToolTipService.GetToolTip(marker)}");
                var pager = Descendants<PipsPager>(root).Single(p =>
                    AutomationProperties.GetAutomationId(p) == "UsageHistoryPager");
                Require(pager.NumberOfPages == 3 && pager.SelectedPageIndex == 2 &&
                    pager.PreviousButtonVisibility == PipsPagerButtonVisibility.Visible &&
                    pager.NextButtonVisibility == PipsPagerButtonVisibility.Visible,
                    "native PipsPager must open on the newest of three pages");
                var chart = Descendants<ScrollViewer>(root).Single(s =>
                    AutomationProperties.GetAutomationId(s) == "UsageHistoryChartScroller");
                Require(chart.ScrollableWidth < 1,
                    $"20 bars do not fit the billboard width: extent={chart.ExtentWidth}, viewport={chart.ViewportWidth}, overflow={chart.ScrollableWidth}");
                CheckTodayMarker(root, chart, plots);
                CheckHistoryPagerPlacement(root, chart);
                CheckHistoryPage(40, 2);
                var scroll = Descendants<ScrollViewer>(root).First();
                scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
            });
            CaptureStep("01b-production-billboard", billboard: true);
            Step(() => _source.Publish(_source.State with
            {
                Account = new("another-login", "github.com", "fake"),
            }));
            Step(() => CheckUsageBillboardHeader("another-login"));
            var longLogin = new string('x', 80);
            Step(() => _source.Publish(_source.State with
            {
                Account = new(longLogin, "github.com", "fake"),
            }));
            Step(() => CheckUsageBillboardHeader(longLogin));
            Step(() => _source.Publish(_source.State with { Account = null }));
            Step(() => CheckUsageBillboardHeader(null));
            Step(() => _source.Publish(_source.State with
            {
                Account = new("fixture-account", "github.com", "fake"),
            }));
            Step(() => CheckUsageBillboardHeader("fixture-account"));
            foreach (var day in new[] { 1, 5, 6, 9, 10 })
            {
                var date = new DateOnly(2026, 9, day);
                Step(() => OpenHistoryHover(date));
                Step(CheckLoadedHistoryHover);
                if (day == 10) CaptureStep("01e-history-hover", billboard: true);
                Step(() => _historyHover!.Cancel());
            }
            Step(() => OpenHistoryHover(new(2026, 9, 5)));
            Step(() => SelectHistoryPage(1));
            Step(() =>
            {
                Require(!_historyHover!.Tip.IsOpen && _historyHover.Tip.Content is null &&
                    _historyHover.Tip.PlacementTarget is null,
                    "paging did not dispose the hovered column's tooltip");
                _historyHover.Enter(new Point(5, 5));
                Require(!_historyHover.Tip.IsOpen, "disposed history hover reopened after paging");
                CheckHistoryPage(20, 1);
                Require(Descendants<XamlText>(_billboardWindow.NativeWindow.Content)
                        .Any(text => text.Text == "Aug 11") &&
                    Descendants<XamlText>(_billboardWindow.NativeWindow.Content)
                        .Any(text => text.Text == "Aug 21"),
                    "monthly 11th and 21st markers are missing");
                var root = _billboardWindow.NativeWindow.Content;
                Require(Descendants<XamlText>(root).Any(text => text.Text == "30 / 100"),
                    "ready usage value is missing before refresh");
                _usageBillboardGeometry = CaptureUsageBillboardGeometry();
                _source.Publish(_source.State with { IsRefreshing = true });
            });
            Step(() =>
            {
                CheckHistoryPage(20, 1);
                CheckUsageBillboardRefresh(isRefreshing: true);
                _source.Publish(_source.State with { IsRefreshing = false });
                SelectHistoryPage(0);
            });
            Step(() =>
            {
                CheckUsageBillboardRefresh(isRefreshing: false);
                _source.Publish(_readyUsageState with
                {
                    Status = CopilotUsageStatus.Error,
                    Message = "Fixture refresh failure.",
                });
            });
            Step(() =>
            {
                var root = (FrameworkElement)_billboardWindow.NativeWindow.Content;
                root.UpdateLayout();
                var credits = Descendants<Microsoft.UI.Xaml.Controls.Border>(root).Single(element =>
                    AutomationProperties.GetAutomationId(element) == "CopilotUsageCreditsCard");
                var texts = Descendants<XamlText>(root).Select(text => text.Text).ToArray();
                var creditsTitle = Descendants<XamlText>(credits).Single(text => text.Text == "Credits");
                var retry = Descendants<Microsoft.UI.Xaml.Controls.Button>(credits).Single(button =>
                    AutomationProperties.GetAutomationId(button) == "CopilotUsageRetryButton");
                var header = VisualTreeHelper.GetParent(creditsTitle) as Microsoft.UI.Xaml.Controls.Grid
                    ?? throw new InvalidOperationException("credits title row is not a grid");
                var retryRight = retry.TransformToVisual(header)
                    .TransformPoint(new Point(retry.ActualWidth, 0)).X;
                var errorText = Descendants<XamlText>(credits).Single(text =>
                    AutomationProperties.GetAutomationId(text) == "CopilotUsageErrorText");
                Require(!Descendants<FrameworkElement>(root).Any(element =>
                        AutomationProperties.GetAutomationId(element) == "CopilotUsageStatusCard") &&
                    ReferenceEquals(VisualTreeHelper.GetParent(retry), header) &&
                    retry.Content?.ToString() == "Retry" &&
                    Math.Abs(retryRight - header.ActualWidth) < 1.5 &&
                    errorText.Text == "Fixture refresh failure." &&
                    !texts.Contains("Reset time") &&
                    texts.Contains("Used Percentage") &&
                    texts.Contains("History"),
                    $"error must render inline in Credits with top-right Retry while keeping Used Percentage and History: retryRight={retryRight}, headerWidth={header.ActualWidth}");
                _source.Publish(_readyUsageState with
                {
                    Usage = new(_readyUsageState.Usage.PremiumInteractions! with
                    {
                        IsUnlimited = true,
                        EntitlementRequests = -1,
                        UsedPercentage = null,
                    }),
                });
            });
            Step(() =>
            {
                var root = (FrameworkElement)_billboardWindow.NativeWindow.Content;
                root.UpdateLayout();
                var texts = Descendants<XamlText>(root).Select(text => text.Text).ToArray();
                Require(!Descendants<FrameworkElement>(root).Any(element =>
                        AutomationProperties.GetAutomationId(element) == "CopilotUsageStatusCard") &&
                    texts.Contains("30 / Unlimited") &&
                    !texts.Contains("Unlimited entitlement") &&
                    texts.Contains("Used Percentage") &&
                    texts.Contains("History"),
                    "unlimited entitlement must stay inline in Credits without a separate status card");
                CheckUsageBillboardGeometryMatchesBaseline("unlimited");
                _source.Publish(_readyUsageState with { Usage = CopilotUsageSnapshot.Empty });
            });
            Step(() =>
            {
                var root = (FrameworkElement)_billboardWindow.NativeWindow.Content;
                root.UpdateLayout();
                var texts = Descendants<XamlText>(root).Select(text => text.Text).ToArray();
                Require(!Descendants<FrameworkElement>(root).Any(element =>
                        AutomationProperties.GetAutomationId(element) == "CopilotUsageStatusCard") &&
                    texts.Contains("Usage data unavailable") &&
                    texts.Contains("Used Percentage") &&
                    texts.Contains("History"),
                    "unavailable usage must stay inline in Credits without a separate status card");
                CheckUsageBillboardGeometryMatchesBaseline("usage-unavailable");
                _source.Publish(_readyUsageState with
                {
                    Status = CopilotUsageStatus.Unauthenticated,
                    Usage = CopilotUsageSnapshot.Empty,
                    Message = "Sign in to view Copilot usage.",
                });
            });
            Step(() =>
            {
                CheckExclusiveStatusCardBelowCredits("Not signed in", "Sign in to view Copilot usage.");
                _source.Publish(_readyUsageState with
                {
                    Status = CopilotUsageStatus.Loading,
                    Usage = CopilotUsageSnapshot.Empty,
                    IsRefreshing = true,
                });
            });
            Step(() =>
            {
                CheckExclusiveStatusCardBelowCredits(
                    "Loading usage",
                    "Checking the Copilot account and its current entitlements.");
                _source.Publish(_readyUsageState);
            });
            Step(() =>
            {
                typeof(UsageBillboard)
                    .GetField("s_measuredLowerContentHeightDip",
                        BindingFlags.Static | BindingFlags.NonPublic)!
                    .SetValue(null, null);
                var coldSource = new FakeSource(new(
                    CopilotUsageStatus.Unauthenticated, null, CopilotUsageSnapshot.Empty,
                    "Sign in to view Copilot usage.", false, false, null));
                _coldModel = new CopilotUsageModel(coldSource, Saved,
                    message => throw new InvalidOperationException(message), action => action(),
                    () => Now, () => _zone, observeClock: false);
                var coldBillboard = new UsageBillboard(_coldModel);
                typeof(Billboard).GetProperty("OwnerCell")!
                    .SetValue(coldBillboard, Cell);
                var work = Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea;
                var anchor = new BillboardAnchor(new Windows.Graphics.RectInt32(
                    work.X + 32, work.Y + work.Height - 48, 100, 40), work);
                _coldBillboard = new(
                    BillboardSession.CreateSpec(
                        coldBillboard.Title, coldBillboard.WidthDip, coldBillboard.HeightDip),
                    coldBillboard, Theme, () => anchor,
                    coldBillboard.OnOpened, coldBillboard.OnClosed, Console.WriteLine);
                _coldBillboard.Start();
            });
            Step(() =>
            {
                Require(_coldBillboard!.State == BillboardSessionState.Visible,
                    "cold-open unauthenticated billboard did not complete preparation");
                var expected = _usageBillboardGeometry
                    ?? throw new InvalidOperationException("usage layout baseline was not captured");
                var coldSize = _coldBillboard.Window!.NativeWindow.AppWindow.Size;
                Require(coldSize.Width == expected.WindowWidth &&
                    coldSize.Height == expected.WindowHeight,
                    $"cold-open unauthenticated billboard size mismatch: expected={expected.WindowWidth}x{expected.WindowHeight}, actual={coldSize.Width}x{coldSize.Height}");
                _coldBillboard.Close();
                _coldBillboard = null;
                _coldModel!.Dispose();
                _coldModel = null;
            });
            Step(() =>
            {
                CheckHistoryPage(0, 0);
                var root = _billboardWindow.NativeWindow.Content;
                var label = Descendants<XamlText>(root).Single(text => text.Text == "Aug 1");
                var chart = Descendants<ScrollViewer>(root).Single(scroll =>
                    AutomationProperties.GetAutomationId(scroll) == "UsageHistoryChartScroller");
                var left = label.TransformToVisual(chart).TransformPoint(new Point(0, 0)).X;
                var edgeMarker = Descendants<UsageHistoryDateMarker>(root)
                    .Single(marker => ReferenceEquals(marker.Label, label));
                var tickCenter = edgeMarker.Tick.TransformToVisual(chart)
                    .TransformPoint(new Point(1, 0)).X;
                Require(left >= -.1 && left + label.ActualWidth <= chart.ViewportWidth + .1 &&
                    left + label.ActualWidth / 2 < tickCenter,
                    $"edge-of-page month/day label clipped outside the chart: left={left}, width={label.ActualWidth}, viewport={chart.ViewportWidth}, tick={tickCenter}, extent={chart.ExtentWidth}");
                SelectHistoryPage(2);
            });
            Step(() => CheckHistoryPage(40, 2));
            foreach (var index in new[] { 1, 2, 0, 2, 1, 0, 2 })
            {
                var page = index;
                Step(() => SelectHistoryPage(page));
                Step(() => CheckHistoryPage(page * 20, page));
            }
            Step(() =>
            {
                var date = new DateOnly(2026, 9, 9);
                SavedA.ApplySettings(SavedA.Schedule.Toggle(date).Write(Saved));
                Require(SavedA.History.Days.Single(day => day.Date == date).Used is null,
                    "history gap did not follow the shell's workday setting");
                SavedA.ApplySettings(Saved);
                _source.Publish(_source.State with
                {
                    History = _source.State.History with { Error = "History fixture: file cannot be saved." },
                });
            });
            Step(() =>
            {
                var root = _billboardWindow.NativeWindow.Content;
                Require(Descendants<XamlText>(root)
                        .Any(text => text.Text == "History fixture: file cannot be saved.") &&
                    Descendants<XamlText>(root).Any(text => text.Text == "Credits"),
                    "history file error suppressed the error card or live Credits");
                CheckTodayMarker(root, Descendants<ScrollViewer>(root).Single(scroll =>
                        AutomationProperties.GetAutomationId(scroll) == "UsageHistoryChartScroller"),
                    Descendants<Microsoft.UI.Xaml.Controls.Border>(root)
                        .Where(border => AutomationProperties.GetAutomationId(border)
                            .StartsWith("UsageHistory-")).ToArray());
                _source.Publish(_source.State with
                {
                    History = _source.State.History with { Error = null },
                });
            });
            var sampledHistory = _source.State.History;
            Step(() => _source.Publish(_source.State with
            {
                History = CopilotUsageHistoryState.Empty,
            }));
            Step(() =>
            {
                var root = _billboardWindow.NativeWindow.Content;
                Require(Descendants<XamlText>(root).Any(text =>
                    text.Text == "No usage history yet. Samples are recorded when Credits refresh."),
                    "empty history message missing");
                CheckTodayMarker(root, Descendants<ScrollViewer>(root).Single(scroll =>
                        AutomationProperties.GetAutomationId(scroll) == "UsageHistoryChartScroller"),
                    Descendants<Microsoft.UI.Xaml.Controls.Border>(root)
                        .Where(border => AutomationProperties.GetAutomationId(border)
                            .StartsWith("UsageHistory-")).ToArray());
            });
            Step(() => _source.Publish(_source.State with { History = sampledHistory }));
            Step(() => CheckHistoryPage(40, 2));
            Step(() => Toggle(new(2026, 9, 10)));
            Step(() =>
            {
                Require(_draftModel!.Pace.TotalWorkdays == 21 && _draftModel.Pace.ElapsedWorkdays == 7,
                    "today draft stats did not update");
                Require(SavedA.Pace.TotalWorkdays == 22 && SavedB.Pace.TotalWorkdays == 22,
                    "draft leaked into saved shell");
                CheckCalendar();
                Require(Math.Abs(CalendarGrid.ActualWidth - _calendarWidth) < .1, "draft toggle resized calendar");
                CheckBalance();
                Toggle(new(2026, 9, 12));
            });
            Step(() =>
            {
                Require(_draftModel!.Pace.TotalWorkdays == 22 && _draftModel.Pace.ElapsedWorkdays == 7,
                    "future workday did not update total independently");
                Invoke("Save draft");
            });
            Step(() =>
            {
                Require(SavedA.Pace.ElapsedWorkdays == 7 && SavedB.Pace.ElapsedWorkdays == 8,
                    "Save did not isolate shell schedule");
                Require(Draft!.Value.GetProperty("unrelated").GetString() == "preserved",
                    "unrelated settings lost");
                Toggle(new(2026, 9, 1));
            });
            Step(() =>
            {
                Require(_draftModel!.Pace.ElapsedWorkdays == 6, "past draft toggle did not update elapsed");
                Invoke("Revert draft");
            });
            Step(() =>
            {
                Require(_draftModel!.Pace.ElapsedWorkdays == 7 && !Dirty, "Revert did not restore saved draft");
                Toggle(new(2026, 9, 2));
            });
            Step(() => { OpenBalanceTip(); Invoke("Discard draft"); });
            Step(() =>
            {
                Require(_source.Subscribers == 2, $"unmounted configuration retained source subscription: {_source.Subscribers}");
                Require(!Dirty && SavedA.Pace.ElapsedWorkdays == 7, "discard changed saved runtime");
                Require(!_openTip!.IsOpen && _openTip.Content is null, "first editor unmount leaked tooltip");
                CloseTip();
                Invoke("Reopen editor");
            });
            Step(() =>
            {
                Require(_source.Subscribers == 3, "reopen did not own exactly one model");
                Dark = false; Theme.Set(false); Changed?.Invoke();
            });
            CaptureStep("02-light-saved");
            CaptureStep("02c-light-history-billboard", billboard: true);
            Step(() =>
            {
                CheckCalendar(); CheckBalance();
                CheckWeekdayIcons(_billboardWindow.NativeWindow.Content, dark: false, highContrast: false);
                var missing = HistoryBar(new(2026, 9, 5));
                var zero = HistoryBar(new(2026, 9, 6));
                Require(missing.Background is SolidColorBrush { Color: var missingColor } &&
                    missingColor == UsageHistoryPalette.NoSample(false) &&
                    zero.Background is SolidColorBrush { Color: var zeroColor } &&
                    zeroColor == UsageHistoryPalette.ColorFor(0, false),
                    "light theme lost the distinct missing and zero-use bars");
                OpenBalanceTip();
            });
            CaptureStep("02b-light-balance-tooltip", tooltip: true);
            Step(() => CloseTip());
            Step(() => CheckTint());
            Step(() => { OpenBalanceTip(); Theme.Set(true); }); // No parent render: Settings theme subscription must drive the row.
            Step(() =>
            {
                CheckBalance();
                Require(_openTip!.IsOpen && ReferenceEquals(_openTip, UsageBalanceTooltip.For((Microsoft.UI.Xaml.Controls.Border)Balance).Tip),
                    "theme reconciliation replaced/closed live tooltip");
                CheckTooltipPalette(true, false);
                CheckWeekdayIcons(_billboardWindow.NativeWindow.Content, dark: true, highContrast: false);
                Theme.Set(false);
            });
            Step(() => { CheckBalance(); CheckTooltipPalette(false, false); CloseTip(); });
            Step(() => CheckAxis(0, 0));
            CaptureStep("03-axis-zero");
            Step(() => CheckAxis(100, 100));
            CaptureStep("04-axis-hundred");
            Step(() => CheckAxis(0, 100));
            Step(() => CheckAxis(100, 0));
            Step(() => CheckAxis(33.333, 66.667));
            Step(() =>
            {
                var axis = Find<UsageAxis>().Single();
                axis.UsedLabel.FontSize = axis.WorkdayLabel.FontSize = 27;
                CheckAxis(100, 100, longLabel: true);
            });
            CaptureStep("05-scaled-text-long-label");
            Step(() =>
            {
                // Outside OS High Contrast these WinUI resources can both be
                // magenta sentinels. Substitute a BLACK/WHITE system-palette
                // fixture in this process only; restore it after this branch.
                _originalResources = Application.Current.Resources;
                var resources = new ResourceDictionary();
                resources.MergedDictionaries.Add(_originalResources);
                resources["SystemColorWindowTextColorBrush"] = new SolidColorBrush(Microsoft.UI.Colors.White);
                resources["SystemColorWindowColorBrush"] = new SolidColorBrush(Microsoft.UI.Colors.Black);
                Application.Current.Resources = resources;
                HighContrast = true; Changed?.Invoke();
            });
            Step(() =>
            {
                var brush = UsageTint.BrushFor(-6, true, true);
                Require(ReferenceEquals(brush, UsageTint.SystemBrush("SystemColorWindowTextColorBrush")),
                    "HC ramp did not use system foreground");
                var row = Find<FrameworkElement>().Single(e =>
                    AutomationProperties.GetAutomationId(e) == "FixtureHighContrastBalance");
                Require(ReferenceEquals(Descendants<XamlText>(row).First().Foreground, brush) &&
                    ReferenceEquals(Descendants<BitmapIcon>(row).Single().Foreground, brush),
                    "HC balance pulse/text did not use the same system foreground");
                OpenBalanceTip(row);
                CheckTooltipPalette(Dark, true);
                Require(((Microsoft.UI.Xaml.Controls.Border)row).BorderThickness.Left == 2 &&
                    ReferenceEquals(((Microsoft.UI.Xaml.Controls.Border)row).BorderBrush, brush),
                    "HC hover border not a reserved system-color border");
                var hcEstimate = Find<Microsoft.UI.Xaml.Controls.Border>().Single(t =>
                    AutomationProperties.GetAutomationId(t) == "UsageHistory-2026-09-09");
                Require(ReferenceEquals(Descendants<Microsoft.UI.Xaml.Controls.Border>(hcEstimate)
                        .Single(t => t.Width == 12 &&
                            t.VerticalAlignment == VerticalAlignment.Bottom).Background,
                    UsageTint.SystemBrush("SystemColorWindowTextColorBrush")) &&
                    Descendants<XamlText>(hcEstimate).Any(t => t.Text == "?"),
                    "HC history estimate relies on yellow alone");
                Require(ReferenceEquals(HistoryBar(Root, new(2026, 9, 5)).Background,
                    UsageTint.SystemBrush("SystemColorWindowTextColorBrush")),
                    "HC missing-day placeholder must use the system foreground");
                CheckWeekdayIcons(Root, Dark, highContrast: true);
                CheckAxis(100, 100);
            });
            CaptureStep("06b-system-color-tooltip", tooltip: true);
            Step(() => CloseTip());
            CaptureStep("06-system-color-branch");
            Step(() =>
            {
                HighContrast = false;
                Application.Current.Resources = _originalResources!;
                _source.Publish(_source.State with { Usage = new(_source.State.Usage.PremiumInteractions! with { UsedPercentage = 0 }) });
                Changed?.Invoke();
            });
            Step(() =>
            {
                Require(SavedA.Pace.BalanceText == "You have a surplus of 7 days’ worth of credits.", "surplus label must retain integer beyond six");
                CheckRenderedTint();
                CheckTrayStylePicker(CopilotUsageTrayStyle.Pulse, Theme.IsDark, false);
                var emojiRadio = Find<RadioButton>().Single(r =>
                    AutomationProperties.GetAutomationId(r) == "UsageTrayStyleEmoji");
                emojiRadio.IsChecked = true;
            });
            Step(() =>
            {
                Require(Dirty && SavedA.Schedule.TrayStyle == CopilotUsageTrayStyle.Pulse,
                    "selecting Emoji radio must update draft before Save");
                CheckTrayStylePicker(CopilotUsageTrayStyle.Emoji, Theme.IsDark, false);
                Save();
            });
            Step(() =>
            {
                Require(!Dirty && SavedA.Schedule.TrayStyle == CopilotUsageTrayStyle.Emoji,
                    "saving Emoji radio did not apply to tray cell");
                CheckCellLayout();
                CheckRenderedTint();
            });
            CaptureStep("07-surplus-emoji");
            Step(() =>
            {
                var pulseRadio = Find<RadioButton>().Single(r =>
                    AutomationProperties.GetAutomationId(r) == "UsageTrayStylePulse");
                pulseRadio.IsChecked = true;
            });
            Step(() =>
            {
                Require(Dirty && SavedA.Schedule.TrayStyle == CopilotUsageTrayStyle.Emoji,
                    "selecting Pulse radio must stay in draft until Save");
                Revert();
            });
            Step(() =>
            {
                Require(!Dirty && SavedA.Schedule.TrayStyle == CopilotUsageTrayStyle.Emoji,
                    "reverting tray style draft did not keep saved Emoji");
                var pulseRadio = Find<RadioButton>().Single(r =>
                    AutomationProperties.GetAutomationId(r) == "UsageTrayStylePulse");
                pulseRadio.IsChecked = true;
            });
            Step(() => Save());
            Step(() =>
            {
                Require(SavedA.Schedule.TrayStyle == CopilotUsageTrayStyle.Pulse,
                    "saving Pulse radio did not restore pulse tray cell");
                CheckCellLayout();
                CheckRenderedTint();
            });
            CaptureStep("07-surplus-green");
            Step(() =>
            {
                _source.Publish(_source.State with { Usage = new(_source.State.Usage.PremiumInteractions! with { UsedPercentage = 100 }) });
                Changed?.Invoke();
            });
            Step(() =>
            {
                Require(SavedA.Pace.BalanceText == "You’re over budget by 15 days’ worth of credits.", "debt label must retain integer beyond six");
                CheckRenderedTint();
            });
            CaptureStep("08-debt-red");
            Step(() =>
            {
                _source.Publish(_source.State with
                {
                    Usage = new(_source.State.Usage.PremiumInteractions! with
                    {
                        UsedPercentage = SavedA.Pace.ElapsedWorkdays * 100d / SavedA.Pace.TotalWorkdays,
                    }),
                });
                Changed?.Invoke();
            });
            Step(() =>
            {
                Require(SavedA.Pace.RoundedBalance == 0, "on-track scenario must round to zero");
                CheckRenderedTint();
                CheckBalance();
            });
            CaptureStep("08f-on-track-light");
            Step(() => { Dark = true; Theme.Set(true); Changed?.Invoke(); });
            Step(() => { CheckRenderedTint(); CheckBalance(); });
            CaptureStep("08g-on-track-dark");
            Step(() =>
            {
                Dark = false; Theme.Set(false);
                _source.Publish(_source.State with
                {
                    Usage = new(_source.State.Usage.PremiumInteractions! with { UsedPercentage = 100 }),
                });
                Changed?.Invoke();
            });
            Step(() => _window.NativeWindow.AppWindow.Resize(new Windows.Graphics.SizeInt32(620, 900)));
            Step(() =>
            {
                CheckBalanceWidth();
                Require(CalendarScroller.ScrollableWidth > 0, "narrow calendar lost horizontal scrolling");
                OpenBalanceTip();
                Require(((FrameworkElement)_openTip!.Content).ActualWidth < 720, "narrow tooltip not constrained");
                Require(_openTip.ActualWidth <= Root.XamlRoot.Size.Width - 31, "narrow tooltip escapes window");
            });
            CaptureStep("08b-narrow-tooltip", tooltip: true);
            CaptureStep("08c-narrow-label");
            Step(() =>
            {
                var width = CalendarGrid.ActualWidth;
                foreach (var text in Descendants<XamlText>(Balance)) text.FontSize = 35;
                Root.UpdateLayout();
                CheckBalanceWidth();
                Require(Math.Abs(CalendarGrid.ActualWidth - width) < .1, "long scaled sentence widened date columns");
                Require(Balance.ActualHeight > 80, "scaled balance sentence did not wrap in narrow viewport");
            });
            CaptureStep("08e-narrow-scaled-label");
            Step(() =>
            {
                CloseTip();
                foreach (var text in Descendants<XamlText>(Balance)) text.FontSize = 14;
                _window.NativeWindow.AppWindow.Resize(new Windows.Graphics.SizeInt32(1380, 900));
            });
            Step(() =>
            {
                OpenBalanceTip();
                foreach (var text in Descendants<XamlText>((FrameworkElement)_openTip!.Content)) text.FontSize = 28;
                Root.UpdateLayout();
            });
            Step(() =>
            {
                ((FrameworkElement)_openTip!.Content).UpdateLayout();
                Require(Math.Abs(((FrameworkElement)_openTip.Content).ActualWidth - 600) < .1,
                    "scaled tooltip lost target width");
                foreach (var text in Descendants<XamlText>((FrameworkElement)_openTip.Content))
                    Require(!text.IsTextTrimmed && text.DesiredSize.Height <= Math.Ceiling(text.ActualHeight),
                        $"scaled tooltip text clipped: {text.Text}, desired={text.DesiredSize}, actual={text.ActualWidth}x{text.ActualHeight}");
            });
            CaptureStep("08d-scaled-tooltip", tooltip: true);
            Step(() =>
            {
                var palette = Descendants<UsagePalettePreview>((FrameworkElement)_openTip!.Content).Single();
                palette.Width = 100;
                ((FrameworkElement)_openTip.Content).UpdateLayout();
                var text = Descendants<XamlText>(palette).Single();
                var bounds = text.TransformToVisual(palette).TransformBounds(
                    new Rect(0, 0, text.ActualWidth, text.ActualHeight));
                Require(text.Inlines.Count == 13 && bounds.Width > 0 && bounds.Right <= 100.1 &&
                    bounds.Bottom <= palette.ActualHeight + .1, "scaled narrow preview lost colors");
                palette.ClearValue(FrameworkElement.WidthProperty);
            });
            Step(CloseTip);
            Step(() =>
            {
                foreach (var button in CalendarButtons) button.FontSize = 28;
                foreach (var text in Descendants<XamlText>(Balance)) text.FontSize = 28;
                Root.UpdateLayout();
                Require(CalendarGrid.ActualWidth > _calendarWidth, "scaled date typography did not grow measured columns");
                CheckBalanceWidth();
                foreach (var button in CalendarButtons)
                {
                    var content = (UsageDateContent)button.Content;
                    foreach (var text in new[] { content.DateLabel, content.TemporalLabel })
                    {
                        Require(text.ActualWidth <= button.ActualWidth + .1, "scaled calendar label escapes its column");
                        Require(!text.IsTextTrimmed, "scaled date text was trimmed");
                        var bottom = text.TransformToVisual(button).TransformPoint(new()).Y + text.ActualHeight;
                        Require(bottom <= button.ActualHeight + .1, "scaled calendar label clips vertically");
                    }
                }
            });
            CaptureStep("09-scaled-calendar");
            Step(() =>
            {
                var scroll = Find<ScrollViewer>().First(s =>
                    AutomationProperties.GetAutomationId(s) != "UsageCalendarScroller");
                scroll.ChangeView(null, scroll.ScrollableHeight, null, true);
            });
            CaptureStep("09b-scaled-calendar-bottom");
            Step(() =>
            {
                foreach (var size in new[] { 21d, 35d })
                {
                    foreach (var button in CalendarButtons) button.FontSize = size;
                    Root.UpdateLayout();
                    CheckBalanceWidth();
                    var buttons = CalendarButtons;
                    Require(buttons.All(b => Math.Abs(b.ActualWidth - buttons[0].ActualWidth) < .1),
                        "scaled columns lost equal width");
                    foreach (var button in buttons)
                    {
                        var content = (UsageDateContent)button.Content;
                        Require(content.DateLabel.DesiredSize.Width <= content.ActualWidth + .1 &&
                            content.DateLabel.ActualHeight + content.TemporalLabel.ActualHeight <= content.ActualHeight + .1,
                            "150%/250% font stress clipped a date");
                    }
                    Console.WriteLine($"Calendar font stress: {size / 14:P0}, grid={CalendarGrid.ActualWidth:F2}, cell={buttons[0].ActualWidth:F2}x{buttons[0].ActualHeight:F2}");
                }
                Require(CalendarScroller.ScrollableWidth > 0, "large text overflow is not horizontally reachable");
                CalendarScroller.ChangeView(CalendarScroller.ScrollableWidth, null, null, true);
            });
            CaptureStep("09c-largest-text-scroll-right");
            Step(() =>
            {
                HighContrast = false; Changed?.Invoke();
                _source.Publish(_source.State with { Usage = new(_source.State.Usage.PremiumInteractions! with { ResetIsEstimated = true }) });
            });
            Step(() =>
            {
                Require(!CalendarTexts.Any(t => t.Contains("Estimated cycle") || t.Contains("inferred")),
                    "Config must not show a period explanation");
                Require(!Find<XamlText>().Any(t => t.Text.Contains("Estimated cycle") || t.Text.Contains("Estimated reset")),
                    "Billboard must not show estimated cycle/reset rows");
                var allRest = CopilotUsageSettings.Default;
                foreach (var day in SavedA.Pace.Cycle!.EligibleDays.Where(d => CopilotUsageSettings.DefaultWorkday(d.Date)))
                    allRest = allRest.Toggle(day.Date);
                SavedA.ApplySettings(allRest.Write(null)); Changed?.Invoke();
            });
            Step(() =>
            {
                Require(SavedA.Pace.BalanceText == "No workdays configured", "all-rest comparison false success");
                Require(Find<XamlText>().Any(t => t.Text == "No workdays configured"), "all-rest message not rendered");
                Now = Now.AddDays(1); SavedB.ObserveClock();
                Require(SavedB.Pace.ElapsedWorkdays == 9, "clock did not advance local workday");
                Now = new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.FromHours(8));
                SavedB.ObserveClock();
                Require(SavedB.Pace.UsedPercentage is null && _source.Refreshes > 0, "expired cycle retained Credits comparison");
                OpenBalanceTip();
                _oldBalance = Balance;
                Invoke("Discard draft");
            });
            Step(() =>
            {
                Require(_source.Subscribers == 2, "second draft unmount leaked");
                Require(_openTip is { IsOpen: false }, "rich tooltip remained open after calendar unmount");
                Require(_openTip!.Content is null && _openTip.PlacementTarget is null, "tooltip retains content/owner after unmount");
                _balanceController!.Enter(new Point(10, 10));
                Require(!_openTip.IsOpen, "disposed controller reopened from stale input");
                Require(_oldBalance!.XamlRoot is null || !_oldBalance.IsLoaded, "calendar row retained in visual tree");
                SavedA.Dispose(); SavedB.Dispose();
                Require(_source.Subscribers == 0, "shell models retained fake source");
                _billboard.Close();
                Terminal = true; Changed?.Invoke();
            });
            Step(() =>
            {
                Require(Theme.Subscribers == 0, "cell retained sampled taskbar theme subscription");
                Finish();
            });
            _timer = ReactorApp.UIDispatcher!.CreateTimer();
            _timer.Interval = TimeSpan.FromMilliseconds(500);
            _timer.Tick += async (_, _) =>
            {
                if (_busy || _finished) return;
                _busy = true;
                try { await _steps.Dequeue()(); } catch (Exception ex) { Fail(ex.ToString()); }
                finally { _busy = false; }
            };
            _timer.Start();
        }
        catch (Exception ex) { Fail(ex.ToString()); }
    }

    private void CheckInitial()
    {
        Require(_source.Subscribers == 3, "source subscription count");
        Require(SavedA.Pace.TotalWorkdays == 22 && SavedA.Pace.ElapsedWorkdays == 8, "September baseline");
        var toggles = CalendarButtons;
        Require(toggles.Length == 35, "calendar must contain five complete seven-day rows");
        Require(!toggles[0].IsEnabled && AutomationProperties.GetName(toggles[0]).Contains("Sunday, August 30") &&
            AutomationProperties.GetName(toggles[^1]).Contains("Saturday, October 3"),
            "calendar not Sunday-first with disabled outside dates");
        Require(toggles.Count(t => t.IsEnabled) == 30, "cycle dates incorrect");
        Require(toggles.All(t => !string.IsNullOrEmpty(AutomationProperties.GetName(t))), "calendar date missing accessible name");
        Require(toggles.Where(t => t.IsEnabled).All(t => t.IsTabStop), "enabled date not keyboard accessible");
        Require(AutomationProperties.GetName(DateButton(new(2026, 9, 10))).Contains("Today"), "today not exposed");
        var account = Find<Expander>().Single();
        Require(!account.IsExpanded &&
            Descendants<XamlText>(account).Any(t => t.Text == "Signed in as: fixture-account"),
            "signed-in Account header missing");
        account.IsExpanded = true;
        Root.UpdateLayout();
        Require(!Descendants<Button>(account).Any(b => b.Content?.ToString() == "Login"),
            "Login button visible for signed-in account");
        Require(!Descendants<XamlText>(account).Any(t => t.Text == "Login"),
            "signed-in login value duplicated inside Account details");
        account.IsExpanded = false;
        Root.UpdateLayout();
        Require(!account.IsExpanded, "Account did not collapse");
        account.IsExpanded = true;
        Root.UpdateLayout();
        var before = Draft?.GetRawText();
        try { ((IToggleProvider)new ToggleButtonAutomationPeer(toggles[0]).GetPattern(PatternInterface.Toggle)).Toggle(); }
        catch (ElementNotEnabledException) { }
        catch (COMException exception) when (exception.HResult == unchecked((int)0x80040200)) { }
        Require(before == Draft?.GetRawText(), "outside date accepted automation toggle");
        CheckEmojiMapping();
        CheckTrayStylePicker(CopilotUsageTrayStyle.Pulse, Theme.IsDark, false);
        CheckCellLayout();
        _calendarWidth = CalendarGrid.ActualWidth;
    }

    private void CheckCellLayout()
    {
        var metricsPercent = Descendants<XamlText>(MetricsRoot!).Single(t => t.Text == "100%");
        var usageLabel = Descendants<XamlText>(CellRoot!).Single(t => t.Text.EndsWith('%'));
        var metricsLabel = Descendants<XamlText>(MetricsRoot!).Single(t => t.Text == "CPU");
        var usageGauge = Descendants<ProgressBar>(CellRoot!).Single();
        var metricsGauge = Descendants<ProgressBar>(MetricsRoot!).Single();
        var usageBottom = usageLabel.TransformToVisual(CellRoot).TransformPoint(new()).Y + usageLabel.ActualHeight;
        var metricsBottom = metricsLabel.TransformToVisual(MetricsRoot).TransformPoint(new()).Y + metricsLabel.ActualHeight;
        var usageGaugeY = usageGauge.TransformToVisual(CellRoot).TransformPoint(new()).Y;
        var metricsGaugeY = metricsGauge.TransformToVisual(MetricsRoot).TransformPoint(new()).Y;
        Require(Math.Abs(usageBottom - metricsBottom) < 0.6, $"bottom baseline differs: {usageBottom}/{metricsBottom}");
        Require(Math.Abs(usageGaugeY - metricsGaugeY) < 0.1,
            $"top bar moved relative to the original cell layout: {usageGaugeY:F2}/{metricsGaugeY:F2}");
        if (SavedA.Schedule.TrayStyle == CopilotUsageTrayStyle.Emoji)
        {
            var emoji = Descendants<UsageEmoji>(CellRoot!).Single();
            var emojiText = emoji.EmojiText;
            Require(emoji.ActualWidth >= 32 &&
                Math.Abs(emoji.ActualHeight - metricsPercent.ActualHeight) < 0.1 &&
                emoji.Clip is null &&
                emojiText.FontSize == UsageEmoji.GlyphFontSize &&
                emojiText.FontFamily.Source == "Segoe UI Emoji",
                $"tray emoji does not fit the original icon slot: {emoji.ActualWidth:F2}x{emoji.ActualHeight:F2} DIP");
            Console.WriteLine($"Cell (Emoji): slot {emoji.ActualWidth:F2}x{emoji.ActualHeight:F2} DIP, glyph {emojiText.ActualWidth:F2}x{emojiText.ActualHeight:F2} DIP; top bars Usage={usageGaugeY:F2}, Metrics={metricsGaugeY:F2}; bottoms Usage={usageBottom:F2}, Metrics={metricsBottom:F2}. RasterizationScale={Root.XamlRoot.RasterizationScale}");
        }
        else
        {
            var pulse = Descendants<UsagePulse>(CellRoot!).Single();
            Require(pulse.VisibleBounds.Height > 12, "pulse not enlarged above original 7.68 DIP visible height");
            Console.WriteLine($"Cell (Pulse): visible pulse {pulse.VisibleBounds.Width:F2}x{pulse.VisibleBounds.Height:F2} DIP; top bars Usage={usageGaugeY:F2}, Metrics={metricsGaugeY:F2}; bottoms Usage={usageBottom:F2}, Metrics={metricsBottom:F2}. RasterizationScale={Root.XamlRoot.RasterizationScale}");
        }
        Require(usageBottom <= 48, "usage baseline clips outside taskbar slot");
        Require(usageGauge.ActualHeight == 3, "top gauge not 3 DIP");
    }

    private void CheckTrayStylePicker(CopilotUsageTrayStyle expectedStyle, bool dark, bool highContrast)
    {
        var pulseRadio = Find<RadioButton>().Single(r =>
            AutomationProperties.GetAutomationId(r) == "UsageTrayStylePulse");
        var emojiRadio = Find<RadioButton>().Single(r =>
            AutomationProperties.GetAutomationId(r) == "UsageTrayStyleEmoji");
        Require(pulseRadio.IsChecked == (expectedStyle == CopilotUsageTrayStyle.Pulse) &&
            emojiRadio.IsChecked == (expectedStyle == CopilotUsageTrayStyle.Emoji),
            "tray style radio checked state does not match draft");
        var pulsePreview = Descendants<UsageTrayPulsePreview>(pulseRadio).Single();
        Require(pulsePreview.Items.Count == 13, "pulse preview must show all 13 levels from -6 to +6");
        for (var i = 0; i < 13; i++)
        {
            var (pulse, balance) = pulsePreview.Items[i];
            Require(balance == i - 6, "pulse preview must be ordered from -6 to +6");
            var icon = Descendants<BitmapIcon>(pulse).Single();
            var expected = UsageTint.BrushFor(balance, dark, highContrast);
            if (highContrast)
                Require(ReferenceEquals(icon.Foreground, expected), "HC pulse preview must use system brush");
            else
                Require(((SolidColorBrush)icon.Foreground).Color == ((SolidColorBrush)expected).Color,
                    $"pulse preview tint wrong at balance {balance}");
        }
        var emojiPreview = Descendants<UsageTrayEmojiPreview>(emojiRadio).Single();
        Require(emojiPreview.Items.Count == 13, "emoji preview must show all 13 levels from -6 to +6");
        for (var i = 0; i < 13; i++)
        {
            var (text, balance) = emojiPreview.Items[i];
            Require(balance == i - 6 && text.Text == UsageBalanceEmoji.For(balance) &&
                text.FontSize == UsageEmoji.GlyphFontSize &&
                text.FontFamily.Source == "Segoe UI Emoji",
                $"emoji preview wrong at balance {balance}");
        }
        Require(pulsePreview.ActualWidth > 0 && emojiPreview.ActualWidth > 0 &&
            pulsePreview.ActualHeight < 48 && emojiPreview.ActualHeight < 48,
            "tray style preview must stay on a single row");
        var calendar = Find<FrameworkElement>().Single(e =>
            AutomationProperties.GetAutomationId(e) == "UsageCalendarSection");
        var picker = Find<FrameworkElement>().Single(e =>
            AutomationProperties.GetAutomationId(e) == "UsageTrayStyleSection");
        var calendarBottom = calendar.TransformToVisual(Root).TransformPoint(new()).Y + calendar.ActualHeight;
        var pickerTop = picker.TransformToVisual(Root).TransformPoint(new()).Y;
        Require(pickerTop >= calendarBottom - 0.1,
            $"tray indicator picker must appear below the calendar: pickerTop={pickerTop:F2}, calendarBottom={calendarBottom:F2}");
    }

    private void CheckEmojiMapping()
    {
        var expected = new[] { "😭", "😢", "😢", "☹️", "☹️", "😑", "😐",
            "😏", "😊", "😊", "😄", "😄", "😆" };
        for (var balance = -6; balance <= 6; balance++)
            Require(UsageBalanceEmoji.For(balance) == expected[balance + 6],
                $"balance {balance} has the wrong tray emoji");
        Require(UsageBalanceEmoji.For(-20) == expected[0] &&
            UsageBalanceEmoji.For(20) == expected[^1], "tray emoji must saturate outside ±6");
        Require(UsageBalanceEmoji.For(null) == "?", "unavailable balance must not appear on track");
    }

    private Microsoft.UI.Xaml.Controls.Grid CalendarGrid => Find<Microsoft.UI.Xaml.Controls.Grid>()
        .Single(g => AutomationProperties.GetAutomationId(g) == "UsageCalendarGrid");
    private ScrollViewer CalendarScroller => Find<ScrollViewer>()
        .Single(g => AutomationProperties.GetAutomationId(g) == "UsageCalendarScroller");
    private FrameworkElement CalendarSection => Find<FrameworkElement>()
        .Single(g => AutomationProperties.GetAutomationId(g) == "UsageCalendarSection");
    private FrameworkElement Balance => Find<FrameworkElement>()
        .Single(e => AutomationProperties.GetAutomationId(e) == "UsageCalendarBalance");
    private string[] CalendarTexts => Descendants<XamlText>(CalendarSection).Select(t => t.Text).ToArray();

    private void CheckStableDateMeasurement()
    {
        var content = (UsageDateContent)DateButton(new(2026, 9, 10)).Content;
        foreach (var label in new[] { "May 31", "Sep 30", "Nov 30", "Dec 31", "Jan 1" })
        {
            foreach (var temporal in new[] { "", "✓", "Today" })
            {
                content.Update(label, temporal);
                Root.UpdateLayout();
                Require(Math.Abs(CalendarGrid.ActualWidth - _calendarWidth) < .1,
                    "month/date/temporal label changed the stable calendar width");
                Require(content.DateLabel.DesiredSize.Width <= content.ActualWidth + .1,
                    "long month/date label clipped");
            }
        }
        content.Update("Sep 10", "Today");
        Root.UpdateLayout();
    }

    private void CheckCalendar()
    {
        var texts = CalendarTexts;
        var pace = _draftModel!.Pace;
        Require(texts[0] == "Workday calendar" &&
            texts[1] == "This period: Sep 1, 2026 - Sep 30, 2026" &&
            texts[2] == pace.BalanceText &&
            texts[3] == $"{pace.TotalWorkdays} total workdays · {pace.ElapsedWorkdays} elapsed through today",
            "Config header ordering/text incorrect");
        Require(texts.Skip(4).Take(7).SequenceEqual(new[] { "Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat" }),
            "weekday headings not Sunday first");
        Require(!texts.Any(t => t.Contains("assumption") || t.Contains("inferred") || t.Contains("Estimated cycle") ||
            t.Contains("counts as a full") || t.Contains("cumulative") || t.Contains("by default") ||
            t is "Work" or "Rest" or "Outside cycle"), "removed Config explanation or state label visible");
        var buttons = CalendarButtons;
        Require(buttons.All(b => Math.Abs(b.ActualWidth - buttons[0].ActualWidth) < .1), "calendar columns unequal");
        Require(CalendarGrid.ActualWidth < CalendarSection.ActualWidth - 16,
            "calendar not compact relative to parent");
        Require(Math.Abs(CalendarGrid.TransformToVisual(CalendarSection).TransformPoint(new()).X) < .1,
            "calendar not left aligned");
        double? lineHeight = null;
        foreach (var day in _draftModel!.Pace.Cycle!.Days)
        {
            var button = DateButton(day.Date);
            var content = (UsageDateContent)button.Content;
            Require(content.Children.Count == 2, "calendar date must have exactly two text lines");
            Require(content.DateLabel.Text == day.Date.ToString("MMM d", System.Globalization.CultureInfo.GetCultureInfo("en-US")),
                "date must retain month and day");
            Require(content.TemporalLabel.Text == (day.Date < _draftModel.Pace.Today ? "✓" :
                day.Date == _draftModel.Pace.Today ? "Today" : ""), "incorrect temporal line including outside/weekend dates");
            var reserved = content.TemporalLabel.ActualHeight;
            lineHeight ??= reserved;
            Require(reserved > 0 && Math.Abs(reserved - lineHeight.Value) < .1, "blank temporal line not reserved consistently");
            Require(!content.DateLabel.IsTextTrimmed && content.DateLabel.DesiredSize.Width <= content.ActualWidth + .1,
                "calendar date clipped");
            Require(button.IsChecked == (day.IsEligible && day.IsWorkday), "native toggle highlight incorrect");
            var tip = ToolTipService.GetToolTip(button.Parent);
            var tipText = tip is ToolTip tooltip ? tooltip.Content?.ToString() : tip?.ToString();
            Require(tipText?.Contains(day.IsWorkday ? "Workday" : "Not a workday") == true &&
                tipText.Contains(day.Date.ToString("MMMM d, yyyy", System.Globalization.CultureInfo.GetCultureInfo("en-US"))),
                "date tooltip missing full date/workday state");
            Require(day.IsEligible || tipText!.Contains("Outside this period, cannot be changed"),
                "outside date tooltip qualification absent");
        }
        Console.WriteLine($"Calendar: width={CalendarGrid.ActualWidth:F2}, cell={buttons[0].ActualWidth:F2}x{buttons[0].ActualHeight:F2}, temporal={lineHeight:F2}.");
        CheckBalance();
    }

    private void CheckBalance()
    {
        var texts = Descendants<XamlText>(Balance).ToArray();
        Require(texts.Length == 2 && texts[0].Text == _draftModel!.Pace.BalanceText &&
            texts[1].Text == $"{_draftModel.Pace.TotalWorkdays} total workdays · {_draftModel.Pace.ElapsedWorkdays} elapsed through today",
            "balance row not using shared draft sentence");
        Require(texts.Take(1).All(t => ((SolidColorBrush)t.Foreground).Color ==
            UsageTint.ColorFor(_draftModel!.Pace.RoundedBalance, Theme.IsDark)), "draft tint or effective Settings theme incorrect");
        CheckLeadingPulse(Balance, texts[0], _draftModel!.Pace.RoundedBalance);
        Require(AutomationProperties.GetHelpText(Balance) == UsageCalendarView.BalanceHelp, "balance accessible help absent");
        CheckBalanceWidth();
        var origin = Balance.TransformToVisual(Root).TransformPoint(new());
        foreach (var x in new[] { 2d, texts[0].ActualWidth + 4, Balance.ActualWidth - 2 })
            Require(VisualTreeHelper.FindElementsInHostCoordinates(new Point(origin.X + x, origin.Y + 2), Root)
                .Contains(Balance), "balance row gap/circle/end not hit-testable");
    }

    private void CheckBalanceWidth()
    {
        Require(Math.Abs(Balance.ActualWidth - Math.Min(CalendarGrid.ActualWidth, CalendarScroller.ViewportWidth)) < .1,
            $"balance outer width {Balance.ActualWidth:F2} != calendar/viewport {CalendarGrid.ActualWidth:F2}/{CalendarScroller.ViewportWidth:F2}");
        Require(Math.Abs(Balance.TransformToVisual(CalendarSection).TransformPoint(new()).X) < .1,
            "balance left edge differs from calendar");
    }

    private void CheckBalancePointerPaths()
    {
        var row = (Microsoft.UI.Xaml.Controls.Border)Balance;
        var controller = UsageBalanceTooltip.For(row);
        Require(row.BorderBrush is null && row.BorderThickness.Left == 1, "idle border must be invisible but reserved");
        Require(ToolTipService.GetToolTip(row) is null, "balance has duplicate native dwell tooltip");
        var before = (row.ActualWidth, row.ActualHeight, CalendarGrid.TransformToVisual(Root).TransformPoint(new()).Y);
        var texts = Descendants<XamlText>(row).ToArray();
        var origin = row.TransformToVisual(Root).TransformPoint(new());
        var circle = Descendants<UsagePulse>(row).Single().TransformToVisual(row).TransformPoint(new());
        var sentence = texts[0].TransformToVisual(row).TransformPoint(new());
        // Padding/corners, glyph, inter-child gap, sentence and unused tail.
        var points = new[] { new Point(1, 1), new Point(4, row.ActualHeight / 2),
            new Point(circle.X + 2, circle.Y + 2),
            new Point(sentence.X - 4, sentence.Y + 2),
            new Point(sentence.X + 8, sentence.Y + 4),
            new Point(row.ActualWidth - 2, row.ActualHeight - 2) };
        foreach (var point in points)
        {
            var hits = VisualTreeHelper.FindElementsInHostCoordinates(
                new Point(origin.X + point.X, origin.Y + point.Y), Root).ToArray();
            Require(hits.Contains(row) && !hits.OfType<XamlText>().Any(), "rectangle must be one hit target, not child boundaries");
            controller.Enter(point);
            // Deliberately before UpdateLayout, await, timer tick or message pumping.
            Require(controller.Tip.IsOpen && row.BorderBrush is not null, "production enter did not open synchronously");
            controller.Exit(points[2]); // Simulated child-boundary exit inside owner.
            controller.Enter(points[4]);
            Require(controller.Tip.IsOpen, "child transition closed tooltip");
            Root.UpdateLayout();
            Require(before == (row.ActualWidth, row.ActualHeight, CalendarGrid.TransformToVisual(Root).TransformPoint(new()).Y),
                "hover changed label/calendar geometry");
            controller.Exit(new Point(-1, point.Y));
            Require(!controller.Tip.IsOpen && row.BorderBrush is null, "production exit failed to close synchronously");
            Require(ToolTipService.GetToolTip(row) is null, "exit retained native dwell target");
        }
        controller.Enter(points[0]);
        controller.Cancel();
        Require(!controller.Tip.IsOpen && row.BorderBrush is null, "cancel left hover state");
        Console.WriteLine($"Balance pointer paths: {points.Length} hit regions, immediate IsOpen; child traversal stable. No physical pointer injection.");
    }

    private void OpenBalanceTip(FrameworkElement? row = null)
    {
        row ??= Balance;
        _tipOwner = row;
        _balanceController = UsageBalanceTooltip.For((Microsoft.UI.Xaml.Controls.Border)row);
        _openTip = _balanceController.Tip;
        if (!ReferenceEquals(_observedBalanceTip, _openTip))
        {
            if (_observedBalanceTip is not null)
            {
                _observedBalanceTip.Opened -= BalanceOpened;
                _observedBalanceTip.Closed -= BalanceClosed;
            }
            _observedBalanceTip = _openTip;
            _balanceOpenEvents = _balanceCloseEvents = 0;
            _openTip.Opened += BalanceOpened;
            _openTip.Closed += BalanceClosed;
        }
        _balanceController.Enter(new Point(10, 10));
        Require(_openTip.IsOpen, "production enter must set IsOpen synchronously, before layout/timer tick");
        Root.UpdateLayout();
        Require(Math.Abs(_openTip.HorizontalOffset -
            Math.Max(0, (_openTip.ActualWidth - row.ActualWidth) / 2)) < .1,
            "balance tooltip is not horizontally aligned with the label's left edge");
        var content = (FrameworkElement)_openTip.Content;
        var body = (StackPanel)((ScrollViewer)content).Content;
        var texts = Descendants<XamlText>(body).ToArray();
        Require(body.Children.Count == 5, "tooltip body must have a preview, three rows and one paragraph");
        var preview = texts[0];
        Require(preview.Inlines.Count == 13 && !preview.IsColorFontEnabled &&
            preview.TextWrapping == TextWrapping.NoWrap, "preview must contain 13 monochrome single-row glyphs");
        Require(preview.Inlines.Cast<Microsoft.UI.Xaml.Documents.Run>().All(r => r.Text == "\u2B1B\uFE0E"),
            "preview must use tintable square text glyphs");
        var palette = Descendants<UsagePalettePreview>(body).Single();
        var previewBounds = preview.TransformToVisual(palette).TransformBounds(
            new Rect(0, 0, preview.ActualWidth, preview.ActualHeight));
        Require(previewBounds.X >= -.1 && previewBounds.Right <= palette.ActualWidth + .1 &&
            previewBounds.Bottom <= palette.ActualHeight + .1,
            "all 13 colors must fit without scrolling or clipping");
        Require(texts.Skip(1).Select(t => t.Text).SequenceEqual(new[] { "●", UsageCalendarView.SurplusHelp,
            "●", UsageCalendarView.NeutralHelp, "●", UsageCalendarView.BudgetHelp, UsageCalendarView.RoundingHelp }),
            "tooltip must contain exactly three bullet sentences and only the parenthetical paragraph: " +
                string.Join(" | ", texts.Select(t => t.Text)));
        foreach (var text in texts.Where(t => t.Inlines.Count == 2))
            Require(((Microsoft.UI.Xaml.Documents.Run)text.Inlines[0]).FontWeight == Microsoft.UI.Text.FontWeights.SemiBold,
                "tooltip title not emphasized");
        Require(!Descendants<Expander>(content).Any(), "tooltip must not contain interactive expanders");
        if (Root.XamlRoot.Size.Width >= 800)
            Require(Math.Abs(content.ActualWidth - 600) < .1 && _openTip.ActualWidth >= 600,
                $"actual tooltip width capped: content={content.ActualWidth}, tooltip={_openTip.ActualWidth}");
        if (row == Balance && _openTip.Placement == PlacementMode.Top)
            Require(_openTip.VerticalOffset <= 0, "balance tooltip is not placed above the label");
        Require(ReferenceEquals(ToolTipService.GetToolTip(row), _openTip),
            "native service must reference only the already-open production tooltip, never a private duplicate");
        Require(_openTip.IsOpen && content.ActualWidth > 0,
            $"rich tooltip did not open/measure: open={_openTip.IsOpen}, loaded={content.IsLoaded}, width={content.ActualWidth}");
        Console.WriteLine($"Tooltip: content={content.ActualWidth:F2}, outer={_openTip.ActualWidth:F2}, height={_openTip.ActualHeight:F2}, window={Root.XamlRoot.Size.Width:F2}");
        Console.WriteLine($"Theme: root={Root.ActualTheme}, row={row.ActualTheme}, tip={_openTip.ActualTheme}, tip background={(_openTip.Background as SolidColorBrush)?.Color}");
        if (row == Balance)
        {
            CheckTooltipPalette(Theme.IsDark, false);
            var theme = (ResourceDictionary)Application.Current.Resources.ThemeDictionaries[Theme.IsDark ? "Default" : "Light"];
            Require(((_openTip.Background as SolidColorBrush)?.Color) == (Windows.UI.Color)theme["SolidBackgroundFillColorBase"],
                "tooltip surface uses application-default rather than effective Settings theme");
        }
    }

    private void BalanceOpened(object sender, RoutedEventArgs e) => _balanceOpenEvents++;
    private void BalanceClosed(object sender, RoutedEventArgs e) => _balanceCloseEvents++;

    private void OpenDateTip(DateOnly date)
    {
        var owner = (FrameworkElement)DateButton(date).Parent;
        var value = ToolTipService.GetToolTip(owner);
        _tipOwner = owner;
        _tipValue = value;
        _openTip = value as ToolTip ?? new ToolTip { Content = value };
        ToolTipService.SetToolTip(owner, _openTip);
        _openTip.PlacementTarget = owner;
        _openTip.IsOpen = true;
        Root.UpdateLayout();
        Require(_openTip.IsOpen, "disabled date wrapper tooltip did not open");
    }

    private void CheckTooltipPalette(bool dark, bool highContrast)
    {
        var texts = Descendants<XamlText>((StackPanel)((ScrollViewer)_openTip!.Content).Content).ToArray();
        foreach (var (index, balance) in new[] { (1, 6), (3, 0), (5, -6) })
        {
            var expected = UsageTint.BrushFor(balance, dark, highContrast);
            Require(((SolidColorBrush)texts[index].Foreground).Color == ((SolidColorBrush)expected).Color &&
                ReferenceEquals(texts[index].Foreground, texts[index + 1].Foreground),
                "tooltip circle/sentence no longer share current palette");
        }
        var swatches = texts[0].Inlines.Cast<Microsoft.UI.Xaml.Documents.Run>().ToArray();
        Require(swatches.Length == 13, "palette must have 13 entries");
        for (int index = 0; index < swatches.Length; index++)
            Require(((SolidColorBrush)swatches[index].Foreground).Color ==
                ((SolidColorBrush)UsageTint.BrushFor(6 - index, dark, highContrast)).Color,
                $"preview color at index {index} does not match actual balance");
        Require(((SolidColorBrush)texts[^1].Foreground).Color ==
            ((SolidColorBrush)UsageTint.BrushFor(null, dark, highContrast)).Color,
            "rounding paragraph must remain neutral rather than on-track blue");
    }

    private void CloseTip()
    {
        if (_balanceController is not null)
        {
            _balanceController.Exit(new Point(-1, -1));
            Require(!_openTip!.IsOpen, "production tooltip exit failed");
            _balanceController = null;
            _openTip = null;
            _tipOwner = null;
            return;
        }
        _openTip!.IsOpen = false;
        ToolTipService.SetToolTip(_tipOwner!, null);
        _openTip.Content = null;
        ToolTipService.SetToolTip(_tipOwner!, _tipValue);
        _openTip = null;
        _tipOwner = null;
        _tipValue = null;
    }

    private void CheckTint()
    {
        foreach (bool dark in new[] { true, false })
        {
            var neutral = dark ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
            Require(UsageTint.ColorFor(null, dark) == neutral, "unavailable tint not neutral");
            Require(UsageTint.ColorFor(0, dark) == Windows.UI.Color.FromArgb(255, 52, 120, 184),
                "zero must use the shared opaque blue");
            for (int days = -6; days <= 6; days++)
            {
                if (days == 0) continue;
                var endpoint = UsageTint.ColorFor(days > 0 ? 6 : -6, dark);
                var weight = Math.Abs(days) / 6d;
                byte Blend(byte start, byte end) => (byte)Math.Round(start + (end - start) * weight);
                var expected = Windows.UI.Color.FromArgb(255, Blend(neutral.R, endpoint.R),
                    Blend(neutral.G, endpoint.G), Blend(neutral.B, endpoint.B));
                Require(UsageTint.ColorFor(days, dark) == expected,
                    "nonzero ramp must retain neutral interpolation without blue");
            }
            Require(UsageTint.ColorFor(6, dark) == UsageTint.ColorFor(16, dark), "surplus not saturated at six");
            Require(UsageTint.ColorFor(-6, dark) == UsageTint.ColorFor(-16, dark), "debt not saturated at six");
            Require(UsageTint.ColorFor(0, dark) != UsageTint.ColorFor(1, dark), "ramp omitted first day");
            Require(UsageTint.ColorFor(1, dark) != UsageTint.ColorFor(-1, dark), "debt and surplus colors equal");
            Require(UsageHistoryPalette.ColorFor(0, dark) == UsageTint.ColorFor(6, dark) &&
                UsageHistoryPalette.ColorFor(2.5, dark) == UsageTint.ColorFor(6, dark),
                "history 0-5% should stay green");
            Require(UsageHistoryPalette.ColorFor(5, dark) == UsageTint.ColorFor(6, dark) &&
                UsageHistoryPalette.ColorFor(10, dark) == UsageTint.ColorFor(-6, dark) &&
                UsageHistoryPalette.ColorFor(15, dark) == UsageTint.ColorFor(-6, dark),
                "history color thresholds must be 5% green and 10% saturated red");
            Require(UsageHistoryPalette.ColorFor(7.5, dark) != UsageTint.ColorFor(-6, dark) &&
                UsageHistoryPalette.ColorFor(7.5, dark) != UsageTint.ColorFor(6, dark),
                "history 5-10% interpolation is absent");
        }

        Require((SavedA.Pace with { RoundedBalance = 12 }).BalanceText == "You have a surplus of 12 days’ worth of credits.", "balance label incorrectly saturated");
    }

    private void CheckRenderedTint()
    {
        var expected = UsageTint.ColorFor(SavedA.Pace.RoundedBalance, Theme.IsDark);
        if (SavedA.Schedule.TrayStyle == CopilotUsageTrayStyle.Emoji)
        {
            var emoji = Descendants<UsageEmoji>(CellRoot!).Single().EmojiText;
            Require(emoji.Text == UsageBalanceEmoji.For(SavedA.Pace.RoundedBalance),
                "tray emoji disagrees with rounded balance");
        }
        else
        {
            var icon = Descendants<Microsoft.UI.Xaml.Controls.BitmapIcon>(CellRoot!).Single();
            Require(((SolidColorBrush)icon.Foreground).Color == expected,
                "pulse tint disagrees with displayed rounded balance");
        }
        var axis = Find<UsageAxis>().Single();
        var bookmark = Descendants<Microsoft.UI.Xaml.Shapes.Polygon>(axis).Single();
        Require(((SolidColorBrush)bookmark.Fill).Color == expected, "bookmark tint disagrees with pulse");
        var card = (FrameworkElement)axis.Parent;
        var sentence = Descendants<XamlText>(card).Single(t => t.Text == SavedA.Pace.BalanceText);
        CheckLeadingPulse(card, sentence, SavedA.Pace.RoundedBalance);
        var cardEmoji = Descendants<XamlText>(card).Single(t =>
            AutomationProperties.GetAutomationId(t) == "UsagePaceEmoji");
        Require(cardEmoji.Text == UsageBalanceEmoji.For(SavedA.Pace.RoundedBalance) &&
            cardEmoji.FontFamily.Source == "Segoe UI Emoji" &&
            cardEmoji.TransformToVisual(card).TransformPoint(new()).X >
                sentence.TransformToVisual(card).TransformPoint(new()).X,
            "billboard pace card must always show the trailing balance emoji");
        Require(((SolidColorBrush)axis.UsedLabel.Foreground).Color == expected, "Used label tint disagrees with pulse");
    }

    private void CheckLeadingPulse(FrameworkElement owner, XamlText sentence, int? balance)
    {
        var pulse = Descendants<UsagePulse>(owner).Single();
        var icon = Descendants<BitmapIcon>(pulse).Single();
        Require(pulse.Compact && icon.ShowAsMonochrome &&
            icon.UriSource == new Uri(CopilotModule.UsageIconPath), "leading pulse must reuse the monochrome asset");
        Require(((SolidColorBrush)icon.Foreground).Color == UsageTint.ColorFor(balance, Theme.IsDark),
            "leading pulse and balance sentence colors disagree");
        var iconPosition = pulse.TransformToVisual(owner).TransformPoint(new());
        var textPosition = sentence.TransformToVisual(owner).TransformPoint(new());
        Require(iconPosition.X + pulse.ActualWidth <= textPosition.X &&
            Math.Abs(iconPosition.Y - textPosition.Y) < .1, "pulse must lead the first text line");
        Require(pulse.VisibleBounds.Width > 0 && pulse.VisibleBounds.Height > 0 &&
            pulse.VisibleBounds.Right <= pulse.ActualWidth + .1 &&
            pulse.VisibleBounds.Bottom <= pulse.ActualHeight + .1, "leading pulse silhouette clipped");
    }

    private void CheckAxis(double used, double work, bool longLabel = false)
    {
        var axis = Find<UsageAxis>().Single();
        var pace = SavedA.Pace with { UsedPercentage = used, WorkdayPercentage = work };
        if (longLabel) pace = pace with { TotalWorkdays = 123456789, ElapsedWorkdays = 123456789 };
        axis.Update(pace, Dark, HighContrast);
        Root.UpdateLayout();
        Require(Math.Abs(axis.UsedX - (8 + axis.TrackWidth * used / 100)) < .01, "Credits marker moved off raw percentage");
        Require(Math.Abs(axis.WorkdayX - (8 + axis.TrackWidth * work / 100)) < .01, "workday marker uses another axis");
        foreach (var label in new[] { axis.UsedLabel, axis.WorkdayLabel })
        {
            var point = label.TransformToVisual(axis).TransformPoint(new());
            Require(point.X >= -.1 && point.X + label.ActualWidth <= axis.ActualWidth + .1, "label clipped at endpoint");
            Require(point.Y + label.ActualHeight <= axis.ActualHeight + .1,
                $"scaled label clipped vertically: y={point.Y} h={label.ActualHeight} axis={axis.ActualHeight} children={axis.Children.Count}");
        }
        var top = axis.UsedLabel.TransformToVisual(axis).TransformPoint(new());
        var bottom = axis.WorkdayLabel.TransformToVisual(axis).TransformPoint(new());
        Require(top.Y + axis.UsedLabel.ActualHeight < bottom.Y, "upper and lower labels collide");
        Console.WriteLine($"Axis {used}/{work}: width={axis.ActualWidth:F2}, track={axis.TrackWidth:F2}, markers={axis.UsedX:F2}/{axis.WorkdayX:F2}, height={axis.ActualHeight:F2}");
    }

    private ToggleButton DateButton(DateOnly date) => Find<ToggleButton>().Single(t =>
        AutomationProperties.GetName(t).Contains(date.ToString("MMMM d, yyyy", System.Globalization.CultureInfo.GetCultureInfo("en-US"))));
    private ToggleButton[] CalendarButtons => Find<ToggleButton>()
        .Where(t => t.Content is UsageDateContent)
        .ToArray();
    private void Toggle(DateOnly date) => ((IToggleProvider)new ToggleButtonAutomationPeer(DateButton(date))
        .GetPattern(PatternInterface.Toggle)).Toggle();
    private void Invoke(string content)
    {
        var button = Find<Microsoft.UI.Xaml.Controls.Button>().Single(b => b.Content?.ToString() == content);
        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
    }
    private void CheckUsageBillboardHeader(string? login)
    {
        var root = _billboardWindow.NativeWindow.Content;
        var texts = Descendants<XamlText>(root).ToArray();
        Require(!texts.Any(text => text.Text is "Account" or "Username"),
            "billboard retained the Account card or Username label");
        var title = texts.Single(text => text.Text == "Copilot Usage");
        var header = VisualTreeHelper.GetParent(title) as Microsoft.UI.Xaml.Controls.Grid
            ?? throw new InvalidOperationException("billboard title row is not a grid");
        if (login is null)
        {
            Require(header.Children.OfType<XamlText>().Count() == 1 &&
                !texts.Any(text => text.Text is "fixture-account" or "another-login"),
                "missing account left a username or placeholder in the title row");
            return;
        }

        var username = texts.Single(text => text.Text == login);
        var right = username.TransformToVisual(header)
            .TransformPoint(new Point(username.ActualWidth, 0)).X;
        var left = username.TransformToVisual(header).TransformPoint(new()).X;
        Require(ReferenceEquals(VisualTreeHelper.GetParent(username), header) &&
            username.TextAlignment == TextAlignment.Right &&
            Math.Abs(right - header.ActualWidth) < 1.5 &&
            left >= title.ActualWidth + 10 &&
            username.ActualWidth <= 200,
            $"username must be the sole right-aligned value in the title row: " +
            $"parent={ReferenceEquals(VisualTreeHelper.GetParent(username), header)}, " +
            $"alignment={username.TextAlignment}, left={left}, titleWidth={title.ActualWidth}, " +
            $"right={right}, headerWidth={header.ActualWidth}, " +
            $"horizontal={username.HorizontalAlignment}, column={Microsoft.UI.Xaml.Controls.Grid.GetColumn(username)}, " +
            $"columns={string.Join(',', header.ColumnDefinitions.Select(column => column.ActualWidth))}");
    }

    private void CheckUsageBillboardRefresh(bool isRefreshing)
    {
        var root = (FrameworkElement)_billboardWindow.NativeWindow.Content;
        root.UpdateLayout();
        var credits = Descendants<Microsoft.UI.Xaml.Controls.Border>(root).Single(element =>
            AutomationProperties.GetAutomationId(element) == "CopilotUsageCreditsCard");
        var texts = Descendants<XamlText>(root).Select(text => text.Text).ToArray();
        var hasStatusCard = Descendants<FrameworkElement>(root).Any(element =>
            AutomationProperties.GetAutomationId(element) == "CopilotUsageStatusCard");
        var indicator = Descendants<FrameworkElement>(credits).SingleOrDefault(element =>
            AutomationProperties.GetAutomationId(element) == "CopilotUsageRefreshingIndicator");
        var spinner = Descendants<ProgressRing>(credits).SingleOrDefault(element =>
            AutomationProperties.GetAutomationId(element) == "CopilotUsageRefreshSpinner");
        var hasRetry = Descendants<Microsoft.UI.Xaml.Controls.Button>(credits).Any(button =>
            AutomationProperties.GetAutomationId(button) == "CopilotUsageRetryButton");

        if (isRefreshing)
        {
            var creditsTitle = Descendants<XamlText>(credits).Single(text => text.Text == "Credits");
            var header = VisualTreeHelper.GetParent(creditsTitle) as Microsoft.UI.Xaml.Controls.Grid
                ?? throw new InvalidOperationException("credits title row is not a grid");
            var refreshText = Descendants<XamlText>(credits).Single(text => text.Text == "Refreshing usage");
            var indicatorRight = indicator!.TransformToVisual(header)
                .TransformPoint(new Point(indicator.ActualWidth, 0)).X;
            var textRight = refreshText.TransformToVisual(indicator)
                .TransformPoint(new Point(refreshText.ActualWidth, 0)).X;
            var spinnerLeft = spinner!.TransformToVisual(indicator)
                .TransformPoint(new Point(0, 0)).X;
            Require(!hasStatusCard &&
                !hasRetry &&
                ReferenceEquals(VisualTreeHelper.GetParent(indicator), header) &&
                Math.Abs(indicatorRight - header.ActualWidth) < 1.5 &&
                spinnerLeft >= textRight - 0.1 &&
                texts.Count(text => text == "Refreshing usage") == 1 &&
                texts.Contains("30 / 100") &&
                spinner is { IsActive: true, Width: 16, Height: 16 },
                $"refresh must appear top-right in Credits header with spinner on the right while keeping usage value: indicatorRight={indicatorRight}, headerWidth={header.ActualWidth}, textRight={textRight}, spinnerLeft={spinnerLeft}");
        }
        else
        {
            Require(!hasStatusCard &&
                !hasRetry &&
                texts.Contains("30 / 100") &&
                !texts.Contains("Refreshing usage") &&
                indicator is null &&
                spinner is null,
                "completed refresh did not clear the header refreshing indicator");
        }

        CheckUsageBillboardGeometryMatchesBaseline("refresh");
    }

    private void CheckUsageBillboardGeometryMatchesBaseline(string label)
    {
        var expected = _usageBillboardGeometry
            ?? throw new InvalidOperationException("usage layout baseline was not captured");
        var actual = CaptureUsageBillboardGeometry();
        const double tolerance = 0.1;
        Require(Math.Abs(expected.X - actual.X) < tolerance &&
            Math.Abs(expected.Y - actual.Y) < tolerance &&
            Math.Abs(expected.Width - actual.Width) < tolerance &&
            Math.Abs(expected.Height - actual.Height) < tolerance &&
            Math.Abs(expected.ScrollExtent - actual.ScrollExtent) < tolerance &&
            expected.WindowWidth == actual.WindowWidth &&
            expected.WindowHeight == actual.WindowHeight,
            $"{label} changed billboard geometry: before={expected}, after={actual}");
    }

    private void CheckExclusiveStatusCardBelowCredits(string title, string message)
    {
        var root = (FrameworkElement)_billboardWindow.NativeWindow.Content;
        root.UpdateLayout();
        var credits = Descendants<Microsoft.UI.Xaml.Controls.Border>(root).Single(element =>
            AutomationProperties.GetAutomationId(element) == "CopilotUsageCreditsCard");
        var status = Descendants<Microsoft.UI.Xaml.Controls.Border>(root).Single(element =>
            AutomationProperties.GetAutomationId(element) == "CopilotUsageStatusCard");
        var creditsBottom = credits.TransformToVisual(root)
            .TransformPoint(new Point(0, credits.ActualHeight)).Y;
        var statusTop = status.TransformToVisual(root)
            .TransformPoint(new Point(0, 0)).Y;
        var texts = Descendants<XamlText>(root).Select(text => text.Text).ToArray();
        Require(statusTop >= creditsBottom + 7.5 &&
            texts.Contains(title) &&
            texts.Contains(message) &&
            !texts.Contains("Used Percentage") &&
            !texts.Contains("History"),
            $"exclusive status card must appear below Credits and hide Used Percentage and History: creditsBottom={creditsBottom}, statusTop={statusTop}");
        CheckUsageBillboardGeometryMatchesBaseline($"status-card:{title}");
    }

    private (double X, double Y, double Width, double Height, double ScrollExtent,
        int WindowWidth, int WindowHeight) CaptureUsageBillboardGeometry()
    {
        var root = (FrameworkElement)_billboardWindow.NativeWindow.Content;
        root.UpdateLayout();
        var credits = Descendants<Microsoft.UI.Xaml.Controls.Border>(root).Single(element =>
            AutomationProperties.GetAutomationId(element) == "CopilotUsageCreditsCard");
        var origin = credits.TransformToVisual(root).TransformPoint(new Point(0, 0));
        var scroll = Descendants<ScrollViewer>(root).Single(element =>
            AutomationProperties.GetAutomationId(element) == "CopilotUsageBillboardScroll");
        var windowSize = _billboardWindow.NativeWindow.AppWindow.Size;
        return (origin.X, origin.Y, credits.ActualWidth, credits.ActualHeight,
            scroll.ExtentHeight, windowSize.Width, windowSize.Height);
    }

    private PipsPager HistoryPager => Descendants<PipsPager>(_billboardWindow.NativeWindow.Content)
        .Single(p => AutomationProperties.GetAutomationId(p) == "UsageHistoryPager");
    private static string HistoryTipText(Microsoft.UI.Xaml.Controls.Border owner) =>
        ((XamlText)UsageHistoryTooltip.For(owner).Tip.Content).Text;
    private void OpenHistoryHover(DateOnly date)
    {
        var root = _billboardWindow.NativeWindow.Content;
        _historyOwner = Descendants<Microsoft.UI.Xaml.Controls.Border>(root)
            .Single(b => AutomationProperties.GetAutomationId(b) == $"UsageHistory-{date:yyyy-MM-dd}");
        _historyOutline = ((Microsoft.UI.Xaml.Controls.Grid)_historyOwner.Child).Children
            .OfType<Microsoft.UI.Xaml.Controls.Border>().Single();
        _historyHover = UsageHistoryTooltip.For(_historyOwner);
        var hover = _historyHover;
        _historyOpenEvents = 0;
        hover.Tip.Opened += (_, _) => _historyOpenEvents++;
        Require(!hover.Tip.IsOpen && _historyOutline.BorderBrush is null &&
            _historyOutline.CornerRadius.TopLeft == 3 &&
            ToolTipService.GetToolTip(_historyOwner) is null &&
            AutomationProperties.GetHelpText(_historyOwner) == HistoryTipText(_historyOwner),
            "history column retained hover state or lacked accessible tooltip text");
        var width = _historyOwner.ActualWidth;
        var height = _historyOwner.ActualHeight;
        var origin = _historyOwner.TransformToVisual(root).TransformPoint(new());
        foreach (var y in new[] { 1d, 48, 100, height - 1 })
        {
            Require(VisualTreeHelper.FindElementsInHostCoordinates(
                    new Point(origin.X + width / 2, origin.Y + y), root).Contains(_historyOwner),
                $"history column is not hit-testable at y={y}: enabled={_historyOwner.IsHitTestVisible}");
            hover.Enter(new Point(width / 2, y));
            Require(hover.Tip.IsOpen && _historyOutline.BorderBrush is not null &&
                _historyOutline.BorderThickness.Left == 1 &&
                ReferenceEquals(hover.Tip.PlacementTarget, _historyOwner) &&
                hover.Tip.Placement == PlacementMode.Top && !hover.Tip.IsHitTestVisible &&
                ReferenceEquals(ToolTipService.GetToolTip(_historyOwner), hover.Tip),
                "history plot/symbol/date did not immediately show its outline and top tooltip");
            hover.Exit(new Point(width / 2, y));
            Require(hover.Tip.IsOpen, "history tooltip closed on an internal boundary");
        }
        _historyOwner.UpdateLayout();
        var weekday = Descendants<UsageHistoryWeekdayIcon>(_historyOwner).Single();
        var weekdayBottom = weekday.TransformToVisual(_historyOwner)
            .TransformPoint(new Point(0, weekday.ActualHeight)).Y;
        var markerTop = Descendants<UsageHistoryDateMarker>(_historyOwner).Single()
            .TransformToVisual(_historyOwner).TransformPoint(new()).Y;
        var outlineBottom = _historyOutline.TransformToVisual(_historyOwner)
            .TransformPoint(new Point(0, _historyOutline.ActualHeight)).Y;
        Require(_historyOwner.ActualWidth == width && _historyOwner.ActualHeight == height &&
            _historyOutline.ActualWidth == width &&
            Math.Abs(outlineBottom - weekdayBottom) < 1 &&
            Math.Abs(markerTop - outlineBottom - 3) < 1,
            "history outline must end below the weekday icon, exclude the date marker and preserve column geometry");
    }
    private void CheckLoadedHistoryHover()
    {
        var hover = _historyHover!;
        Require(hover.Tip.IsOpen && hover.Tip.ActualHeight > 0 && _historyOpenEvents == 1,
            "history tooltip failed to render or reopened while crossing child boundaries");
        var bottom = hover.Tip.TransformToVisual(_historyOwner)
            .TransformPoint(new Point(0, hover.Tip.ActualHeight)).Y;
        Require(bottom <= 1, $"history tooltip is not above its column: bottom={bottom}");
        var text = HistoryTipText(_historyOwner!);
        UsageHistoryTooltip.Attach(_historyOwner!, text, false, false);
        Require(_historyOutline!.BorderBrush is SolidColorBrush light &&
            light.Color == ((SolidColorBrush)UsageBalanceTooltip.ThemeBrush("TextFillColorSecondaryBrush", false)).Color &&
            hover.Tip.RequestedTheme == ElementTheme.Light,
            "open history tooltip and outline failed to follow Light theme");
        UsageHistoryTooltip.Attach(_historyOwner!, text, true, true);
        Require(ReferenceEquals(_historyOutline.BorderBrush,
                UsageTint.SystemBrush("SystemColorWindowTextColorBrush")) &&
            _historyOutline.BorderThickness.Left == 2,
            "history hover outline lacks High Contrast system color/thickness");
        UsageHistoryTooltip.Attach(_historyOwner!, text, true, false);
        hover.Exit(new Point(-1, 50));
        Require(!hover.Tip.IsOpen && _historyOutline.BorderBrush is null &&
            ToolTipService.GetToolTip(_historyOwner) is null,
            "history outline or tooltip survived exiting the rectangle");
        hover.Enter(new Point(5, 5));
    }
    private Microsoft.UI.Xaml.Controls.Border HistoryBar(DateOnly date) =>
        HistoryBar(_billboardWindow.NativeWindow.Content, date);
    private static Microsoft.UI.Xaml.Controls.Border HistoryBar(DependencyObject root, DateOnly date)
    {
        var day = Descendants<Microsoft.UI.Xaml.Controls.Border>(root)
            .Single(b => AutomationProperties.GetAutomationId(b) == $"UsageHistory-{date:yyyy-MM-dd}");
        return Descendants<Microsoft.UI.Xaml.Controls.Border>(day)
            .Single(b => b.Width == 12 && b.VerticalAlignment == VerticalAlignment.Bottom);
    }
    private void SelectHistoryPage(int index) => HistoryPager.SelectedPageIndex = index;
    private void CheckTodayMarker(DependencyObject root, ScrollViewer chart,
        Microsoft.UI.Xaml.Controls.Border[] plots)
    {
        var markers = Descendants<UsageHistoryTodayMarker>(root).ToArray();
        var arrows = Descendants<UsageHistoryTodayArrow>(root).ToArray();
        if (HistoryPager.SelectedPageIndex != CopilotUsageHistoryCalculator.PageCount - 1)
        {
            Require(markers.Length == 0 && arrows.Length == 0,
                "Today label or arrow appears on an earlier history page");
            return;
        }
        Require(markers.Length == 1 && arrows.Length == 1,
            "latest history page must have exactly one Today label and arrow");
        var marker = markers[0];
        var arrow = arrows[0];
        var day = plots[^1];
        var plot = Descendants<Microsoft.UI.Xaml.Controls.Border>(day)
            .Single(border => border.Height == 96 && double.IsNaN(border.Width));
        var tipBottom = arrow.Tip.TransformToVisual(chart)
            .TransformPoint(new Point(0, arrow.Tip.ActualHeight)).Y;
        var stemTop = arrow.Stem.TransformToVisual(chart).TransformPoint(new()).Y;
        var plotTop = plot.TransformToVisual(chart).TransformPoint(new()).Y;
        var dayCenter = day.TransformToVisual(chart).TransformPoint(new()).X +
            day.ActualWidth / 2;
        var tipCenter = arrow.Tip.TransformToVisual(chart)
            .TransformPoint(new Point(arrow.Tip.ActualWidth / 2, 0)).X;
        var labelLeft = marker.Label.TransformToVisual(chart).TransformPoint(new()).X;
        var title = Descendants<XamlText>(root).Single(text => text.Text == "History");
        var labelTopInHeader = marker.Label.TransformToVisual(
            (UIElement)VisualTreeHelper.GetParent(title)).TransformPoint(new()).Y;
        DependencyObject? card = marker;
        while (card is not null &&
            card is not Microsoft.UI.Xaml.Controls.Border { CornerRadius.TopLeft: 8, Padding.Top: 12 })
            card = VisualTreeHelper.GetParent(card);
        if (card is not Microsoft.UI.Xaml.Controls.Border historyCard)
            throw new InvalidOperationException("History card not found for Today padding check");
        var labelTopInCard = marker.Label.TransformToVisual(historyCard).TransformPoint(new()).Y;
        var titleTopInCard = title.TransformToVisual(historyCard).TransformPoint(new()).Y;
        Require(ReferenceEquals(VisualTreeHelper.GetParent(title), VisualTreeHelper.GetParent(marker)) &&
            ReferenceEquals(VisualTreeHelper.GetParent(chart), VisualTreeHelper.GetParent(arrow)) &&
            !Descendants<UsageHistoryTodayMarker>(day).Any() &&
            !Descendants<UsageHistoryTodayArrow>(day).Any() &&
            marker.Label.Text == $"Today\n{SavedA.History.Today.ToString("MMM d", System.Globalization.CultureInfo.GetCultureInfo("en-US"))}" &&
            chart.ExtentHeight < 150 &&
            Math.Abs(tipBottom - plotTop) < 1 &&
            Math.Abs(tipBottom - stemTop - 14) < 1 &&
            Math.Abs(arrow.Stem.ActualHeight - 9) < .1 &&
            Math.Abs(arrow.Tip.ActualHeight - 5) < .1 &&
            Math.Abs(tipCenter - dayCenter) < 1 &&
            labelTopInHeader >= 0 && labelTopInHeader <= 16 &&
            labelTopInCard >= 11.5 &&
            titleTopInCard >= 12 && titleTopInCard <= 24 &&
            labelLeft >= -.1 && labelLeft + marker.Label.ActualWidth <= chart.ViewportWidth + .1,
            $"Today label lacks top padding, or arrow missed the chart or entered the hover column: " +
            $"stem={stemTop}, tip={tipBottom}, plot={plotTop}, " +
            $"tipCenter={tipCenter}, dayCenter={dayCenter}, " +
            $"labelTopInCard={labelTopInCard}, titleTopInCard={titleTopInCard}, labelLeft={labelLeft}, " +
            $"viewport={chart.ViewportWidth}, chartHeight={chart.ExtentHeight}");
    }

    private void CheckHistoryPagerPlacement(DependencyObject root, ScrollViewer chart)
    {
        var visualRoot = (UIElement)root;
        var pager = HistoryPager;
        var heading = Descendants<XamlText>(root).Single(text => text.Text == "History");
        var header = (FrameworkElement)VisualTreeHelper.GetParent(heading);
        var headerTop = header.TransformToVisual(visualRoot).TransformPoint(new()).Y;
        var chartTop = chart.TransformToVisual(visualRoot).TransformPoint(new()).Y;
        var pagerTop = pager.TransformToVisual(visualRoot).TransformPoint(new()).Y;
        var pagerCenter = pagerTop + pager.ActualHeight / 2;
        var pagerCenterX = pager.TransformToVisual(visualRoot)
            .TransformPoint(new Point(pager.ActualWidth / 2, 0)).X;
        var headerCenterX = header.TransformToVisual(visualRoot)
            .TransformPoint(new Point(header.ActualWidth / 2, 0)).X;
        var headingCenter = heading.TransformToVisual(visualRoot)
            .TransformPoint(new Point(0, heading.ActualHeight / 2)).Y;
        var arrowCenter = chartTop -
            (UsageHistoryTodayArrow.StemHeight + UsageHistoryTodayArrow.TipHeight) / 2;
        Require(ReferenceEquals(VisualTreeHelper.GetParent(pager), header) &&
            header.ActualHeight <= 28 &&
            Math.Abs(headingCenter - headerTop - header.ActualHeight / 2) < 5 &&
            Math.Abs(pagerCenter - arrowCenter) < 7 &&
            pagerTop + pager.ActualHeight <= chartTop + 1 &&
            Math.Abs(chartTop - headerTop - header.ActualHeight -
                8 - UsageHistoryTodayMarker.VerticalOffset) < 1 &&
            Math.Abs(pagerCenterX - headerCenterX) < 1 &&
            VisualTreeHelper.FindElementsInHostCoordinates(
                new Point(pagerCenterX, pagerCenter), visualRoot).Contains(pager),
            $"PipsPager must sit near Today's arrow without moving the heading or chart: " +
            $"header={headerTop}, height={header.ActualHeight}, headingCenter={headingCenter}, " +
            $"pagerTop={pagerTop}, pagerHeight={pager.ActualHeight}, arrowCenter={arrowCenter}, chart={chartTop}, " +
            $"pagerX={pagerCenterX}, headerX={headerCenterX}");
    }

    private void CheckHistoryPage(int start, int selectedIndex)
    {
        var root = _billboardWindow.NativeWindow.Content;
        var plots = Descendants<Microsoft.UI.Xaml.Controls.Border>(root)
            .Where(b => AutomationProperties.GetAutomationId(b).StartsWith("UsageHistory-"))
            .ToArray();
        Require(plots.Length == 20 &&
            AutomationProperties.GetAutomationId(plots[0]) ==
                $"UsageHistory-{SavedA.History.Days[start].Date:yyyy-MM-dd}" &&
            AutomationProperties.GetAutomationId(plots[^1]) ==
                $"UsageHistory-{SavedA.History.Days[start + 19].Date:yyyy-MM-dd}",
            "history page did not display its 20 consecutive dates");
        Require(HistoryPager.NumberOfPages == 3 &&
            HistoryPager.SelectedPageIndex == selectedIndex,
            "native PipsPager did not follow history navigation");
        var chart = Descendants<ScrollViewer>(root).Single(s =>
            AutomationProperties.GetAutomationId(s) == "UsageHistoryChartScroller");
        CheckTodayMarker(root, chart, plots);
        CheckHistoryPagerPlacement(root, chart);
        CheckWeekdayIcons(root, dark: true, highContrast: false);
        for (var column = 0; column < plots.Length; column++)
        {
            var day = SavedA.History.Days[start + column];
            Require(HistoryTipText(plots[column]) == UsageHistoryCard.Describe(day, SavedA.History.Today) &&
                plots[column].IsHitTestVisible,
                $"history hover not attached or disabled after page {selectedIndex} for {day.Date}");
            var bar = Descendants<Microsoft.UI.Xaml.Controls.Border>(plots[column])
                .Single(border => border.Width == 12 &&
                    border.VerticalAlignment == VerticalAlignment.Bottom);
            var fill = bar.Background as SolidColorBrush;
            var height = day.Used is null ? 2 : Math.Max(3,
                96 * Math.Clamp(day.PercentOfEntitlement ?? 0, 0, 10) / 10);
            Require(Math.Abs(bar.Height - height) < .1 &&
                bar.ActualHeight >= height - 1 &&
                bar.Visibility == Visibility.Visible &&
                fill is { Color.A: > 0 } &&
                (day.Used is not null ||
                    fill.Color == UsageHistoryPalette.NoSample(true)) &&
                (day.Used != 0 ||
                    fill.Color == UsageHistoryPalette.ColorFor(0, true)),
                $"history bar disappeared after page {selectedIndex} for {day.Date}: " +
                $"used={day.Used}, height={bar.Height}, actual={bar.ActualHeight}, " +
                $"visibility={bar.Visibility}, fill={fill?.Color}");
        }
    }

    private void CheckWeekdayIcons(DependencyObject root, bool dark, bool highContrast)
    {
        var columns = Descendants<Microsoft.UI.Xaml.Controls.Border>(root)
            .Where(column => AutomationProperties.GetAutomationId(column).StartsWith("UsageHistory-"))
            .ToArray();
        string[] names = ["Sun", "Moon", "Mars", "Mercury", "Jupiter", "Venus", "Saturn"];
        int[] figureCounts = [9, 2, 3, 4, 2, 3, 3];
        Point[] starts = [new(16, 12), new(20.1, 14.2), new(15, 14.5), new(16, 10.5),
            new(5.5, 5.5), new(17.5, 8.5), new(8, 3)];
        var seen = new HashSet<DayOfWeek>();
        var foreground = highContrast ? UsageTint.SystemBrush("SystemColorWindowTextColorBrush")
            : UsageBalanceTooltip.ThemeBrush("TextFillColorPrimaryBrush", dark);
        Require(columns.Length == 20, "weekday icon checks require a complete History page");
        foreach (var column in columns)
        {
            var date = DateOnly.ParseExact(AutomationProperties.GetAutomationId(column)["UsageHistory-".Length..],
                "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var weekday = (int)date.DayOfWeek;
            var icon = Descendants<UsageHistoryWeekdayIcon>(column).Single();
            var path = Descendants<Microsoft.UI.Xaml.Shapes.Path>(icon).Single();
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(icon);
            Require(icon.Weekday == date.DayOfWeek && !icon.IsHitTestVisible &&
                peer is not null && peer.GetAutomationControlType() == AutomationControlType.Image &&
                peer.GetName() == $"{date:dddd}, {names[weekday]}",
                $"weekday icon lost its date mapping or accessible image name: {date}");
            Require(icon.Width == 14 && icon.Height == 14 &&
                Math.Abs(icon.ActualWidth - 14) < .1 && Math.Abs(icon.ActualHeight - 14) < .1 &&
                icon.Content is Viewbox { Stretch: Stretch.Uniform, Child: Canvas { Width: 24, Height: 24 } } &&
                !icon.IsTabStop && path.Fill is null &&
                path.StrokeThickness == 2 && path.StrokeStartLineCap == PenLineCap.Round &&
                path.StrokeEndLineCap == PenLineCap.Round && path.StrokeLineJoin == PenLineJoin.Round &&
                (highContrast ? ReferenceEquals(path.Stroke, foreground)
                    : path.Stroke is SolidColorBrush stroke &&
                        foreground is SolidColorBrush expected && stroke.Color == expected.Color) &&
                !Descendants<XamlText>(icon).Any(),
                $"weekday icon changed the approved grid, stroke, size or theme: {date}, " +
                $"size={icon.Width}x{icon.Height}, actual={icon.ActualWidth}x{icon.ActualHeight}, " +
                $"stroke={(path.Stroke as SolidColorBrush)?.Color}, expected={(foreground as SolidColorBrush)?.Color}");
            Require(path.Data is PathGeometry geometry &&
                geometry.Figures.Count == figureCounts[weekday] &&
                Math.Abs(geometry.Figures[0].StartPoint.X - starts[weekday].X) < .001 &&
                Math.Abs(geometry.Figures[0].StartPoint.Y - starts[weekday].Y) < .001 &&
                geometry.Bounds.X >= 1 && geometry.Bounds.Y >= 1 &&
                geometry.Bounds.Right <= 23 && geometry.Bounds.Bottom <= 23,
                $"weekday icon has the wrong glyph or clipped artwork: {date}");
            var bar = Descendants<Microsoft.UI.Xaml.Controls.Border>(column)
                .Single(border => border.Width == 12 && border.VerticalAlignment == VerticalAlignment.Bottom);
            var iconCenter = icon.TransformToVisual(column).TransformPoint(new(7, 0)).X;
            var barCenter = bar.TransformToVisual(column).TransformPoint(new(6, 0)).X;
            Require(Math.Abs(iconCenter - barCenter) < 1,
                $"weekday icon is not centered beneath its bar: {date}");
            seen.Add(icon.Weekday);
        }
        Require(seen.Count == 7, "History page must render all seven weekday glyphs");
    }
    private IEnumerable<T> Find<T>() where T : DependencyObject => Descendants<T>(Root);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants<T>(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private void Step(Action action) => _steps.Enqueue(() => { action(); return Task.CompletedTask; });
    private void CaptureStep(string name, bool billboard = false, bool tooltip = false) => _steps.Enqueue(async () =>
    {
        Directory.CreateDirectory(_output);
        byte[] pixels;
        int width, height;
        if (billboard)
        {
            // Acrylic is compositor-owned and RenderTargetBitmap cannot capture
            // it faithfully. Read only the isolated fixture billboard bounds.
            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_billboardWindow.NativeWindow);
            (pixels, width, height) = await Task.Run(() => WindowPixels(hwnd));
            bool visiblePixel = false;
            for (int i = 0; i < pixels.Length; i += 4)
                visiblePixel |= pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0;
            if (!visiblePixel)
            {
                File.Delete(Path.Combine(_output, name + ".png"));
                Console.WriteLine("LIMITATION: compositor billboard screenshot unavailable (screen read returned uniform black). " +
                    "Production host geometry/text checked; same card is captured in the isolated solid-surface window.");
                return;
            }
        }
        else
        {
            var bitmap = new RenderTargetBitmap();
            UIElement target = Root;
            if (tooltip)
            {
                Require(_openTip!.IsOpen, "tooltip closed before screenshot");
                target = _openTip.Content as UIElement ?? Descendants<XamlText>(_openTip).First();
                Require(target is FrameworkElement { IsLoaded: true }, "tooltip content never loaded into popup");
                // RenderTargetBitmap cannot render the popup ToolTip object
                // itself. Its template root can render the real native chrome.
                while (VisualTreeHelper.GetParent(target) is FrameworkElement parent && parent != _openTip)
                    target = parent;
            }
            await bitmap.RenderAsync(target);
            pixels = (await bitmap.GetPixelsAsync()).ToArray();
            width = bitmap.PixelWidth; height = bitmap.PixelHeight;
            Require(width > 0 && height > 0, $"screenshot target has no pixels: {target.GetType()}, tooltip={_openTip?.IsOpen}");
        }
        var file = await StorageFile.GetFileFromPathAsync(CreateCaptureFile(name));
        using var stream = await file.OpenAsync(FileAccessMode.ReadWrite);
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        Console.WriteLine($"Screenshot: {file.Path} ({width}x{height})");
    });
    private string CreateCaptureFile(string name)
    {
        var path = Path.Combine(_output, name + ".png");
        using (File.Create(path)) { }
        return path;
    }
    private void Require(bool condition, string message)
    {
        _checks++;
        if (!condition) throw new InvalidOperationException(message);
    }
    private void Finish()
    {
        _finished = true; _timer?.Stop();
        Console.WriteLine($"PASS: Copilot Usage presentation {_checks} checks. Fake source only; no SDK/auth/settings IO.");
        Console.WriteLine("Limitations: balance tests invoke the production Enter/Exit/Cancel paths with local coordinates and validate native hit testing, not physical routed pointer delivery. UIA toggles are keyboard-equivalent, not physical key injection. High Contrast uses an isolated black/white system-resource fixture, not an OS theme change. Font-size stress is local, not the OS text setting. Only the current display's rasterization scale is measured.");
        _window.Close();
        ReactorApp.Exit(0); Environment.Exit(0);
    }
    public void Fail(string error)
    {
        _finished = true; _timer?.Stop(); Console.Error.WriteLine(error);
        ReactorApp.Exit(1); Environment.Exit(1);
    }

    private static (byte[], int, int) WindowPixels(nint hwnd)
    {
        if (!GetWindowRect(hwnd, out var rect)) throw new InvalidOperationException("Fixture window bounds unavailable");
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        nint screen = GetDC(0), memory = CreateCompatibleDC(screen), bitmap = 0, old = 0;
        try
        {
            var info = new BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
            bitmap = CreateDIBSection(screen, ref info, 0, out var bits, 0, 0);
            if (bitmap == 0) throw new InvalidOperationException("Fixture screenshot allocation failed");
            old = SelectObject(memory, bitmap);
            if (!BitBlt(memory, 0, 0, width, height, screen, rect.Left, rect.Top, 0x00CC0020))
                throw new InvalidOperationException("Fixture screenshot copy failed");
            var pixels = new byte[width * height * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return (pixels, width, height);
        }
        finally
        {
            if (old != 0) SelectObject(memory, old);
            if (bitmap != 0) DeleteObject(bitmap);
            if (memory != 0) DeleteDC(memory);
            if (screen != 0) ReleaseDC(0, screen);
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        public uint Size; public int Width, Height; public ushort Planes, BitCount;
        public uint Compression, SizeImage; public int XPels, YPels; public uint Used, Important;
    }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out NativeRect rect);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint value);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint value);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint target, int x, int y, int width, int height, nint source, int sx, int sy, uint flags);
}
