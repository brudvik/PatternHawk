using PatternHawk.Application.Abstractions;

namespace PatternHawk.Application.Decoding;

/// <summary>Picks the decoder factory for a file. Higher <see cref="IModuleDecoderFactory.Priority"/> wins.</summary>
public sealed class DecoderRegistry
{
    private readonly IReadOnlyList<IModuleDecoderFactory> _factories;
    private readonly Lazy<HashSet<string>> _extensions;

    public DecoderRegistry(IEnumerable<IModuleDecoderFactory> factories)
    {
        _factories = factories.OrderByDescending(f => f.Priority).ToList();
        _extensions = new(() => _factories.SelectMany(f => f.Extensions).Select(e => e.ToLowerInvariant()).ToHashSet());
    }

    public IReadOnlyCollection<string> Extensions => _extensions.Value;

    public IReadOnlyList<IModuleDecoderFactory> Factories => _factories;

    /// <summary>
    /// True for "song.mod" and for Amiga-style names with the format first, like "mod.song" or "AHX.Thing".
    /// </summary>
    public bool IsModuleName(string fileName)
    {
        var name = Path.GetFileName(fileName);
        var ext = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        if (ext.Length > 0 && _extensions.Value.Contains(ext)) return true;
        var dot = name.IndexOf('.');
        return dot > 0 && _extensions.Value.Contains(name[..dot].ToLowerInvariant());
    }

    /// <summary>The format id a file name suggests ("mod" for both "x.mod" and "mod.x").</summary>
    public string GuessFormat(string fileName)
    {
        var name = Path.GetFileName(fileName);
        var ext = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        if (_extensions.Value.Contains(ext)) return ext;
        var dot = name.IndexOf('.');
        if (dot > 0 && _extensions.Value.Contains(name[..dot].ToLowerInvariant())) return name[..dot].ToLowerInvariant();
        return ext;
    }

    public IModuleDecoder Open(ModuleFile file)
    {
        var format = GuessFormat(file.ModuleName);
        var header = file.Data.AsSpan(0, Math.Min(file.Data.Length, 4096));
        List<Exception> errors = [];

        foreach (var factory in _factories)
        {
            if (!factory.CanDecode(header, format)) continue;
            try
            {
                return factory.Open(file.Data, file.ModuleName);
            }
            catch (ModuleLoadException ex)
            {
                errors.Add(ex);
            }
        }

        throw new ModuleLoadException(
            errors.Count > 0
                ? $"'{file.ModuleName}' could not be played: {errors[0].Message}"
                : $"'{file.ModuleName}' is not a format PatternHawk can play.",
            errors.FirstOrDefault());
    }
}
