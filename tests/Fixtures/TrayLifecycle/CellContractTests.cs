using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Pagurian.Sdk;
using static Microsoft.UI.Reactor.Factories;

sealed class CellContractTests
{
    private sealed class TestShell : Shell
    {
        internal T Register<T>(T cell) where T : ShellCell => AddCell(cell);
        internal void Remove(ShellCell cell) => RemoveCell(cell);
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
        public void ShowBillboard(ShellCell cell) => Shows++;
        public void HideBillboard(ShellCell cell) => Hides++;
        public void ToggleBillboard(ShellCell cell) => Toggles++;
    }

    internal sealed class TestCell : ShellCell
    {
        internal string Text = "initial";
        internal int Mounts, Unmounts, Renders;
        internal void Change() { Text = "changed"; NotifyChanged(); }
        internal void Show() => ShowBillboard();
        internal void Hide() => HideBillboard();
        public override string? GetTooltip() => Text;
        protected internal override Billboard? CreateBillboard() => new TestBillboard();
        public override Element CreateComponent() => View<TestView>();
    }

    private sealed class CustomClickCell : ShellCell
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

    public sealed class TestView : ShellCellView<TestCell>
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
            return TextBlock(cell.Text);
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
        _cell.Change();
        Require(_cell.GetTooltip() == "changed", "tooltip did not read current cell state");
    }

    internal void FlipTheme()
    {
        Require(_cell.Renders >= _renders + 2, "NotifyChanged did not rerender both views");
        _renders = _cell.Renders;
        _theme.Flip();
    }

    internal void Close()
    {
        Require(_cell.Renders >= _renders + 2, "theme change did not rerender both views");
        _window.Close();
    }

    internal void VerifyClosed()
    {
        Require(_cell.Unmounts == 2 && _theme.Subscribers == 0, "cell view subscriptions leaked on unmount");
        _renders = _cell.Renders;
        _cell.Change();
        _theme.Flip();
        Require(_cell.Renders == _renders, "unmounted cell view rerendered");
        Console.WriteLine("Persistent cell contract passed: ownership, callbacks, removal, two live views, changes and teardown.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
