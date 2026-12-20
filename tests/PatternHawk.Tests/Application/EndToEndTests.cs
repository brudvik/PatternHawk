using System.IO.Compression;
using Mediator;
using Microsoft.Extensions.DependencyInjection;
using PatternHawk.Application;
using PatternHawk.Application.Abstractions;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Features;
using PatternHawk.Application.Playback;
using PatternHawk.Application.Services;
using PatternHawk.Audio;
using PatternHawk.Decoding.OpenMpt;
using PatternHawk.Domain.Playlists;
using PatternHawk.Infrastructure;
using PatternHawk.Infrastructure.Storage;
using PatternHawk.Tests.TestData;

namespace PatternHawk.Tests.Application;

/// <summary>The whole stack through the mediator, with a silent audio sink.</summary>
public class EndToEndTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("patternhawk-tests-").FullName;
    private readonly ServiceProvider _sp;
    private readonly IMediator _mediator;
    private readonly IPlaybackEngine _engine;

    public EndToEndTests()
    {
        var music = Directory.CreateDirectory(Path.Combine(_dir, "music"));
        File.WriteAllBytes(Path.Combine(music.FullName, "first.mod"), ModBuilder.Simple("First Song"));
        File.WriteAllBytes(Path.Combine(music.FullName, "mod.second"), ModBuilder.Simple("Second Song")); // Amiga-style name
        File.WriteAllText(Path.Combine(music.FullName, "readme.txt"), "not a module");
        using (var zip = ZipFile.Open(Path.Combine(music.FullName, "third.zip"), ZipArchiveMode.Create))
        {
            using var s = zip.CreateEntry("third.mod").Open();
            s.Write(ModBuilder.Simple("Third Song"));
        }

        var services = new ServiceCollection();
        services.AddPatternHawkApplication();
        services.AddPatternHawkInfrastructure(new AppPaths(Path.Combine(_dir, "data")));
        services.AddSingleton<IModuleDecoderFactory, OpenMptDecoderFactory>();
        services.AddSingleton<IPlaybackEngine>(_ => new PlaybackEngine(new NullAudioSink()));
        _sp = services.BuildServiceProvider();
        _mediator = _sp.GetRequiredService<IMediator>();
        _engine = _sp.GetRequiredService<IPlaybackEngine>();
    }

    private string Music => Path.Combine(_dir, "music");

    [Fact]
    public async Task Import_then_search_the_library()
    {
        var result = await _mediator.Send(new ImportFolder(Music));
        Assert.Equal(3, result.Found);
        Assert.Equal(3, result.Added);

        var found = await _mediator.Send(new SearchLibrary(new LibraryQuery("second")));
        Assert.Equal("Second Song", Assert.Single(found).Title);

        var formats = await _mediator.Send(new GetFormatCounts());
        Assert.Equal(3, Assert.Single(formats).Count);
    }

    [Fact]
    public async Task Playlist_plays_and_moves_on_when_a_track_ends()
    {
        var added = await _mediator.Send(new AddToPlaylist([Music], PlayFirstAdded: true));
        Assert.Equal(3, added);
        Assert.Equal(PlaybackState.Playing, _engine.Snapshot.State);

        var ended = new TaskCompletionSource();
        _engine.TrackEnded += (_, _) => ended.TrySetResult();
        await _mediator.Send(new SeekPlayback(TimeSpan.FromSeconds(7.5)));
        await ended.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var next = await _mediator.Send(new PlayNext(FromTrackEnd: true));
        Assert.True(next.Success, next.Detail);
        var view = await _mediator.Send(new GetPlaylist());
        Assert.Equal(1, view.CurrentIndex);
        Assert.Equal(RepeatMode.All, view.Repeat);

        var recent = await _mediator.Send(new SearchLibrary(new LibraryQuery(View: LibraryView.RecentlyPlayed)));
        Assert.Equal(2, recent.Count);
    }

    [Fact]
    public async Task The_next_entry_is_queued_and_played_without_a_gap()
    {
        await _mediator.Send(new AddToPlaylist([Music], PlayFirstAdded: true));
        await _mediator.Send(new QueueNext());
        Assert.EndsWith("mod.second", _engine.QueuedPath);

        var advanced = new TaskCompletionSource<string>();
        _engine.TrackAdvanced += (_, path) => advanced.TrySetResult(path);
        await _mediator.Send(new SeekPlayback(TimeSpan.FromSeconds(7.5)));
        var path = await advanced.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(PlaybackState.Playing, _engine.Snapshot.State);

        await _mediator.Send(new ConfirmAdvance(path));
        Assert.Equal(1, (await _mediator.Send(new GetPlaylist())).CurrentIndex);
        await _mediator.Send(new QueueNext());
        Assert.EndsWith("third.zip", _engine.QueuedPath);
    }

    [Fact]
    public async Task Solo_mutes_the_other_channels_and_again_unmutes_all()
    {
        await _mediator.Send(new PlayFile(Path.Combine(Music, "first.mod")));
        await _mediator.Send(new SetChannelMuted(1, true));

        Assert.Equal([0, 2, 3], (await _mediator.Send(new SoloChannel(1))).Order());
        Assert.False(_engine.IsChannelMuted(1));
        Assert.Equal([0, 1, 3], (await _mediator.Send(new SoloChannel(2))).Order()); // solo moves
        Assert.Empty(await _mediator.Send(new SoloChannel(2)));
        await _mediator.Send(new SetChannelMuted(3, true));
        Assert.Equal([3], await _mediator.Send(new SoloChannel(9))); // no such channel: unchanged
    }

    [Fact]
    public async Task Watched_folders_bring_new_files_in_and_take_deleted_ones_out()
    {
        await _mediator.Send(new ImportFolder(Music));
        Assert.Equal([Music], await _mediator.Send(new GetWatchedFolders()));

        // While the app was closed: one file came, one went.
        File.WriteAllBytes(Path.Combine(Music, "fourth.mod"), ModBuilder.Simple("Fourth Song"));
        File.Delete(Path.Combine(Music, "first.mod"));
        Assert.Equal(new LibraryChange(1, 1), await _mediator.Send(new SyncWatchedFolders()));
        Assert.Equal(new LibraryChange(0, 0), await _mediator.Send(new SyncWatchedFolders()));

        // Seen by the watcher while running.
        var sub = Directory.CreateDirectory(Path.Combine(Music, "new"));
        File.WriteAllBytes(Path.Combine(sub.FullName, "fifth.mod"), ModBuilder.Simple("Fifth Song"));
        Assert.Equal(new LibraryChange(1, 0), await _mediator.Send(new ImportChangedFiles([sub.FullName])));
        Directory.Delete(sub.FullName, recursive: true);
        Assert.Equal(new LibraryChange(0, 1), await _mediator.Send(new ImportChangedFiles([sub.FullName])));

        Assert.Empty(await _mediator.Send(new StopWatchingFolder(Music)));
        Assert.Equal(3, (await _mediator.Send(new SearchLibrary(new LibraryQuery("")))).Count); // modules stay
    }

    [Fact]
    public async Task The_playlist_is_saved_to_and_read_from_an_m3u_file()
    {
        await _mediator.Send(new AddToPlaylist([Music]));
        var file = Path.Combine(_dir, "list.m3u8");
        Assert.Equal(3, await _mediator.Send(new SavePlaylistFile(file)));
        Assert.Contains("#EXTINF:", File.ReadAllText(file));

        File.Delete(Path.Combine(Music, "first.mod"));
        var paths = await _mediator.Send(new ReadPlaylistFile(file));
        Assert.Equal(["mod.second", "third.zip"], paths.Select(Path.GetFileName)); // missing files are left out
    }

    [Fact]
    public async Task Stars_are_given_and_read_back()
    {
        await _mediator.Send(new ImportFolder(Music));
        var path = Path.Combine(Music, "first.mod");
        Assert.True(await _mediator.Send(new SetRating(path, 4)));
        Assert.Equal(4, await _mediator.Send(new GetRating(path)));
        var top = await _mediator.Send(new SearchLibrary(new LibraryQuery(View: LibraryView.TopRated)));
        Assert.Equal("★★★★", Assert.Single(top).Stars);
    }

    [Fact]
    public async Task The_same_module_in_two_files_is_found_even_inside_an_archive()
    {
        var copies = Directory.CreateDirectory(Path.Combine(Music, "copies"));
        File.Copy(Path.Combine(Music, "first.mod"), Path.Combine(copies.FullName, "first again.mod"));
        using (var zip = ZipFile.Open(Path.Combine(copies.FullName, "packed.zip"), ZipArchiveMode.Create))
        {
            using var stream = zip.CreateEntry("first.mod").Open();
            stream.Write(File.ReadAllBytes(Path.Combine(Music, "first.mod")));
        }
        await _mediator.Send(new ImportFolder(Music));

        Assert.Equal(3, await _mediator.Send(new PrepareDuplicates()));
        var dupes = await _mediator.Send(new SearchLibrary(new LibraryQuery(View: LibraryView.Duplicates)));
        Assert.All(dupes, d => Assert.Equal("First Song", d.Title));

        Assert.True(await _mediator.Send(new RemoveFromLibrary(Path.Combine(copies.FullName, "packed.zip"))));
        Assert.Equal(2, await _mediator.Send(new PrepareDuplicates()));
        Assert.True(File.Exists(Path.Combine(copies.FullName, "packed.zip"))); // the file stays
    }

    [Fact]
    public async Task A_module_exports_to_flac_and_wav_once_through()
    {
        var source = Path.Combine(Music, "first.mod");
        var flac = Path.Combine(_dir, "first.flac");
        var wav = Path.Combine(_dir, "first.wav");
        var reports = new List<double>();
        var progress = new SynchronousProgress(reports.Add);

        var a = await _mediator.Send(new ExportModule(source, flac, ExportModule.FormatFor(flac), progress));
        var b = await _mediator.Send(new ExportModule(source, wav, ExportModule.FormatFor(wav)));
        Assert.True(a.Success, a.Error);
        Assert.True(b.Success, b.Error);
        Assert.InRange(a.Length.TotalSeconds, 7.6, 7.8); // one pattern, not looped
        Assert.Equal(1.0, reports[^1]);
        Assert.True(a.Bytes < b.Bytes);
        Assert.Equal("fLaC", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(flac), 0, 4));
        Assert.Contains("TITLE=First Song", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(flac), 0, 400));
        Assert.False(File.Exists(flac + ".part"));

        var missing = await _mediator.Send(new ExportModule(Path.Combine(Music, "readme.txt"), wav, ExportFormat.Wav));
        Assert.False(missing.Success);

        // A song number the module does not have is ignored: the first song is exported.
        var other = await _mediator.Send(new ExportModule(source, wav, ExportFormat.Wav, Subsong: 5));
        Assert.True(other.Success, other.Error);
        Assert.InRange(other.Length.TotalSeconds, 7.6, 7.8);
    }

    [Fact]
    public async Task A_module_exports_to_mp3_at_the_chosen_bitrate()
    {
        var source = Path.Combine(Music, "first.mod");
        var best = Path.Combine(_dir, "best.mp3");
        var good = Path.Combine(_dir, "good.mp3");

        var a = await _mediator.Send(new ExportModule(source, best, ExportModule.FormatFor(best), Mp3Kbps: 320));
        var b = await _mediator.Send(new ExportModule(source, good, ExportModule.FormatFor(good), Mp3Kbps: 192));
        Assert.True(a.Success, a.Error);
        Assert.True(b.Success, b.Error);
        Assert.InRange(a.Length.TotalSeconds, 7.6, 7.8);
        Assert.InRange(a.Bytes, 7.6 * 40_000, 7.8 * 40_000 + 4_000); // 320 kbit/s = 40 000 bytes a second
        Assert.True(b.Bytes < a.Bytes);
        var mp3 = File.ReadAllBytes(best);
        Assert.Equal("ID3", System.Text.Encoding.ASCII.GetString(mp3, 0, 3)); // tagged with the module's title
        Assert.True(mp3.AsSpan(0, 400).IndexOf(System.Text.Encoding.Unicode.GetBytes("First Song")) > 0);
        Assert.False(File.Exists(best + ".part"));
    }

    [Fact]
    public async Task Many_modules_export_into_one_folder_without_overwriting_and_failures_are_listed()
    {
        var target = Path.Combine(_dir, "out");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "first.flac"), "already here");
        var sources = new[] { "first.mod", "mod.second", "third.zip", "readme.txt", "first.mod" }.Select(f => Path.Combine(Music, f)).ToList();
        var reports = new List<BatchExportProgress>();

        var result = await _mediator.Send(new ExportModules(sources, target, ExportFormat.Flac, Progress: new SynchronousProgress<BatchExportProgress>(reports.Add)));

        Assert.Equal(3, result.Exported); // the duplicate source counts once
        Assert.False(result.Cancelled);
        Assert.Equal("readme.txt", Path.GetFileName(Assert.Single(result.Failed).Source));
        Assert.Equal("already here", File.ReadAllText(Path.Combine(target, "first.flac")));
        Assert.True(File.Exists(Path.Combine(target, "first (2).flac")));
        Assert.True(File.Exists(Path.Combine(target, "mod.flac"))); // "mod.second" without its extension
        Assert.True(File.Exists(Path.Combine(target, "third.flac")));
        Assert.Equal(result.Bytes, new[] { "first (2).flac", "mod.flac", "third.flac" }.Sum(f => new FileInfo(Path.Combine(target, f)).Length));
        Assert.Equal((4, 4), (reports[^1].Done, reports[^1].Total));
        Assert.Empty(Directory.GetFiles(target, "*.part"));
    }

    [Fact]
    public async Task A_cancelled_batch_says_so()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var result = await _mediator.Send(new ExportModules([Path.Combine(Music, "first.mod")], Path.Combine(_dir, "out"), ExportFormat.Wav), cts.Token);
        Assert.True(result.Cancelled);
        Assert.Equal(0, result.Exported);
    }

    [Fact]
    public async Task With_loop_and_a_length_limit_playback_and_export_run_to_the_limit_but_the_library_keeps_the_real_length()
    {
        await _mediator.Send(new ApplyRenderOptions(RenderOptions.Default with { Loop = true, MaxLength = TimeSpan.FromSeconds(20) }));
        var source = Path.Combine(Music, "first.mod");

        var play = await _mediator.Send(new PlayFile(source));
        Assert.True(play.Success);
        Assert.Equal(TimeSpan.FromSeconds(20), play.Module!.Duration);
        var stored = Assert.Single(await _mediator.Send(new SearchLibrary(new LibraryQuery("First Song"))));
        Assert.InRange(stored.Duration.TotalSeconds, 7.6, 7.8);

        var wav = Path.Combine(_dir, "looped.wav");
        var export = await _mediator.Send(new ExportModule(source, wav, ExportFormat.Wav));
        Assert.True(export.Success, export.Error);
        Assert.Equal(20, export.Length.TotalSeconds, 2);

        // Without the limit, Loop does not make an endless file: once through, as before.
        await _mediator.Send(new ApplyRenderOptions(RenderOptions.Default with { Loop = true }));
        var once = await _mediator.Send(new ExportModule(source, wav, ExportFormat.Wav));
        Assert.InRange(once.Length.TotalSeconds, 7.6, 7.8);
    }

    [Fact]
    public async Task A_playlist_that_fills_itself_keeps_only_the_last_played()
    {
        var many = Directory.CreateDirectory(Path.Combine(_dir, "many"));
        for (var i = 0; i < 60; i++) File.WriteAllBytes(Path.Combine(many.FullName, $"{i:00}.mod"), ModBuilder.Simple($"Song {i}"));
        await _mediator.Send(new ImportFolder(many.FullName));
        Assert.Equal(60, await _mediator.Send(new AddToPlaylist([many.FullName])));
        await _mediator.Send(new SetRepeatMode(RepeatMode.Off));

        // An ordinary playlist is left whole.
        await _mediator.Send(new PlayPlaylistEntry(57));
        await _mediator.Send(new PlayNext());
        Assert.Equal(60, (await _mediator.Send(new GetPlaylist())).Items.Count);

        // With Auto-DJ, the oldest go once more than KeepPlayed are behind the one playing.
        var all = SmartPlaylist.New("All", new SmartRules());
        await _mediator.Send(new SaveSmartPlaylist(all));
        await _mediator.Send(new SetAutoDj(all.Id));
        await _mediator.Send(new PlayNext());
        var view = await _mediator.Send(new GetPlaylist());
        Assert.Equal(SelfFillingPlaylist.KeepPlayed, view.CurrentIndex);
        Assert.Equal(SelfFillingPlaylist.KeepPlayed + 1, view.Items.Count);
        Assert.Equal("Song 59", view.Items[view.CurrentIndex].Title);
    }

    [Fact]
    public async Task Auto_dj_keeps_the_playlist_topped_up_from_a_smart_playlist_without_repeats()
    {
        await _mediator.Send(new ImportFolder(Music));
        var all = SmartPlaylist.New("All", new SmartRules());
        await _mediator.Send(new SaveSmartPlaylist(all));

        // Off: nothing happens.
        Assert.Equal(0, await _mediator.Send(new TopUpAutoDj()));

        Assert.Equal(3, await _mediator.Send(new PlaySmartPlaylist(all.Rules)));
        var first = await _mediator.Send(new GetPlaylist());
        Assert.Equal(3, first.Items.Count);
        Assert.Equal(0, first.CurrentIndex); // and the first one plays

        await _mediator.Send(new ClearPlaylist());
        await _mediator.Send(new AddToPlaylist([Path.Combine(Music, "first.mod")]));
        await _mediator.Send(new SetAutoDj(all.Id));
        Assert.Equal(2, await _mediator.Send(new TopUpAutoDj())); // all the library has left
        var topped = await _mediator.Send(new GetPlaylist());
        Assert.Equal(3, topped.Items.Select(i => i.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        await _mediator.Send(new DeleteSmartPlaylist(all.Id));
        Assert.Null(_sp.GetRequiredService<ISettingsStore>().Current.AutoDj); // deleting it turns Auto-DJ off
        Assert.Empty((await _mediator.Send(new GetSmartPlaylists()))!);
    }

    /// <summary>A Modland stand-in: "downloads" copies of a test module, and fails the one named "broken".</summary>
    private sealed class FakeModland(string folder) : IOnlineRadio, IModuleDownloader
    {
        public int Picks { get; private set; }

        public Task<IReadOnlyList<OnlineModule>> PickAsync(RadioChannel channel, int count, CancellationToken ct = default)
        {
            var names = new[] { "broken" }.Concat(Enumerable.Range(Picks, count).Select(i => "radio" + i)).Take(count);
            Picks += count;
            return Task.FromResult<IReadOnlyList<OnlineModule>>(names
                .Select(n => new OnlineModule(OnlineSource.Modland, n, "", "Protracker", 1000, n + ".mod", new Uri("https://example.invalid/" + n), n + ".mod"))
                .ToList());
        }

        public Task<string> DownloadAsync(OnlineModule module, CancellationToken ct = default)
        {
            if (module.Title == "broken") throw new HttpRequestException("404");
            var path = Path.Combine(folder, module.FileName);
            File.WriteAllBytes(path, ModBuilder.Simple(module.Title));
            return Task.FromResult(path);
        }
    }

    [Fact]
    public async Task The_radio_fills_the_playlist_skips_failed_downloads_and_keeps_two_ahead()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "radio")).FullName;
        var modland = new FakeModland(folder);
        var services = new ServiceCollection();
        services.AddPatternHawkApplication();
        services.AddPatternHawkInfrastructure(new AppPaths(Path.Combine(_dir, "radio-data")));
        services.AddSingleton<IModuleDecoderFactory, OpenMptDecoderFactory>();
        services.AddSingleton<IPlaybackEngine>(_ => new PlaybackEngine(new NullAudioSink()));
        services.AddSingleton<IOnlineRadio>(modland);
        services.AddSingleton<IModuleDownloader>(modland);
        await using var sp = services.BuildServiceProvider();
        var mediator = sp.GetRequiredService<IMediator>();

        await mediator.Send(new SaveSmartPlaylist(new SmartPlaylist("dj", "DJ", new SmartRules())));
        await mediator.Send(new SetAutoDj("dj"));
        Assert.Equal(0, await mediator.Send(new TopUpRadio())); // off

        Assert.Equal(RadioOutcome.Playing, await mediator.Send(new StartRadio(RadioChannel.All[0])));
        Assert.Null(sp.GetRequiredService<ISettingsStore>().Current.AutoDj); // the radio took over from Auto-DJ
        var list = await mediator.Send(new GetPlaylist());
        Assert.Equal(["radio0", "radio1", "radio2"], list.Items.Select(i => i.Title)); // "broken" skipped
        Assert.Equal(0, list.CurrentIndex);
        Assert.Equal(PlaybackState.Playing, sp.GetRequiredService<IPlaybackEngine>().Snapshot.State);
        Assert.Equal(3, (await mediator.Send(new SearchLibrary(new LibraryQuery("radio")))).Count); // in the library

        Assert.Equal(0, await mediator.Send(new TopUpRadio())); // two ahead already
        await mediator.Send(new PlayNext());
        Assert.Equal(1, await mediator.Send(new TopUpRadio()));
        Assert.Equal(4, (await mediator.Send(new GetPlaylist())).Items.Count);

        await mediator.Send(new SetAutoDj("dj")); // and Auto-DJ takes it back
        await mediator.Send(new PlayNext());
        await mediator.Send(new PlayNext());
        Assert.Equal(0, await mediator.Send(new TopUpRadio()));
    }

    [Fact]
    public async Task A_waveform_covers_the_module_and_follows_the_length_limit()
    {
        var path = Path.Combine(Music, "first.mod");
        var wave = await _mediator.Send(new GetWaveform(path, 100));
        Assert.NotNull(wave);
        Assert.Equal(100, wave.Peaks.Length);
        Assert.Equal(1f, wave.Peaks.Max(), 3);
        Assert.All(wave.Peaks, p => Assert.InRange(p, 0f, 1f));
        Assert.InRange(wave.Length.TotalSeconds, 7.0, 9.5); // one pass of the 8-second test module

        await _mediator.Send(new ApplyRenderOptions(new RenderOptions(Loop: true, MaxLength: TimeSpan.FromSeconds(20))));
        var looped = await _mediator.Send(new GetWaveform(path, 100));
        Assert.InRange(looped!.Length.TotalSeconds, 19.9, 20.1); // looped up to the limit

        Assert.Null(await _mediator.Send(new GetWaveform(Path.Combine(Music, "readme.txt"))));
    }

    [Fact]
    public async Task Each_channel_exports_to_a_file_of_its_own_and_silent_ones_are_left_out()
    {
        var path = Path.Combine(_dir, "two.mod");
        File.WriteAllBytes(path, new ModBuilder("Two Voices").AddSquareSample().AddPattern((0, 0, 428, 1), (16, 2, 214, 1)).Build());
        var reports = new List<double>();
        var result = await _mediator.Send(new ExportStems(path, _dir, ExportFormat.Wav, new SyncProgress(reports.Add)));

        Assert.True(result.Success, result.Error);
        Assert.Equal(2, result.Files);
        Assert.Equal(2, result.SilentChannels); // channels 2 and 4 play nothing
        Assert.Equal(Path.Combine(_dir, "Two Voices"), result.Folder);
        Assert.Equal(["01 Two Voices.wav", "03 Two Voices.wav"],
            Directory.GetFiles(result.Folder!).Select(f => Path.GetFileName(f)!).Order().ToArray());
        Assert.Equal(1, reports[^1]);
        Assert.True(reports.Zip(reports.Skip(1)).All(p => p.Second >= p.First)); // overall progress only rises

        // Alone, each holds only its own note: channel 1 the low one, channel 3 the octave above.
        var low = await _mediator.Send(new ExportModule(path, Path.Combine(_dir, "low.wav"), ExportFormat.Wav, SoloChannel: 0));
        var all = await _mediator.Send(new ExportModule(path, Path.Combine(_dir, "all.wav"), ExportFormat.Wav));
        Assert.True(low.Peak > 0 && low.Peak < all.Peak);
    }

    private sealed class SyncProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    [Fact]
    public async Task An_instrument_renders_alone_and_saves_as_a_wav_file()
    {
        var path = Path.Combine(Music, "first.mod");
        var sound = await _mediator.Send(new RenderInstrument(path, 0));
        Assert.NotNull(sound);
        Assert.Equal(48000, sound.SampleRate);
        // The square sample loops, and a MOD has no envelope to end it: three seconds, faded out at the end.
        Assert.InRange(sound.Length.TotalSeconds, 2.9, 3.0);
        Assert.True(Math.Abs(sound.Stereo[^2]) < 0.01f);
        Assert.Equal(0.89f, sound.Stereo.Max(Math.Abs), 2); // raised to just below full scale
        Assert.Equal(160, sound.Peaks.Length);

        Assert.Null(await _mediator.Send(new RenderInstrument(path, 5))); // an empty sample slot
        Assert.Null(await _mediator.Send(new RenderInstrument(Path.Combine(Music, "readme.txt"), 0)));

        var target = Path.Combine(_dir, "square.wav");
        await _mediator.Send(new SaveInstrument(sound, target));
        var bytes = File.ReadAllBytes(target);
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal(44 + sound.Stereo.Length * 2, bytes.Length);
        Assert.False(File.Exists(target + ".part"));
    }

    [Fact]
    public void Waveform_buckets_take_the_peak_and_lift_quiet_parts()
    {
        float[] blocks = [0.1f, 0.2f, 0.8f, 0.4f, 0f, 0f];
        var shape = GetWaveformHandler.Shape(blocks, 3);
        Assert.Equal([MathF.Sqrt(0.25f), 1f, 0f], shape);
        Assert.Equal(6, GetWaveformHandler.Shape(blocks, 600).Length); // never more buckets than blocks
        Assert.Equal([0f, 0f], GetWaveformHandler.Shape([0f, 0f], 2)); // silence stays silent
    }

    [Fact]
    public async Task Sound_settings_reach_the_engine_and_are_kept()
    {
        await _mediator.Send(new SetSound(SoundSettings.ForPreset(SoundSettings.LivingRoom)));
        Assert.Equal(SoundSettings.LivingRoom, _engine.Sound.Preset);
        Assert.Equal(SoundSettings.LivingRoom, _sp.GetRequiredService<ISettingsStore>().Current.Sound!.Preset);

        // It plays through the effects without trouble.
        await _mediator.Send(new AddToPlaylist([Path.Combine(Music, "first.mod")], PlayFirstAdded: true));
        await Task.Delay(200);
        Assert.Equal(PlaybackState.Playing, _engine.Snapshot.State);

        await _mediator.Send(new SetSound(SoundSettings.Flat));
        Assert.True(_engine.Sound.IsFlat);
    }

    [Fact]
    public async Task Batch_export_can_make_a_file_of_every_track_of_a_game_music_file()
    {
        var gme = new ServiceCollection();
        gme.AddPatternHawkApplication();
        gme.AddPatternHawkInfrastructure(new AppPaths(Path.Combine(_dir, "gme-data")));
        gme.AddSingleton<IModuleDecoderFactory, OpenMptDecoderFactory>();
        gme.AddSingleton<IModuleDecoderFactory, PatternHawk.Decoding.Gme.GmeDecoderFactory>();
        gme.AddSingleton<IPlaybackEngine>(_ => new PlaybackEngine(new NullAudioSink()));
        await using var sp = gme.BuildServiceProvider();
        var mediator = sp.GetRequiredService<IMediator>();
        Assert.True(PatternHawk.Decoding.Gme.GmeDecoderFactory.IsAvailable, "libgme was not found");

        var nsf = Path.Combine(_dir, "music", "tones.nsf");
        File.WriteAllBytes(nsf, NsfBuilder.Tones(3));
        await mediator.Send(new ApplyRenderOptions(new RenderOptions(MaxLength: TimeSpan.FromSeconds(3))));

        var every = Path.Combine(_dir, "every");
        var result = await mediator.Send(new ExportModules([nsf, Path.Combine(Music, "first.mod")], every, ExportFormat.Wav, AllSubsongs: true));
        Assert.Equal(4, result.Exported);
        Assert.Empty(result.Failed);
        Assert.Equal(["first.wav", "tones #01.wav", "tones #02.wav", "tones #03.wav"],
            Directory.GetFiles(every).Select(Path.GetFileName).Order());
        Assert.Contains("Test Game #2", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(every, "tones #02.wav"))));

        var first = Path.Combine(_dir, "first-only");
        Assert.Equal(1, (await mediator.Send(new ExportModules([nsf], first, ExportFormat.Wav))).Exported);
        Assert.Equal(["tones.wav"], Directory.GetFiles(first).Select(Path.GetFileName));
    }

    [Fact]
    public void Target_names_are_unique_and_safe()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.Combine("o", "a.mp3") };
        var paths = ExportModules.TargetPaths(["x/a.mod", "y/A.xm", "z/b?.it", "w/.mod"], "o", ".mp3", existing.Contains);
        Assert.Equal(new[] { "a (2).mp3", "A (3).mp3", "b_.mp3", "module.mp3" }, paths.Select(Path.GetFileName));
    }

    private sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class SynchronousProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    [Fact]
    public async Task Transport_commands_drive_the_engine()
    {
        var play = await _mediator.Send(new PlayFile(Path.Combine(Music, "third.zip")));
        Assert.True(play.Success, play.Detail);
        Assert.Equal("Third Song", play.Module!.Title);

        Assert.Equal(PlaybackState.Paused, await _mediator.Send(new TogglePlayPause()));
        Assert.Equal(PlaybackState.Playing, await _mediator.Send(new TogglePlayPause()));
        await _mediator.Send(new SeekPlayback(TimeSpan.FromSeconds(4)));
        await _mediator.Send(new SetChannelMuted(0, true));
        Assert.True(_engine.IsChannelMuted(0));
        await _mediator.Send(new ApplyRenderOptions(RenderOptions.Default with { Interpolation = InterpolationMode.Linear, StereoSeparationPercent = 500 }));
        Assert.Equal(200, _engine.Options.StereoSeparationPercent);
        await _mediator.Send(new StopPlayback());
        Assert.Equal(PlaybackState.Stopped, _engine.Snapshot.State);
    }

    [Fact]
    public async Task Adding_the_same_file_again_plays_it_instead_of_duplicating()
    {
        Assert.Equal(3, await _mediator.Send(new AddToPlaylist([Music])));
        var second = Path.Combine(Music, "mod.second");
        Assert.Equal(0, await _mediator.Send(new AddToPlaylist([second], PlayFirstAdded: true)));
        var view = await _mediator.Send(new GetPlaylist());
        Assert.Equal(3, view.Items.Count);
        Assert.Equal(second, view.Items[view.CurrentIndex].FilePath);
        Assert.Equal(PlaybackState.Playing, _engine.Snapshot.State);
    }

    [Fact]
    public async Task Failed_files_report_an_error()
    {
        var path = Path.Combine(_dir, "broken.mod");
        File.WriteAllBytes(path, new byte[50]);
        var result = await _mediator.Send(new PlayFile(path));
        Assert.False(result.Success);
        Assert.Equal(PlayError.Unsupported, result.Error);
        Assert.Equal(path, result.FilePath);

        var missing = await _mediator.Send(new PlayFile(Path.Combine(_dir, "nope.mod")));
        Assert.Equal(PlayError.NotFound, missing.Error);
    }

    [Fact]
    public async Task Language_is_saved_and_unknown_languages_fall_back_to_the_system()
    {
        var settings = _sp.GetRequiredService<ISettingsStore>();
        await _mediator.Send(new SetLanguage("nb"));
        Assert.Equal("nb", settings.Current.Language);
        await _mediator.Send(new SetLanguage("xx"));
        Assert.Null(settings.Current.Language);
    }

    public void Dispose()
    {
        _sp.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
