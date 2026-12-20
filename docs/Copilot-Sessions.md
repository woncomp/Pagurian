# Copilot session ownership and status

The Copilot Sessions shell publishes one cell per **resolved, named display
owner**, not per hook `sessionId`. No settings, hook commands, or payload
formats change. These icon rules do not change the separate Copilot SDK shell.

Both Copilot Sessions and Copilot SDK billboards show **Close** only when the
session's aggregate status is `Idle` (including after acknowledging `Done`).
Closing removes that session's Shell Cell from the tray and dismisses its
billboard; it does not stop tracking, end/archive the session or delete data.
The cell returns when the same session receives a new valid event: an owner
or child hook for Copilot Sessions, or a newly processed persisted event for
Copilot SDK. Metadata updates, UI refreshes and SDK polls without new events
do not restore it. Suppression is per Shell instance and lasts only for the
current run; normal session ending and app restart retain existing discovery.

## Identity

- Own `workspace.yaml` with `client_name: github/autopilot` identifies an
  independently persisted Copilot App session. Even a `create_session`
  child remains independent; App UI ancestry is not task ancestry.
- Display ownership and client branding are separate. `github/cli` selects
  the CLI icon; `vscode` and `vscode-agent-host` select VS Code. These exact
  markers were checked against the local CLI 1.0.83 native producer
  (`sessionConstantsCliClientName()` and the telemetry client allowlist).
  Unsupported explicit markers select **Other**, not a CLI brand. All explicit
  non-App clients retain independent/CLI ownership behavior. This supports
  only VS Code sessions already sending these hooks, not built-in Chat ingestion.
- App task relationships come from explicit lifecycle fields or the owning
  App session's `events.jsonl` records: `subagent.started` and
  `subagent.completed` carry the child in the **top-level `agentId`**.
  Nested tasks resolve to the independently persisted App owner. Published
  nodes retain their immediate task parent and their **own** name. The
  documented `subagent.started.data.parentId` is a task parent; top-level
  event `parentId` is an event-chain link and is never session ancestry.
  `agentDisplayName` / `agentName` supplies task names; missing names use IDs.
- A `transcriptPath` hint is accepted only for an `events.jsonl` under the
  configured local session-state directory whose owner is a confirmed App
  session. Shared cwd, trace ID, name, and missing workspace files prove
  nothing. A hint identifies an owner, not an immediate parent; it cannot
  flatten a nested tree. Conflicting immediate parents (even within the same
  owner) and cyclic claims stay unresolved.
- An independently displayed root must have positive client metadata. A source
  without its own non-empty `client_name` is not promoted to an independent
  CLI session merely because it has a CLI parent; it remains unresolved and
  has no cell. App task children may still lack their own marker because they
  inherit the confirmed App root's ownership.
- Unknown sources wait **without a cell or timeout fallback**. Their latest
  event and reduced status (including permission ownership) are retained,
  not an unbounded queue of raw events. A resolution batch attaches that
  state atomically, so a task agent never flashes an independent cell.

The resolver polls off the UI thread (500 ms idle cadence, wake on hooks).
Observed IDs, explicit parents, and validated transcript hints are checked
for delayed metadata. Background discovery additionally admits local App
roots whose workspace or transcript was written within seven days, allowing
attachment before a root hook arrives. A known/observed older root is still
eligible; an unobserved root inactive for more than seven days may require a
new root hook, hint, or transcript write before its children resolve **unless
positive App loaded-session evidence admits it directly**. That separate
discovery pass has no age cutoff. Discovery of metadata or database rows alone
does not publish unrelated root cells.

Each pass examines up to 256 discovery directories and 256 candidate metadata
files, and advances up to 16 transcripts by at most 256 KiB / 512 lines each.
Transcript offsets retain partial lines and detect truncation/replacement.
Metadata is limited to 64 KiB. Transcript lines can span passes and are now
bounded at **2 MiB**, accommodating current model-call records over 500 KB.
JSON parsing is background-only, depth-limited to 32; the bounded line/document
is released after scalar projection. Prompts, messages and tool results are
not retained in telemetry models. Oversized/malformed records yield throttled
reason codes and Partial coverage, never payload logging. Large histories need
multiple passes. Telemetry is bounded to 512 sources and 65,536 observations
overall (at most 8,192 per source); eviction is explicitly Partial.
cwd is display metadata only, never ownership evidence.
Positive identity evidence is cached for the resolver lifetime, including
across transcript rotation and multi-turn child completion. Client identity
is immutable for a session; partial rewrites cannot downgrade a known App root
to CLI. Incomplete App-marker prefixes remain unknown. `workspace.yaml` is
parsed as real YAML — App-written `name` values may be block or folded
scalars with embedded newlines (chomping trailers are trimmed) — and a
malformed document is ignored without erasing cached positive evidence.

