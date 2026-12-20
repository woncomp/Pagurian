using Microsoft.UI.Reactor.Core;

namespace Pagurian.Sdk;

// Persistent identity and behavior, independent of Reactor-owned view instances.
public abstract class ShellFace
{
    private Shell? _owner;

    public Shell Owner => _owner ?? throw new InvalidOperationException("The cell has not been added to a shell.");

    internal string Key { get; } = Guid.NewGuid().ToString("N");

    protected IThemeService Theme => Owner.Theme;

    protected Logger Log => Owner.Log;

    public event Action? Changed;

    protected void NotifyChanged() => Changed?.Invoke();

    internal void Bind(Shell owner)
    {
        if (_owner != null)
            throw new InvalidOperationException("A cell can only be added once.");
        _owner = owner;
    }

    public abstract Element CreateComponent();

    protected Element View<TView>() where TView : Component =>
        new ComponentElement(typeof(TView), this);

    /// <summary>Fallback for untagged cell regions. The host owns tooltip timing and rendering.</summary>
    public virtual string? GetTooltip() => null;

    /// <summary>Formatted fallback for untagged regions. Return null to use <see cref="GetTooltip"/>.</summary>
    public virtual CellTooltipContent? GetTooltipContent() => null;

    protected internal virtual Billboard? CreateBillboard() => null;

    public virtual void OnClicked() => ToggleBillboard();

    protected void ShowBillboard() => Owner.Channel?.ShowBillboard(this);

    protected void HideBillboard() => Owner.Channel?.HideBillboard(this);

    protected void ToggleBillboard() => Owner.Channel?.ToggleBillboard(this);
}

public abstract class ShellFaceView<TCell> : Component<TCell> where TCell : ShellFace
{
    protected TCell Cell => Props;

    protected IThemeService Theme => Cell.Owner.Theme;

    protected Logger Log => Cell.Owner.Log;

    protected TCell UseCell()
    {
        var cell = Cell;
        var theme = Theme;
        var (_, setVersion) = UseState(0);
        var version = UseRef(0);
        UseEffect(() =>
        {
            void OnChanged() => setVersion(++version.Current);
            cell.Changed += OnChanged;
            theme.Changed += OnChanged;
            return () =>
            {
                cell.Changed -= OnChanged;
                theme.Changed -= OnChanged;
            };
        }, cell, theme);
        return cell;
    }
}
