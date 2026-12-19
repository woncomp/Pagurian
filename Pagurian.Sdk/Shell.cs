using System.Text.Json;

namespace Pagurian.Sdk;

// A configured shell instance: the unit the tray directly manages, the target
// of "Pagurian.exe post {id}" messages, and the container of ShellFaces.
// Shells are plain objects (not Reactor components); rendering happens in the
// cells. A shell with zero cells occupies no tray space — dynamic shells
// (e.g. Copilot) stay empty until events arrive and then AddCell/RemoveCell.
public abstract class Shell
{
    private readonly List<ShellFace> _cells = new();

    // Persistent 4-digit id from config.json, injected by the host before
    // Startup. This is the id `post` addresses.
    public string InstanceId { get; internal set; } = "";

    // The config entry's optional "settings" object, passed through verbatim
    // (the host never parses it; the schema belongs to the shell kind).
    public JsonElement? Settings { get; internal set; }

    public IThemeService Theme { get; internal set; } = null!;

    public Logger Log { get; internal set; } = Logger.For("shell");

    internal IShellHostChannel? Channel { get; set; }

    internal IReadOnlyList<ShellFace> Cells => _cells;

    // Called after the host has injected InstanceId/Settings/Theme/Log.
    // Bring heavy resources online here (samplers, hook files, listeners).
    public virtual void Startup() { }

    // Called when the shell leaves the tray (app quit). Take resources
    // offline; remaining cells are dropped with it.
    public virtual void Shutdown() { }

    // A "Pagurian.exe post {id} <cmd> [args...]" message addressed to this
    // shell. Runs on the UI thread.
    public virtual void OnMessage(ShellMessage message) { }

    // Called on the UI thread after a saved configuration changes Settings
    // for an already-running shell. Initial settings are available before
    // Startup and do not trigger this callback.
    public virtual void OnSettingsChanged() { }

    protected TCell AddCell<TCell>(TCell cell) where TCell : ShellFace
    {
        ArgumentNullException.ThrowIfNull(cell);
        cell.Bind(this);
        _cells.Add(cell);
        Channel?.NotifyCellsChanged();
        return cell;
    }

    protected void RemoveCell(ShellFace cell)
    {
        if (_cells.Remove(cell))
        {
            Channel?.HideBillboard(cell);
            Channel?.NotifyCellsChanged();
        }
    }
}
