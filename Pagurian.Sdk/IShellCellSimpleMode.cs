namespace Pagurian.Sdk;

// Optional presentation contract implemented by the persistent ShellCell.
// Cells without this interface support Normal mode only.
//
// The host calls SetSimpleMode on the UI thread when taskbar capacity changes.
// Implementations must be idempotent, update presentation state synchronously,
// and call NotifyChanged so each view re-renders and the
// tray can re-measure. Simple mode should be a narrower icon/summary
// presentation; the host never interprets domain-specific state.
public interface IShellCellSimpleMode
{
    bool IsSimpleMode { get; }

    void SetSimpleMode(bool simple);
}
