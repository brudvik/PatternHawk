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
}
