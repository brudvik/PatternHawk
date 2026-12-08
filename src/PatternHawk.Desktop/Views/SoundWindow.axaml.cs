using Avalonia.Controls;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Desktop.Views;

public partial class SoundWindow : Window
{
    public SoundWindow()
    {
        InitializeComponent();
    }

    public SoundWindow(SoundEditorViewModel vm)
        : this()
    {
        DataContext = vm;
        vm.CloseRequested += (_, _) => Close();
    }
}