## Icon admission and directory cleanup

Every independent App, CLI, VS Code and Other owner must have a nonblank
`name` read from its own `workspace.yaml` before a cell is published.
An ID fallback, project/cwd label or a child's name does not qualify.
There is no transcript naming-event or `rename_session` tool-call requirement.
Sources without names still reduce hooks, blockers, task relationships and
details; metadata polling publishes the latest state once the name arrives,
without requiring another hook. Names alone cannot admit historical roots.
Unnamed task children continue to aggregate under a named owner. Once a name
is confirmed, partial/empty/malformed rewrites do not erase it; later valid
names update the same cell.

`CopilotSessionDirectoryReader` checks the **currently published owner IDs**
every **10 seconds**, on the existing resolver worker using monotonic time.
No extra UI timer, database query, transcript read or historical-directory
enumeration is added for cleanup. A sweep checks all displayed owners with
linear attribute probes; hook wakes do not accelerate its periodic cadence.
An empty icon set performs no cleanup I/O.

Only explicit file/path-not-found for that owner's entire session directory,
under an accessible non-reparse session-state root, is **Missing**. The root
is checked again before accepting absence, so disappearance of the common
root does not look like deletion of every session. Access denial, other I/O
errors, unexpected path types or reparse points are **Unknown**, preserve
visibility and emit throttled payload-free diagnostics. Missing only
`workspace.yaml`, `events.jsonl` or a runtime lock is not directory deletion.
Child directories are not independent icon-cleanup targets.

Confirmed Missing removes exactly that owner's cell through the existing
`SessionEnded`/`RemoveCell` path; the host also dismisses its billboard.
This does not require Idle, `sessionEnd`, a database check or an additional
grace period. It never deletes Copilot files, updates its database or kills
processes. Normal Idle/turn completion/detach with a surviving directory
remains unchanged.

Directory removal is a separate presentation fence from App archive/exit.
Cached identity and ordinary lifecycle snapshots cannot resurrect a removed
icon. Recovery requires a **new own hook after the deletion fence**, a present
directory and a **fresh successful read of its own nonblank name**. A new hook
requests verification on the resolver worker; polling can finish that
verification if the directory/name arrives later. Mere directory recreation
or a previously cached name is insufficient. Removed icons leave the periodic
target set until eligible to reappear.
Old blockers/task activity do not resume with the icon, while new hook state
and retained conversation history/usage survive. App archive/exit and
independent-client terminal-end constraints still apply.

Worker batches carry directory versions and owner revisions. A later hook,
ownership change or new cell lifetime invalidates an older in-flight result.
Tracker Stop invalidates all queued batches, and multiple Shell instances
share one resolver and cleanup schedule.

## Source state and lifecycle

Each source owns its current permission blocker independently:

| Hook | Source contribution |
| --- | --- |
| `sessionStart` | Idle; can reopen an ended CLI generation, not an archived App root |
| `preToolUse` with `toolName=ask_user` | Blocked while waiting for the user; no permission hook required |
| `userPromptSubmitted`, other `preToolUse`, `postToolUse`, `postToolUseFailure` | Working; clears only this source's blocker |
| `permissionRequest` | Blocked; preserves this source's original blocked-since |
| `agentStop` | Idle; clears only this source's blocker, not a session exit |
| App `subagentStart` with `agentId` | Activates that child as Working |
| App `subagentStop` with `agentId` | Deactivates that child; keeps its identity for resume |
| Child `sessionEnd` | Ends that source, never removes the root cell |
| App root `sessionEnd(reason=complete)` | Idle for that source; retains cell and other sources' work |
| App root `sessionEnd` with absent/other reason | Source-local Idle; persistent visibility awaits authoritative evidence |
| Independent CLI/VS Code/Other `sessionEnd` | Removes its cell and ends its generation |
| Other hooks | Received-hook summaries only; no status transition |

