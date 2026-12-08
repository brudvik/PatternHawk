using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Desktop.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        DataContext = new AboutViewModel();
    }

    private AboutViewModel Vm => (AboutViewModel)DataContext!;

    private async void OnEmailClick(object? sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri($"mailto:{AboutViewModel.AuthorEmail}?subject=PatternHawk"));

    private async void OnSourceClick(object? sender, RoutedEventArgs e) =>
        await Launcher.LaunchUriAsync(new Uri(AboutViewModel.SourceUrl));

    private async void OnCopyClick(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is { } clipboard) await clipboard.SetTextAsync($"{Vm.Selected.Name} ({Vm.Selected.License})\n{Vm.Selected.Url}\n\n{Vm.SelectedText}");
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Shows the newest crash report in the file manager, or the (empty) Logs folder.</summary>
    private void OnCrashLogsClick(object? sender, RoutedEventArgs e)
    {
        if (Program.Crash is not { } log) return;
        Directory.CreateDirectory(log.Folder);
        Services.FileLocation.Reveal(log.Reports().FirstOrDefault() ?? log.Folder);
    }
}
