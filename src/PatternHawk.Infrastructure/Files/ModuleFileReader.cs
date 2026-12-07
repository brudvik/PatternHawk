using System.IO.Compression;
using PatternHawk.Application.Abstractions;

namespace PatternHawk.Infrastructure.Files;

/// <summary>Reads module files from disk. Zip archives (common in module collections) yield their first module.</summary>
public sealed class ModuleFileReader : IModuleFileReader
{
    /// <summary>Largest module we will load into memory.</summary>
    public const long MaxModuleSize = 64L * 1024 * 1024;

    public bool IsArchive(string path) =>
        string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase);

    public async Task<ModuleFile> ReadAsync(string path, Func<string, bool> isModuleName, CancellationToken ct = default)
    {
        if (!IsArchive(path))
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException($"'{path}' does not exist.", path);
            if (info.Length > MaxModuleSize) throw new InvalidDataException($"'{info.Name}' is too large to be a module.");
            return new ModuleFile(path, info.Name, await File.ReadAllBytesAsync(path, ct));
        }

        await using var stream = File.OpenRead(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = zip.Entries
            .Where(e => e.Length > 0 && e.Length <= MaxModuleSize && isModuleName(e.Name))
            .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault()
            ?? throw new InvalidDataException($"'{Path.GetFileName(path)}' contains no module PatternHawk can play.");

        await using var entryStream = await entry.OpenAsync(ct);
        using var ms = new MemoryStream((int)entry.Length);
        await entryStream.CopyToAsync(ms, ct);
        return new ModuleFile(path, entry.Name, ms.ToArray());
    }
}