For CLI, subagent lifecycle hooks remain details-only; they do not clear or
remove another independently displayed session.

`ask_user` uses the same per-source blocker aggregation and one-second
Blocked-entry debounce as `permissionRequest`. Its `postToolUse` or
`postToolUseFailure` returns that source to Working; other sources' blockers
remain intact. When the final blocker clears, Working is displayed immediately.
Repeated waiting signals preserve the original blocked-since timestamp.
At equal `preToolUse` timestamps the waiting signal wins over ordinary work;
older hooks cannot undo a newer completion.

The aggregate is **Blocked > Working > Done > Idle** over active members. The
one-second visual debounce applies only to **entering Blocked**: the aggregate
must stay continuously Blocked for one second before the existing timer commits
it. Until then the previous visible state is retained. Any non-Blocked aggregate
(Working, Done or Idle) is displayed immediately and cancels the pending candidate;
subsequent Blocked re-entry starts a fresh interval. Permission ownership and
end bookkeeping remain immediate. A sibling cannot clear a blocker or restart
an unchanged Blocked candidate's timer, even when blocker ownership changes.
A newly discovered or restored Working/Idle group displays its state immediately;
a new Blocked group starts visually Idle while its entry interval elapses.

**Done** is a display-only aggregate state: it appears when an active member's
per-source state transitions from Working to Idle (agent/subagent stop or
session end), and each member still records its real per-source state of Idle.
Opening the billboard acknowledges the completion: the cell falls back to
ordinary Idle. New work (including a fresh `sessionStart`) supersedes a pending
completion. Status colors use one shared, theme-aware palette for both the tray
cell and the billboard badge: Done = green, Working = cyan, Blocked = caution
yellow, Idle/Unknown = neutral gray.

Hook `timestamp` (ISO timestamp or Unix milliseconds) orders each source.
Without it, the bridge's `ReceivedAt` is used. Duplicate/older status and
child lifecycle records do not undo newer work. Independent CLI-style exits
are ordered against explicit session starts, not activity: an exit remains
terminal even when newer work or permission arrived first. This lifecycle
evidence is retained while identity is unresolved. At equal timestamps a stop/idle
update loses to work/blocking; session exit remains terminal. If neither
timestamps nor a unique delivery ID distinguish old from new, perfect ordering
is impossible. Hook permission requests currently lack reliable `toolCallId`,
so ownership is intentionally **per session**, not per tool call.

An ended independent CLI-style root cannot be recreated by child events or late
resolver callbacks. Only a newer explicit root `sessionStart` reopens it; old
member state cannot cross that boundary. An App root instead follows the
archive/process visibility contract below. A child's `subagentStop` is resumable by later activity,
whereas its own `sessionEnd` requires a newer explicit `sessionStart` or App
`subagentStart`. Pending unknown-identity lifecycle evidence and own events
retain child timestamp ordering, so an older child exit cannot hide a newer permission.

Tree snapshots retain completed and ended children for the conversation
(the current explicit generation for independent CLI clients). These nodes continue contributing attributable usage, not active
status. `agentStop` means Idle, never Completed. Hookless known tasks show
Unknown status. Timestamped local transcript completion/shutdown can mark a
confirmed App task node terminal and exclude it from active aggregation when
at least as recent as its hook state. Completion permanently fences the old
permission, even after a later transcript start; transcript activity does not
replay Working/Idle or reopen roots. A fresh hook supersedes older transcript
lifecycle and starts a new blocker history if needed. App root transcript
`session.shutdown` is not archive, process exit, or a terminal root tree node.
An independent CLI root restart still fences old observations and hooks.

## App visibility and runtime generations

Three independent sources now describe a positively identified App root:

1. **Work:** hooks reduce each source's Idle/Working/Blocked state. Normal
   completion does not end the conversation or require another `sessionStart`.
