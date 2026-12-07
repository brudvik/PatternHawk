using Avalonia.Controls;
using Avalonia.Platform.Storage;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Desktop.Services;

public sealed class DialogService(TopLevel owner) : IDialogService
{
    private static readonly FilePickerFileType Modules = new("Tracker modules")
    {
        Patterns = ["*.mod", "*.s3m", "*.xm", "*.it", "*.mptm", "*.ahx", "*.hvl", "*.669", "*.mtm", "*.stm", "*.ult", "*.med", "*.okt", "*.far", "*.dbm", "*.mo3", "*.umx", "*.zip", "mod.*", "ahx.*"],
    };

    public async Task<IReadOnlyList<string>> PickModuleFilesAsync()
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open modules",
            AllowMultiple = true,
            FileTypeFilter = [Modules, FilePickerFileTypes.All],
        });
        return files.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        return folders.Select(f => f.TryGetLocalPath()).OfType<string>().FirstOrDefault();
    }
}
