using System.Diagnostics;

namespace PatternHawk.Desktop.Services;

/// <summary>Opens the system's file manager at a file, with the file selected where the system can.</summary>
public static class FileLocation
{
    public static void Reveal(string path)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", path }, UseShellExecute = false });
            }
            else if (OperatingSystem.IsMacOS())
            {
                Process.Start(new ProcessStartInfo("open") { ArgumentList = { "-R", path }, UseShellExecute = false });
            }
            else
            {
                var folder = File.Exists(path) ? Path.GetDirectoryName(path) : path;
                if (folder is not null) Process.Start(new ProcessStartInfo("xdg-open") { ArgumentList = { folder }, UseShellExecute = false });
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // No file manager to open: nothing to do.
        }
    }
}