2. **Archive:** `CopilotArchiveReader` reads local `.copilot\data.db` with
   Microsoft.Data.Sqlite, `Mode=ReadOnly`, no pooling, a one-second lock timeout,
   parameterized IDs and one deferred read transaction per batch. This is a
   normal WAL-aware reader, not an immutable connection or a copied main file.
   Schema capability checks require the observed mapping/archive columns.
   Direct `workspaces.session_id` and `workspace_session_aliases` mappings use
   **workspaces.archived_at**, even when `sessions.archived_at` disagrees.
   Only an unmapped, explicitly `session_type='chat'` row uses the session flag.
   Missing/dangling/conflicting mappings, unsupported schema, malformed archive
   values and unavailable reads are Unknown. `is_running=0` is never archive.
3. **App runtime:** `CopilotAppProcesses` reads only the bounded
   `.copilot\run\single-instance.owner` PID hint, validates the live
   `github.exe` full path, GitHub company metadata and creation time, and keeps
   process handles for actual exit observations. Session `inuse.<pid>.lock`
   timestamps must postdate a live `copilot.exe` or native `copilot-runtime.exe`
   instance whose ancestry leads to that exact App process instance. Both
   runtime hosts use the same validation; the native host must not leave
   hook-visible cells unbound and immune to App exit. Ancestor creation times
   reject PID reuse. SDK survival, session detach, missing hints and access denial are
   not archive/exit evidence. No credential files are read.

`CopilotAppLifecycleReader` runs inside the existing resolver worker. Each
pass examines up to 128 known IDs plus 128 resumably enumerated directories,
and at most 16 runtime locks per directory. A session is admitted to lifecycle
processing only after its ID has been observed through a hook; loaded evidence
for that observed ID has no seven-day age cutoff. Locks, workspace metadata and
database rows alone never create a root cell. It never enumerates all
unarchived database rows. New restoration requires positive App identity,
current load evidence **and** known nonarchived state after hook observation;
the own-name and directory-removal gates above also apply.
Unknown evidence keeps existing visibility and emits throttled payload-free
reason codes, but cannot create an unobserved root. Routine detach does not
remove an existing root.
Verified loaded-process ownership attaches to an already hook-visible root
even when archive state is Unknown, so a later confirmed App Exit can remove
it despite an unavailable database. This binding does not restore hidden or
historical roots, and a replacement process still resets the work generation.

Identity and lifecycle evidence reach the dispatcher as one versioned batch.
Archive hides exactly its root group; verified App exit hides only groups
bound to that process instance. An archive/exit visibility fence rejects older
hooks and snapshots. Newer hooks received while hidden retain reduced
per-source state, not a raw-event queue, without showing a cell. Positive
restoration then admits only work and task lifecycle evidence meeting the new
runtime/load fence; unrelated hook summaries cannot replace a pending blocker.
An unarchived root must have a new positive load timestamp
after its removal fence; neither a new hook nor an old surviving lock suffices.
Process replacement is keyed by PID **and creation time/path**, not PID alone.

The App **work epoch** is distinct from the conversation's telemetry epoch.
Loaded roots in a new process instance initially become Idle; old permissions,
active children and debounce candidates are reset. Fresh timestamped hooks
already delivered from that instance win over initial Idle, including their
blocker provenance and already committed visual status. Historical nodes,
received-hook summaries and attributable usage remain conversation-owned;
they do not replay work or activate old tasks. Final tracker Stop still clears
the in-memory tracker; a new tracker reads bounded transcript history again.

The Copilot module deploys `Microsoft.Data.Sqlite.dll`, SQLitePCLRaw core,
batteries and e_sqlite3 provider plus the matching native `e_sqlite3.dll`.
The explicit bundle dependency is pinned to SQLitePCLRaw 2.1.13 rather than the
provider's vulnerable older transitive minimum. x64 and ARM64 use their own
runtime assets; host SDK/Reactor/WinUI assemblies remain shared.

These database tables, process naming/company metadata and runtime lock files
are observed **internal** App contracts, not a stable public API or a
cryptographic authentication mechanism. Unsupported installations/permissions
fail conservatively to Unknown. A valid current-runtime lock is the positive
per-session attachment signal; this integration does not introspect SDK memory.
If that internal protocol changes, update the adapter and fixtures rather than
guess from transcript shutdown, cwd, UI closure, or process names alone.
Hooks carry no authenticated App generation ID. For delayed events without
source timestamps, the bridge's `ReceivedAt` records arrival order, not
necessarily the order in which events occurred.

