# Isolated Copilot Usage presentation fixture

From the repository root:

```powershell
tests\Verify-CopilotUsagePresentation.ps1 -Platform x64
```

Use `mur check <project> -- -p:Platform=x64` instead when `mur` is installed.
The console must reach `PASS`, not just exit zero.

Like the existing presentation fixture, this mounts production components in
isolated windows. It links module source files (excluding `UsageShell`, whose
runtime startup is deliberately not exercised) and the production
`BillboardSession`. No SDK/module/shell startup, auth, hook installation,
user configuration writes, or main Pagurian process are involved.

The fake source supplies September 2026 in China. The in-memory host-style
draft supplies `ShellConfigurationProps` and exercises native UIA toggles,
Save, Revert, discard/reopen, per-shell independence, and disposal.
The Usage configuration Account section is collapsible; signed-in fixtures
show the account login in the expander header, omit the Login button, and keep
the expanded details free of the duplicate login row/card.
Other probes cover raw/endpoint marker coordinates, label clamping,
long/scaled labels, Sunday-first padding, measured equal calendar columns,
stable content width on toggles/parent growth/month labels, two reserved text
rows and temporal states (including disabled dates), shared draft tint/saturation,
the Settings tray-indicator radio picker (single-row -6..+6 previews for both
tinted pulse icons and color emojis, plus draft/Save/Revert), both tray cell
modes (default tinted pulse and 16-DIP Segoe UI Emoji with unavailable `?` and
±6 saturation) with unchanged top-bar position and bottom-label baseline,
estimated cycles, zero workdays, day/reset observation, and the Metrics
12-DIP-label baseline in a 48-DIP cell.
The isolated Usage billboard also exercises the final History bar chart
with synthetic account samples: username-only title-row placement, account
updates and missing-account behavior, card ordering, 60-day projection, three
20-day pages, PipsPager centered near the Today arrow with accessible click
targets while the History heading stays at the top and the chart retains its
16-DIP offset,
all seven native vector weekday symbols (Sunday-first date mapping, accessible
image names, 24-unit geometry, round strokes, 14-DIP centered placement,
theme changes and system-color High Contrast strokes after repeated paging),
month/day markers with ticks, an edge-clamped two-line
Today label in the History heading with a 12-DIP card-top inset while the
History heading stays at its original height
and a 14-DIP arrow touching the plot top without changing chart geometry,
rounded full-column hover targets and multiline tooltips, and visible
neutral no-sample placeholders and green zero-use bars after repeated paging,
bar heights, observed/today values, a yellow `?` estimate, hover text, and
green-through-5% / 10% red thresholds. History file errors and no-history
messages appear beneath the chart. High Contrast probes verify a
system-color fill with the visible estimate marker. Separate temporary-directory storage
and reset/gap projection checks run in `tests\Verify-CopilotSessions.ps1`.
History hover probes exercise synchronous outline/tooltip opening, top placement,
unchanged column geometry, first-sample and estimated starting totals, child
traversal, exit, theme updates and disposal while a hovered page is replaced.

Screenshots are written to `.vs/artifacts/copilot-usage-ui`. Normal views use
`RenderTargetBitmap`; the isolated billboard uses a screen read of only its
own HWND bounds because acrylic is not captured faithfully by that API.
Rich balance and disabled-date tooltips are opened in controlled native
`ToolTip` wrappers with the production content, not simulated with a second
window. Tests check the whole-row hit area, accessible help, legend colors,
effective Settings theme changes, and open-tooltip disposal on unmount.
Settings and Billboard balance labels reuse the tinted pulse silhouette. Palette checks cover
opaque blue only at rounded zero, neutral unavailable text, unchanged nonzero
ramps, the 13-square +6-to-minus-6 preview, and Surplus/On track/Over budget
legend ordering. Both Settings and Billboard leading icons are checked for
asset identity, shared tint, first-line alignment, and unclipped bounds.
Tooltip PNGs capture the rendered content on a transparent background.
The calendar is stressed at 150%, 200%, and 250% local font size; horizontal
overflow remains scrollable rather than squeezing the measured columns.

On locked/restricted desktops a uniform-black screen read is reported as an
unavailable compositor capture and no misleading billboard PNG is retained.

Limitations: UIA toggles exercise the native keyboard-equivalent pattern, not
physical key injection or physical pointer hover. High Contrast tests exercise the system-color branch
without changing OS/user settings. Text-size stress is local to fixture controls;
only the current display's actual rasterization scale is measured. The in-memory
host draft tests do not exercise the real host's confirmation dialog or disk IO.
