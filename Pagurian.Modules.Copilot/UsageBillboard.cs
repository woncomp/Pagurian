using System.Globalization;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Pagurian.Sdk;
using static Microsoft.UI.Reactor.Factories;
using ReactorTheme = Microsoft.UI.Reactor.Core.Theme;

namespace Pagurian.Modules.Copilot;

// Account/quota remain shared; the workday comparison belongs to this shell.
class UsageBillboard : Billboard
{
    private const double DefaultLowerContentHeightDip = 384;
    private static double? s_measuredLowerContentHeightDip;

    private readonly CopilotUsageModel _service;

    public UsageBillboard(CopilotUsageModel service) => _service = service;

    public override double WidthDip => 440;

    public override double HeightDip => 640;

    public override string Title => "GitHub Copilot Usage";

    public override void OnOpened() => _service.RefreshOnOpen();

    public override Element Render()
    {
        var (_, setVersion) = UseState(0);
        var (historyPage, setHistoryPage) =
            UseState(CopilotUsageHistoryCalculator.PageCount - 1);
        var tick = UseRef(0);
        var colorScheme = UseColorScheme();

        UseEffect(() =>
        {
            void OnChanged() => setVersion(++tick.Current);
            _service.Changed += OnChanged;
            Theme.Changed += OnChanged;
            return () =>
            {
                _service.Changed -= OnChanged;
                Theme.Changed -= OnChanged;
            };
        }, _service);

        var highContrast = colorScheme == ColorScheme.HighContrast;
        var requestedTheme = highContrast
            ? ElementTheme.Default
            : Theme.IsDark ? ElementTheme.Dark : ElementTheme.Light;
        var state = _service.State;
        var showStatusCard = ShouldShowStatusCard(state);
        var usage = state.Status == CopilotUsageStatus.Ready && !state.IsLoggingIn
            ? state.Usage
            : CopilotUsageSnapshot.Empty;

        Element lowerContent = showStatusCard
            ? Border(StatusCard(state, highContrast)
                    .VAlign(VerticalAlignment.Top))
                .MinHeight(s_measuredLowerContentHeightDip ?? DefaultLowerContentHeightDip)
            : VStack(8,
                Component<UsagePaceCard, UsagePaceCardProps>(
                    new(_service.Pace, Theme.IsDark, highContrast)),
                MaterialCard(UsageHistoryCard.Render(_service.History, Theme.IsDark, highContrast,
                        historyPage, setHistoryPage),
                    highContrast))
                .OnSizeChanged((_, args) =>
                {
                    if (args.NewSize.Height > 0 && double.IsFinite(args.NewSize.Height))
                        s_measuredLowerContentHeightDip = args.NewSize.Height;
                });

        var scrollContent = VStack(8,
            PremiumInteractionsCard(state, usage.PremiumInteractions, highContrast),
            lowerContent);

        var content = FlexColumn(
            Grid(
                [GridSize.Star(), GridSize.Auto],
                [GridSize.Auto],
                Subtitle("Copilot Usage")
                    .HeadingLevel(AutomationHeadingLevel.Level1)
                    .Grid(column: 0),
                string.IsNullOrWhiteSpace(state.Account?.Login)
                    ? null
                    : Body(state.Account.Login)
                        .Foreground(ReactorTheme.SecondaryText)
                        .TextAlignment(TextAlignment.Right)
                        .HorizontalAlignment(HorizontalAlignment.Right)
                        .MaxWidth(200)
                        .MaxLines(1)
                        .TextTrimming(TextTrimming.CharacterEllipsis)
                        .VAlign(VerticalAlignment.Center)
                        .Grid(column: 1)) with
            {
                ColumnSpacing = 12,
            },
            (ScrollViewer(scrollContent) with
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollMode = ScrollMode.Enabled,
                HorizontalScrollMode = ScrollMode.Disabled,
            })
                .Margin(0, 8, 0, 0)
                .HorizontalContentAlignment(HorizontalAlignment.Stretch)
                .Flex(grow: 1, basis: 0)
                .AutomationId("CopilotUsageBillboardScroll"));