## Local details and accounting

The shared incremental transcript reader projects `session.model_change`,
`model.model_call_started`, `model.model_call_success`, `assistant.usage`,
`session.usage_info`, successful `session.compaction_complete`, and
`session.usage_checkpoint`. Main-session model, reasoning, context tier,
context occupancy and limits remain main-session values, not group sums.
Each node's breakdown uses its own data.

- `modelInfo.capabilities.limits.max_context_window_tokens` and
  `max_prompt_tokens` are limits only. A model switch invalidates stale limits.
  Last-request `responseUsage.prompt_tokens` is input usage, **not current
  context occupancy**. Occupancy requires an explicit usage-info/compaction
  record. Missing values display Unavailable, not numeric zero.
- Input/output and cache read/creation tokens come from per-call usage.
  `copilotUsage.total_nano_aiu` (or SDK `totalNanoAiu`) is retained as an exact
  integer, displayed explicitly in **nano-AIU**.
- Stable provider request, API-call and service-request aliases deduplicate
  mirrored root/child events and overlapping SDK/model-call projections.
  Top-level `agentId` attributes a record to its source, but does not itself
  establish a task relationship. Independent roots reject foreign lifecycle
  projections. Records without sufficient call identity are not guessed.
- `totalNanoAiu` / `totalPremiumRequests` checkpoints are cumulative and can
  include children. The latest checkpoint replaces earlier checkpoints.
  They are shown separately as **reported session counters, not added**;
  they are neither own-agent usage nor attributable group totals. In particular,
  taking the maximum checkpoint is not proof of a disjoint group total.
- Group totals deduplicate the disjoint known call observations of all nodes,
  including completed/ended nodes. Persisted call coverage is conservatively
  **Partial**, not a claim of lifetime accounting. Conflicting mirrors,
  missing fields, eviction, replacement, overflow and unavailable nodes cannot
  silently become complete totals.
- Append/partial-line handling shares the identity cursor. Replacement removes
  projections from that transcript origin before rebuilding. Generation
  filtering for independent CLI generations discards older observations;
  App process restarts preserve conversation observations. A newly timestamped checkpoint alone
  cannot prove a new accounting interval.

There are no network, quota, account or resume calls. `CopilotUsageService`
and the separate account Usage shell are unrelated and unchanged. Unchanged
background detail snapshots reuse their identity publication; hook-only UI
updates reuse filtered details and computed totals.

## Session presentation and diagnostics

The tracker owns stable root `CopilotSession` objects. Shell notifications
concern owners only, so child activity, completion and exit do not replace
the owner's cell or close its billboard.

`Copilot Sessions` has an `Icon size` setting, persisted as
`settings.iconSize`: `medium` (the default for missing or invalid values) or
`large`. Changing it in the Shell editor takes effect after Save and updates
all of that shell's existing cells without restarting tracked sessions.
`Copilot SDK` is separate and always uses the Medium presentation.

Medium cells show two centered rows: packaged client icon plus aggregate
status text, then the cwd basename. All statuses/clients use one width
measured from the longest Idle/Working/Blocked caption with WinUI's actual
caption style, plus icon/spacing/padding, rounded to four DIPs. Text-scale
changes remeasure.

Large cells retain the taskbar-height and 16-DIP client/status icon size, but
their width is exactly 1.6 times the runtime-measured Medium width. The first
row is a client icon, a finite star column for the project name, and a status
icon. The star column consumes all space between both icons even when the
project name is short; long project names ellipsize. The second row spans the
cell and shows the session title with ellipsis. Large status icons use the
same theme-aware color policy as Medium status text: Idle is a hollow circle,
Working is an active WinUI progress ring, Blocked is a circle containing `!`,
and Unknown is a circle containing `?`; Done is a circle containing `✓`. In High Contrast, status visuals use
the system window-text brush. The host's tooltip callback exposes full
name/cwd. The three client icons deploy with the module and resolve with
`ModuleAssets`, never from developer installation/download paths.

