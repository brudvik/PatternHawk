using Mediator;
using PatternHawk.Application.Abstractions;

namespace PatternHawk.Application.Features;

/// <summary>Saves the user interface language: "en", "nb", or null to follow the system.</summary>
public sealed record SetLanguage(string? Language) : ICommand;

public sealed class SetLanguageHandler(ISettingsStore settings) : ICommandHandler<SetLanguage>
{
    public static IReadOnlySet<string> Supported { get; } = new HashSet<string> { "en", "nb" };

    public async ValueTask<Unit> Handle(SetLanguage command, CancellationToken ct)
    {
        var language = command.Language is { } l && Supported.Contains(l) ? l : null;
        await settings.SaveAsync(settings.Current with { Language = language }, ct);
        return Unit.Value;
    }
}