        return Page(content, highContrast)
            .RequestedTheme(requestedTheme);
    }

    private static BorderElement StatusCard(
        CopilotUsageState state,
        bool highContrast)
    {
        var status = StatusText(state);
        return MaterialCard(
            VStack(8,
                BodyStrong(status.Title)
                    .HeadingLevel(AutomationHeadingLevel.Level2),
                status.IsLoading
                    ? ProgressIndeterminate().Height(4)
                    : null,
                Body(status.Message)
                    .Foreground(ReactorTheme.SecondaryText)
                    .TextWrapping(TextWrapping.WrapWholeWords)),
            highContrast)
            .AutomationId("CopilotUsageStatusCard");
    }

    private static (
        string Title,
        string Message,
        bool IsLoading) StatusText(CopilotUsageState state)
    {
        if (state.IsLoggingIn)
        {
            return (
                "Completing sign-in",
                "Finish the official GitHub Copilot CLI sign-in flow.",
                true);
        }

        if (state.Status == CopilotUsageStatus.Loading)
        {
            return (
                "Loading usage",
                "Checking the Copilot account and its current entitlements.",
                true);
        }

        return (
            "Not signed in",
            string.IsNullOrWhiteSpace(state.Message)
                ? "GitHub Copilot CLI is not authenticated."
                : state.Message,
            false);
    }

    private static bool ShouldShowStatusCard(CopilotUsageState state) =>
        state.IsLoggingIn ||
        state.Status is CopilotUsageStatus.Loading or CopilotUsageStatus.Unauthenticated;

    private BorderElement PremiumInteractionsCard(
        CopilotUsageState state,
        CopilotUsageQuota? category,
        bool highContrast)
    {
        var isError = state.Status == CopilotUsageStatus.Error && !state.IsLoggingIn;
        var isRefreshing = state.IsRefreshing &&
            state.Status == CopilotUsageStatus.Ready &&
            !state.IsLoggingIn;
        var usedAndEntitlement = category switch
        {
            null when state.Status == CopilotUsageStatus.Ready && !state.IsLoggingIn =>
                "Usage data unavailable",
            null => "Unavailable",
            { IsUnlimited: true } =>
                $"{FormatCount(category.UsedRequests)} / Unlimited",
            _ =>
                $"{FormatCount(category.UsedRequests)} / " +
                FormatCount(category.EntitlementRequests),
        };
        var reset = category switch
        {
            null => "--",
            _ => FormatReset(category.ResetDate),
        };
        var errorMessage = string.IsNullOrWhiteSpace(state.Message)
            ? "Copilot usage is currently unavailable."
            : state.Message;

        Element? headerTrailing = isError
            ? Button("Retry", _service.Refresh)
                .AccessKey("R")
                .HorizontalAlignment(HorizontalAlignment.Right)
                .VAlign(VerticalAlignment.Center)
                .AutomationId("CopilotUsageRetryButton")
                .Grid(column: 1)
            : isRefreshing
                ? HStack(6,
                    Body("Refreshing usage")
                        .Foreground(ReactorTheme.SecondaryText)
                        .TextWrapping(TextWrapping.NoWrap),
                    ProgressRing()
                        .IsActive()
                        .Width(16)
                        .Height(16)
                        .AutomationId("CopilotUsageRefreshSpinner")
                        .AccessibilityHidden())
                    .HAlign(HorizontalAlignment.Right)
                    .VAlign(VerticalAlignment.Center)
                    .AutomationId("CopilotUsageRefreshingIndicator")
                    .Grid(column: 1)
                : null;

        Element header = Grid(
            [GridSize.Star(), GridSize.Auto],
            [GridSize.Auto],
            BodyStrong("Credits")
                .HeadingLevel(AutomationHeadingLevel.Level2)
                .VAlign(VerticalAlignment.Center)
                .Grid(column: 0),
            headerTrailing) with
        {
            ColumnSpacing = 12,
        };

        Element bottomRow = isError
            ? Body(errorMessage)
                .Foreground(ReactorTheme.SystemCritical)
                .TextWrapping(TextWrapping.WrapWholeWords)
                .AutomationId("CopilotUsageErrorText")
            : ValueRow("Reset time", reset);

        return MaterialCard(
            VStack(8,
                header,
                ValueRow("Used / entitlement", usedAndEntitlement)
                    .AutomationId("CopilotUsageUsedEntitlementRow"),
                bottomRow),
            highContrast)
            .AutomationId("CopilotUsageCreditsCard");
    }

    private static Element ValueRow(string label, string value) =>
        (Grid(
            [GridSize.Star(), GridSize.Star()],
            [GridSize.Auto],
            [
                Caption(label)
                    .Foreground(ReactorTheme.SecondaryText)
                    .TextWrapping(TextWrapping.WrapWholeWords)
                    .Grid(row: 0, column: 0),
                Body(value)
                    .TextAlignment(TextAlignment.Right)
                    .TextWrapping(TextWrapping.WrapWholeWords)
                    .Grid(row: 0, column: 1),
            ]) with
        {
            ColumnSpacing = 12,
        });

    private static string FormatCount(long value) =>
        value.ToString("N0", CultureInfo.CurrentCulture);

    private static string FormatReset(DateTimeOffset? resetAt) =>
        resetAt is { } value
            ? value.ToLocalTime().ToString(
                "MMMM d, yyyy h:mm tt",
                CultureInfo.GetCultureInfo("en-US"))
            : "--";

    private static BorderElement Page(Element content, bool highContrast)
    {
        var page = Border(content)
            .Padding(8)
            .CornerRadius(8);

        return highContrast
            ? page
                .Background(ReactorTheme.Ref("SystemColorWindowColorBrush"))
                .WithBorder(
                    ReactorTheme.Ref("SystemColorWindowTextColorBrush"),
                    2)
                .Set(border =>
                    border.BackgroundSizing = BackgroundSizing.InnerBorderEdge)
            : page;
    }

    private static BorderElement MaterialCard(
        Element content,
        bool highContrast) =>
        Border(content)
            .Padding(12)
            .CornerRadius(8)
            .Background(highContrast
                ? ReactorTheme.Ref("SystemColorWindowColorBrush")
                : ReactorTheme.Ref("LayerOnAcrylicFillColorDefaultBrush"))
            .WithBorder(
                highContrast
                    ? ReactorTheme.Ref("SystemColorWindowTextColorBrush")
                    : ReactorTheme.SurfaceStroke,
                highContrast ? 2 : 1)
            .Set(border =>
                border.BackgroundSizing = BackgroundSizing.InnerBorderEdge);
}