When its surface lacks taskbar width, `Copilot Sessions` is the first shell
using host Simple mode. Only aggregate **Done or Idle** cells may compact;
Working, Blocked and Unknown always render their configured Medium/Large cell.
The reducer records when each aggregate entered Done/Idle (`InactiveSince`);
Done and Idle are both inactive, so acknowledging Done does not reset the time,
while resumed Work or a committed Block clears it until the next inactive
transition. Each Shell instance keeps its own Simple flag on
`CopilotSessionCell`, and the host planner compacts the oldest inactive
cells first within that Shell. A compact cell is fixed to the same measured
content width as the Metrics CPU/MEM cells (the `100%` caption width plus 12
DIP horizontal padding), renders only the 16-DIP client icon above the cwd
basename, and tail-ellipsizes that basename. Restoring Normal mode returns to
the configured Medium or Large presentation; the separate Copilot SDK shell
does not compact.

All tray-cell tooltips are host-managed native WinUI tooltips, with one
~400 ms initial dwell and immediate region/cell switching while visible.
Large cells tag the project caption (full project name) and session-name line
(full session name); Medium cells tag the project line. Other normal-cell
areas use the full session name and cwd. Narrow cells have no region tags:
hovering anywhere shows session name, project, status/client, and cwd together.
Missing cwd displays `Working directory unavailable`. Region text is refreshed
on view reconciliation; the host reads the current fallback while hovering.
The cell view never registers independent `.ToolTip()` labels. Billboard
tooltips remain ordinary WinUI tooltips.

The billboard has a 600-DIP width and 640-DIP content ceiling with a bounded
scroll viewport below the header. Its overview/header uses aggregate status.
Its session tree is a selectable single-line list: each row reuses the tray
cell's 16-DIP status-icon vocabulary (Idle = hollow circle, Working = active
progress ring, Blocked = circle containing `!`, Unknown = circle containing
`?`) followed by the status word and the node name. Any non-Active lifecycle
(Completed/Ended/Unknown) collapses to one uniform inactive mark: a grey
circle containing `✕`. Expansion survives snapshot updates, and the selected
row survives re-renders (falling back to the root when its node disappears).
A details Card below the tree shows the selected node's copyable ID, blocker
provenance (blocked-since and source), model/reasoning and usage rows, and
that node's recent hooks. Copy ID buttons copy the complete ID through the
clicked window's HWND-owned native clipboard and show checked
success/failure feedback, including contention. The billboard activates at
reveal (25H2 renders SystemBackdrop only for focused windows) and returns
focus on close.

In the details card, at most five received-hook rows show exactly
`HH:mm:ss eventType toolName`, local time, newest first, with `-` for missing
tool names; SDK sessions instead list their recent persisted events. Each row
is a bounded single line; no JSON, prompts, arguments, dates
or source IDs appear in these rows. Whitespace/control characters in labels
are normalized to keep the three fields on one line. Each unresolved source
retains five summaries; the per-node list reuses the same bounded buffer,
filtered by the owner's restart epoch. App completion and process changes
preserve conversation summaries without replaying work; CLI generation reset
and tracker teardown fence their histories. These are hooks, not transcript
replay.

Raw latest-hook compatibility fields remain internal, and hook-file logging
is unchanged; the billboard no longer renders raw payloads.
The reducer retains at most 256 transitions globally and exposes at most 64
per display owner. The module logger records source-attributed transitions
without payload values; resolver warning reason codes are throttled.

