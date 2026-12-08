using PatternHawk.Application.Abstractions;
using PatternHawk.Infrastructure.Storage;

namespace PatternHawk.Tests.Infrastructure;

public sealed class JsonSettingsStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ph-settings-").FullName;

    [Fact]
    public async Task A_file_with_only_some_fields_loads_with_defaults_for_the_rest()
    {
        var paths = new AppPaths(_dir);
        await File.WriteAllTextAsync(paths.Settings, """{"Language":"nb"}""");

        var store = new JsonSettingsStore(paths);
        await store.LoadAsync();

        Assert.Equal("nb", store.Current.Language);
        Assert.Equal(AppSettings.Default.Render, store.Current.Render);
        Assert.Empty(store.Current.WatchedFolders);
        Assert.Equal(SceneEffects.Subtle, store.Current.Effects);
    }

    [Fact]
    public async Task Window_places_survive_a_save_and_load_and_an_older_file_keeps_the_mini_player_on_top()
    {
        var paths = new AppPaths(_dir);
        await File.WriteAllTextAsync(paths.Settings, """{"volume":0.5}""");
        var old = new JsonSettingsStore(paths);
        await old.LoadAsync();
        Assert.True(old.Current.MiniOnTop);
        Assert.Null(old.Current.Window);

        await old.SaveAsync(old.Current with
        {
            Window = new WindowPlacement(-1900, 40, 1200, 800, Maximized: true),
            MiniPosition = new ScreenPoint(300, 200),
            MiniOnTop = false,
        });
        var store = new JsonSettingsStore(paths);
        await store.LoadAsync();
        Assert.Equal(new WindowPlacement(-1900, 40, 1200, 800, true), store.Current.Window);
        Assert.Equal(new ScreenPoint(300, 200), store.Current.MiniPosition);
        Assert.False(store.Current.MiniOnTop);
    }

    [Fact]
    public async Task Scene_effects_survive_a_save_and_load()
    {
        var paths = new AppPaths(_dir);
        await new JsonSettingsStore(paths).SaveAsync(AppSettings.Default with { Effects = SceneEffects.Strong });

        var store = new JsonSettingsStore(paths);
        await store.LoadAsync();
        Assert.Equal(SceneEffects.Strong, store.Current.Effects);
    }

    [Fact]
    public async Task Language_survives_a_save_and_load()
    {
        var paths = new AppPaths(_dir);
        await new JsonSettingsStore(paths).SaveAsync(AppSettings.Default with { Language = "en" });

        var store = new JsonSettingsStore(paths);
        await store.LoadAsync();
        Assert.Equal("en", store.Current.Language);
    }

    [Fact]
    public async Task Mini_visual_and_key_survive_a_save_and_load_and_default_to_spectrum()
    {
        var paths = new AppPaths(_dir);
        Assert.Equal(MiniVisual.Spectrum, AppSettings.Default.MiniVisual);
        await new JsonSettingsStore(paths).SaveAsync(AppSettings.Default with { MiniVisual = MiniVisual.Channels, ModArchiveKey = "k" });

        var store = new JsonSettingsStore(paths);
        await store.LoadAsync();
        Assert.Equal((MiniVisual.Channels, "k"), (store.Current.MiniVisual, store.Current.ModArchiveKey));
    }

    [Fact]
    public async Task Mp3_bitrate_survives_a_save_and_load_and_defaults_to_320()
    {
        var paths = new AppPaths(_dir);
        Assert.Equal(320, AppSettings.Default.Mp3Kbps);
        await new JsonSettingsStore(paths).SaveAsync(AppSettings.Default with { Mp3Kbps = 192 });

        var store = new JsonSettingsStore(paths);
        await store.LoadAsync();
        Assert.Equal(192, store.Current.Mp3Kbps);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);
}
