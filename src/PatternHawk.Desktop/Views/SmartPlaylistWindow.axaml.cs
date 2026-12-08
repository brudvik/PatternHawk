using Avalonia.Controls;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Desktop.Views;

public partial class SmartPlaylistWindow : Window
{
    public SmartPlaylistWindow()
    {
        InitializeComponent();
    }

    public SmartPlaylistWindow(SmartPlaylistEditorViewModel vm)
        : this()
    {
        DataContext = vm;
        vm.CloseRequested += (_, _) => Close();
    }
}