`HookEventLog` writes best-effort JSONL to
`%LOCALAPPDATA%\Pagurian\Copilot\`. Each bridge process lazily creates one
exclusive `hook-events-YYYYMMDD-HHmmss-fff.log`; concurrent processes never
overwrite a run file. When a new run file is created, only matching files
whose filesystem creation date is before today's local date are removed.
Same-day files, unrelated files, the unified daily `pagurian-*.log` files,
hook installation, and Copilot session files are untouched. The unified
module log uses the host logger. Tests redirect only their isolated fixture
environment.

Tracker consumers share one resolver/timer. Final Stop invalidates queued
callbacks before cancelling the worker, detaches the timer, clears members,
owners, routing and diagnostics, and does not synchronously wait for disk I/O
on the UI thread. No process is killed or relaunched.

## Regression validation

```powershell
.\tests\Verify-CopilotSessions.ps1 -Platform x64
.\tests\Verify-CopilotAppLifecycle.ps1 -Platform x64
dotnet build Pagurian.Modules.Copilot\Pagurian.Modules.Copilot.csproj -p:Platform=x64
.\tests\Verify-CopilotAppLifecycle.ps1 -Platform x64 -BundlePath `
  Pagurian\bin\x64\Debug\net10.0-windows10.0.22621.0\modules\Pagurian.Modules.Copilot
.\tests\Verify-CopilotSessionPresentation.ps1 -Platform x64
# Optional real clipboard roundtrip + contention; replaces clipboard contents:
.\tests\Verify-CopilotSessionPresentation.ps1 -Platform x64 -Clipboard
.\tests\Verify-ModuleIsolation.ps1 -Platform x64
```

Requires .NET SDK 10.0.302+ for the application build. The dependency-free
`net10.0` console fixture links the production identity index/resolver,
reducer and tracker, with a deterministic clock and a fake dispatcher/timer
boundary. Sanitized metadata/transcripts under repository `.vs/artifacts` cover App gating,
standalone sessions, unknown waiting, early child hooks, nested agents,
member blockers, stable root lifecycle, resume, duplicate/out-of-order events,
debounce, partial/rotated transcripts, and stop/start callbacks. It does not
read user transcripts, install a test framework, launch a WinUI window,
publish, or replace any active Pagurian bundle.

The separate SQLite fixture links production archive/process/lifecycle adapters,
injects fake process handles and creates local disposable databases under
`.vs/artifacts`. It covers direct/alias/standalone archive, WAL visibility and
concurrent writer transactions, bounded exclusive-lock waits, missing/schema-
changed databases, stale locks, PID reuse, ancestry and permission failures,
bounded old-metadata discovery, and no-hook archive/exit. Both CLI and native
runtime hosts are tested through the process reader, resolver and reducer:
turn completion and SDK exit retain cells, but owning App exit removes them
even after the owner hint disappears. `-BundlePath` also opens
its fixture WAL database through SQLite loaded by the production private
`ModuleLoadContext`, exercising deployed managed **and native** resolution.
The pure fixture covers deferred completion, blockers, archive/reload fences,
hidden root/child hooks before delayed restoration (including deferred child
identity and task start/stop/resume), Unknown-archive process ownership,
process-work reset versus retained telemetry and queued lifecycle callbacks after
Stop. No test reads a user's App database or terminates a real process.

The directory/name fixture uses injected monotonic time, directory attributes
and the existing dispatcher boundary. It checks all four client brands,
delayed/blank names, unnamed children, exact 10-second scheduling, zero
pre-deadline I/O, a 300-icon sweep, missing versus unavailable paths, root
loss, deletion/recreation, fresh-name recovery, stale results, archive/terminal
constraints and shared-tracker Stop/Start. Its real-file cases use only
disposable files under repository `.vs/artifacts`, not user session directories.

The presentation fixture mounts production cells/billboard through the host
BillboardSession in isolated nonactivating windows, without starting the
Copilot tracker, loading user configuration or installing hooks. It checks
icon-size parsing/preservation, Medium compatibility, live Large-to-Medium
updates, exact 1.6x Large width, two-row bounds, finite-column ellipsis,
the four Large status icons, compact Done/Idle presentation with the Metrics
cell width, Working's immediate Normal restoration, accessibility names,
equal variant widths,
bounded scrolling, local-vs-group state, absence of the permanently-unavailable
context rows, single-line tree rows with per-row status words, selection
following the tree, per-node recent-hook scoping, expansion/selection
preservation, exact recent rows, integer display and (when opted in) clipboard
readback/contention without activation. `-BuildOnly` skips UI. The recorded
interactive run used 100% display scale and exercised sampled Light/Dark
changes. High Contrast, other DPI settings and maximum system text scale still
require manual validation; the fixture does not change user accessibility
settings.
# SDK monitor companion

The separate **Copilot SDK** shell is documented in
[Copilot SDK sessions](Copilot-SDK-Sessions.md). It intentionally has
different membership and status semantics from this hook-based shell and may
show the same local session independently.
