using Avalonia.Controls;
using Avalonia.Interactivity;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Desktop.Views;

public partial class BatchExportWindow : Window
{
    public BatchExportWindow()
    {
        InitializeComponent();
    }

    public BatchExportWindow(BatchExportViewModel vm)
        : this()
    {
        DataContext = vm;
        // Closing the window stops an export that is still running; the files done so far stay.
        Closing += (_, _) => vm.CancelCommand.Execute(null);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
