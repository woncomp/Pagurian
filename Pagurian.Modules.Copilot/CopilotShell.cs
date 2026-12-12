using Pagurian.Sdk;

namespace Pagurian.Modules.Copilot;

// The Copilot activator shell: zero cells while no Copilot CLI session is
// tracked (occupying no tray space), one SessionCell per resolved display owner.
// App task children share their root; independently persisted sessions do not.
// Startup registers the CLI hook file pointing at this shell's persistent id
// and starts the session tracker; hook events arrive via OnMessage through
// the host's post pipeline ("Pagurian.exe post {id} hook <event>").
[Shell(
    DisplayName = "Copilot Sessions",
    PreviewIcon = "Assets/copilot-app.png",
    ConfigurationView = typeof(CopilotConfiguration))]
public sealed class CopilotShell : Shell
{
    private readonly Dictionary<string, CopilotSessionCell> _cells = new();
    private readonly CopilotSessionCellVisibility _visibility = new();
    private CopilotSessionIconSize _iconSize;

    public override void Startup()
    {
        _iconSize = CopilotSettings.Clients(Settings).IconSize;
        CopilotSessionTracker.SessionStarted += OnSessionStarted;
        CopilotSessionTracker.SessionEnded += OnSessionEnded;
        CopilotSessionTracker.UiChanged += OnTrackerChanged;
        CopilotSessionTracker.Start(Log);
        foreach (var session in CopilotSessionTracker.Sessions)
            OnSessionStarted(session);
        CopilotHookInstaller.Install(InstanceId);
    }

    public override void Shutdown()
    {
        CopilotSessionTracker.SessionStarted -= OnSessionStarted;
        CopilotSessionTracker.SessionEnded -= OnSessionEnded;
        CopilotSessionTracker.UiChanged -= OnTrackerChanged;
        CopilotSessionTracker.Stop();
        foreach (var model in _cells.Values)
            CopilotStatusColors.Drop(model.Session);
        foreach (var cell in _cells.Values)
            RemoveCell(cell);
        _cells.Clear();
        _visibility.Clear();
        CopilotHookInstaller.Uninstall();
    }

    public override void OnMessage(ShellMessage message)
    {
        if (message.Command != "hook" || message.Args.Count == 0)
        {
            Log.Warn($"ignoring post message with command \"{message.Command}\"");
            return;
        }

        HookEventLog.Write(message.Args[0], message.Payload);
        CopilotSessionTracker.HandleHookEvent(message.Args[0], message.Payload, message.ReceivedAt);
    }

    private void OnSessionStarted(CopilotSession session)
    {
        if (_cells.ContainsKey(session.SessionId) || !_visibility.ShouldShow(session))
            return;
        _cells[session.SessionId] = AddCell(
            new CopilotSessionCell(session, _iconSize, () => DismissSession(session)));
    }

    private void DismissSession(CopilotSession session)
    {
        if (session.Status != CopilotSessionStatus.Idle ||
            !_cells.TryGetValue(session.SessionId, out var cell) ||
            !ReferenceEquals(cell.Session, session))
            return;
        _cells.Remove(session.SessionId);
        _visibility.Dismiss(session);
        CopilotStatusColors.Drop(session);
        RemoveCell(cell);
    }

    private void OnTrackerChanged()
    {
        foreach (var model in _cells.Values)
            model.EnforceSimpleModeEligibility();
        foreach (var dismissed in _visibility.DismissedSessions)
            if (CopilotSessionTracker.Find(dismissed.SessionId) is { } session)
                OnSessionStarted(session);
    }

    public override void OnSettingsChanged()
    {
        var next = CopilotSettings.Clients(Settings).IconSize;
        if (next == _iconSize)
            return;
        _iconSize = next;
        foreach (var model in _cells.Values)
            model.SetIconSize(next);
    }

    private void OnSessionEnded(CopilotSession session)
    {
        _visibility.Forget(session);
        CopilotStatusColors.Drop(session);
        if (_cells.Remove(session.SessionId, out var cell))
            RemoveCell(cell);
    }
}
