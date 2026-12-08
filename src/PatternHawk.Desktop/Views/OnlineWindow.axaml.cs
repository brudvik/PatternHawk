using Avalonia.Controls;
using Avalonia.Input;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Desktop.Views;

public partial class OnlineWindow : Window
{
    public OnlineWindow()
    {
        InitializeComponent();
        Opened += (_, _) => this.FindControl<TextBox>("QueryBox")?.Focus();
    }

    public OnlineWindow(OnlineViewModel vm)
        : this()
    {
        DataContext = vm;
    }

    private void OnResultDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is OnlineViewModel vm) vm.PlayCommand.Execute(null);
    }

    /// <summary>Enter on a result plays it, as a double-click does (and does not search again).</summary>
    private void OnResultKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || DataContext is not OnlineViewModel vm) return;
        vm.PlayCommand.Execute(null);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        Close();
        e.Handled = true;
    }
}
