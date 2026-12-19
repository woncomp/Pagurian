using Pagurian.Sdk;
using Microsoft.UI.Reactor.Core;

namespace Pagurian.Modules.Copilot;

// Presentation settings are shell-instance-owned. Session state stays shared
// between tracker consumers while this cell allows one shell to rerender
// without changing another shell's presentation. Simple mode is part of that
// presentation; the shared session only contributes status/inactivity evidence.
abstract class SessionCell(CopilotSession session, Action? dismiss) : ShellFace
{
    public CopilotSession Session { get; } = session;

    public virtual CopilotSessionIconSize IconSize => CopilotSessionIconSize.Medium;

    public override Element CreateComponent() => View<SessionCellView>();

    public override string? GetTooltip() =>
        $"{Session.Name}\n{(string.IsNullOrWhiteSpace(Session.Cwd) ? "Working directory unavailable" : Session.Cwd)}";

    protected override Billboard? CreateBillboard() => new SessionBillboard(Session, dismiss ?? (() => { }));
}

sealed class CopilotSdkSessionCell(CopilotSession session, Action? dismiss = null) : SessionCell(session, dismiss)
{
    public override string? GetTooltip()
    {
        var health = Session.SdkReadHealth == CopilotSdkReadHealth.Healthy
            ? "SDK persisted-event inference"
            : $"SDK data {Session.SdkReadHealth}";
        return $"{base.GetTooltip()}\n{health}";
    }
}

sealed class CopilotSessionCell : SessionCell, IShellFaceSimpleMode, IShellFaceSimpleModePolicy
{
    private bool _simple;
    private CopilotSessionIconSize _iconSize;

    public CopilotSessionCell(CopilotSession session, CopilotSessionIconSize iconSize, Action? dismiss = null)
        : base(session, dismiss)
    {
        _iconSize = iconSize;
    }

    public override CopilotSessionIconSize IconSize => _iconSize;

    public bool IsSimpleMode => _simple;

    public override string? GetTooltip() => IsSimpleMode
        ? $"{Session.Name}\nProject: {Session.ProjectName}\nStatus: {Session.Status} ({Session.ClientMarker ?? CopilotModule.ClientLabel(Session.Client)})\n" +
            (string.IsNullOrWhiteSpace(Session.Cwd) ? "Working directory unavailable" : Session.Cwd)
        : base.GetTooltip();

    // Only inactive aggregates compact: compact presentation has no status
    // surface, so Working/Blocked/Unknown must stay in their full cell.
    public bool CanUseSimpleMode => Session.Status is CopilotSessionStatus.Idle or CopilotSessionStatus.Done;

    public long SimpleModePriority => Session.InactiveSince?.UtcTicks ?? long.MaxValue;

    public void SetIconSize(CopilotSessionIconSize iconSize)
    {
        if (IconSize == iconSize)
            return;
        _iconSize = iconSize;
        NotifyChanged();
    }

    public void SetSimpleMode(bool simple)
    {
        if (simple && !CanUseSimpleMode)
            return;
        if (_simple == simple)
            return;
        _simple = simple;
        NotifyChanged();
    }

    // Called from the shell's tracker change handler before cells observe the
    // same notification, so a session that resumed work never renders compact.
    internal void EnforceSimpleModeEligibility()
    {
        if (!CanUseSimpleMode)
            SetSimpleMode(false);
    }
}
