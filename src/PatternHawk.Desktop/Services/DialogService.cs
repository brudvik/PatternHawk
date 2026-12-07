using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PatternHawk.Desktop.Localization;
using PatternHawk.Desktop.ViewModels;
using PatternHawk.Desktop.Views;

namespace PatternHawk.Desktop.Services;

public sealed class DialogService(Window owner) : IDialogService
{
    private static readonly string[] ModulePatterns =
    [
        "*.mod", "*.s3m", "*.xm", "*.it", "*.mptm", "*.ahx", "*.hvl", "*.669", "*.mtm", "*.stm", "*.ult",
        "*.med", "*.okt", "*.far", "*.dbm", "*.mo3", "*.umx", "*.zip", "mod.*", "ahx.*",
    ];

    public async Task<IReadOnlyList<string>> PickModuleFilesAsync()
    {
        var loc = Loc.Instance;
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = loc.Get("Dialog.OpenModules"),
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(loc.Get("Dialog.ModuleFiles")) { Patterns = ModulePatterns },
                new FilePickerFileType(loc.Get("Dialog.AllFiles")) { Patterns = ["*"] },
            ],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault();
    }

    public Task ShowAboutAsync() => new AboutWindow().ShowDialog(owner);
}
