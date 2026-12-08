using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using PatternHawk.Application.Decoding;
using PatternHawk.Application.Export;
using PatternHawk.Application.Playback;
using PatternHawk.Application.Services;
using PatternHawk.Audio;
using PatternHawk.Desktop.Controls;
using PatternHawk.Desktop.Scene;
using PatternHawk.Desktop.ViewModels;

namespace PatternHawk.Desktop.Services;

/// <summary>How the video looks: the scene behind the pattern, its colours, and the scroller's text.</summary>
public sealed record VideoLook(SceneMode Scene, int Palette, string ScrollText);

public sealed record VideoResult(bool Success, TimeSpan Length, string? Error = null);

/// <summary>
/// Makes a music video of a module, as the player shows it: the title, the pattern scrolling with the music over the
/// demoscene effects, the spectrum and the time. The module is played a second time, out of sight and faster than
/// real time; each picture is drawn off screen with the player's own controls and handed with its sound to the video
/// encoder. Modules without patterns (SID, game music) show their channels' levels and the oscilloscope instead.
/// Drawing happens on the UI thread, a frame at a time, so the window stays usable.
/// </summary>
public sealed class VideoExporter(ModuleService modules, IPlaybackEngine engine, IVideoEncoder encoder)
{
    public static readonly VideoFormat Format = new(1280, 720, 30, 48000);
    private static readonly TimeSpan MaxLength = TimeSpan.FromHours(1);

    public bool IsAvailable => encoder.IsAvailable;

    public async Task<VideoResult> ExportAsync(
        string source, string target, int subsong, VideoLook look, IProgress<double>? progress, CancellationToken ct)
    {
        using var decoder = await modules.OpenAsync(source, ct);
        if (decoder is null) return new VideoResult(false, TimeSpan.Zero, "unsupported");
        // As the audio export: a length limit holds, and Loop repeats up to it; without a limit, once through.
        var options = engine.Options;
        decoder.Apply(options with { Loop = options.Loop && options.MaxLength > TimeSpan.Zero });
        if (subsong > 0 && subsong < decoder.Info.Subsongs) decoder.SelectSubsong(subsong);

        var temp = target + ".part.mp4"; // the extension tells the encoder the container
        var frames = 0L;
        try
        {
            using (var writer = await Task.Run(() => encoder.Create(temp, Format), ct))
            {
                frames = await RenderAsync(decoder, writer, look, source, progress, ct);
                await Task.Run(writer.Complete, ct);
            }
            File.Move(temp, target, overwrite: true);
            progress?.Report(1);
            return new VideoResult(true, TimeSpan.FromSeconds(frames / (double)Format.FramesPerSecond));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                                       or OperationCanceledException or ModuleLoadException)
        {
            try { File.Delete(temp); } catch (IOException) { }
            return new VideoResult(false, TimeSpan.Zero, ex is OperationCanceledException ? null : ex.Message);
        }
    }

    private static async Task<long> RenderAsync(
        IModuleDecoder decoder, IVideoWriter writer, VideoLook look, string source, IProgress<double>? progress, CancellationToken ct)
    {
        var f = Format;
        var view = new VideoFrame(decoder.Info, source, look);
        using var bitmap = new RenderTargetBitmap(new PixelSize(f.Width, f.Height));
        var pixels = new byte[f.Width * f.Height * 4];
        var audio = new float[f.AudioFramesPerVideoFrame * 2];
        var pcm = new short[audio.Length];
        var mono = new float[2048];
        var analyzer = new SpectrumAnalyzer(2048, 32);
        var levels = new float[Math.Max(1, decoder.Info.Channels)];
        var total = decoder.Info.Duration.TotalSeconds;
        var maxFrames = (long)(MaxLength.TotalSeconds * f.FramesPerSecond);
        long frame = 0;
        while (frame < maxFrames)
        {
            ct.ThrowIfCancellationRequested();
            var n = decoder.Render(audio, f.SampleRate);
            if (n <= 0) break;
            Array.Clear(audio, n * 2, audio.Length - n * 2); // the last picture's sound, filled up with silence
            for (var i = 0; i < audio.Length; i++) pcm[i] = (short)Math.Clamp(MathF.Round(audio[i] * 32767f), -32768, 32767);

            // The oscilloscope and spectrum look at the newest 2048 samples, as in the player.
            var m = Math.Min(n, mono.Length);
            Array.Copy(mono, m, mono, 0, mono.Length - m);
            for (var i = 0; i < m; i++)
                mono[mono.Length - m + i] = (audio[(n - m + i) * 2] + audio[(n - m + i) * 2 + 1]) * 0.5f;
            var bands = analyzer.Analyze(mono, f.SampleRate).ToArray();
            decoder.GetChannelLevels(levels);

            var time = (frame + 1) / (double)f.FramesPerSecond;
            view.Show(decoder, time, total, bands, (float[])levels.Clone(), mono, (int)frame);
            bitmap.Render(view.Root);
            unsafe
            {
                fixed (byte* p = pixels)
                    bitmap.CopyPixels(new PixelRect(0, 0, f.Width, f.Height), (nint)p, pixels.Length, f.Width * 4);
            }
            writer.WriteFrame(pixels, pcm);
            frame++;
            if (total > 0) progress?.Report(Math.Min(0.999, time / total));
            // Let the window draw and answer between pictures.
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        }
        return frame;
    }

    /// <summary>
    /// One picture of the video, laid out like the player: header (logo, title, artist, format; the time and the
    /// spectrum on the right), the pattern over the scene in a rounded frame, and a progress line at the bottom.
    /// </summary>
    private sealed class VideoFrame
    {
        private readonly PatternView _pattern;
        private readonly SceneView _scene;
        private readonly SpectrumView _spectrum;
        private readonly ChannelMetersView? _meters;
        private readonly ScopeView? _scope;
        private readonly TextBlock _time;
        private readonly Border _progress;
        private readonly ScaleTransform _fill = new(0, 1);
        private readonly bool _hasPatterns;
        private readonly Dictionary<int, PatternData?> _patterns = [];
        private int _shownPattern = -1;

        private static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color));

        public Panel Root { get; }

        public VideoFrame(ModuleInfo info, string source, VideoLook look)
        {
            var f = Format;
            _hasPatterns = info.Orders > 0;
            var title = info.Title.Length > 0 ? info.Title : Path.GetFileNameWithoutExtension(source);
            var artist = info.Artist.Length > 0 ? info.Artist : info.Tracker;
            var format = $"{(info.FormatId.Length > 0 ? info.FormatId : info.FormatName).ToUpperInvariant()} · {info.Channels} ch";

            _scene = new SceneView { Mode = look.Scene == SceneMode.Off ? SceneMode.Off : look.Scene, Palette = look.Palette, ScrollText = look.ScrollText };
            _pattern = new PatternView { SceneBehind = look.Scene != SceneMode.Off, EmptyText = "", ChannelLabel = "CH", MutedLabel = "" };
            _spectrum = new SpectrumView { Width = 260, Height = 64, BarWidth = 5 };
            _time = new TextBlock { FontFamily = new FontFamily("Consolas, Menlo, DejaVu Sans Mono, monospace"), FontSize = 30, Foreground = Brush("#F2A93B"), HorizontalAlignment = HorizontalAlignment.Right };
            // Scaled rather than resized: a control drawn off screen is not laid out again when its size changes.
            _progress = new Border
            {
                Background = Brush("#F2A93B"), Height = 4, CornerRadius = new CornerRadius(2),
                RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative), RenderTransform = _fill,
            };

            var logo = new Image { Height = 30, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 10) };
            if (Avalonia.Application.Current?.TryFindResource("LogoCombined", out var image) == true && image is IImage logoImage) logo.Source = logoImage;
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 18) };
            var left = new StackPanel { Spacing = 2 };
            left.Children.Add(logo);
            left.Children.Add(new TextBlock { Text = title, FontSize = 38, FontWeight = FontWeight.Bold, Foreground = Brush("#E6E9EF"), TextTrimming = TextTrimming.CharacterEllipsis });
            if (artist.Length > 0) left.Children.Add(new TextBlock { Text = artist, FontSize = 20, Foreground = Brush("#C3CAD6") });
            left.Children.Add(new TextBlock { Text = format, FontSize = 14, Foreground = Brush("#8C96A8"), Margin = new Thickness(0, 4, 0, 0) });
            var right = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Bottom };
            right.Children.Add(_spectrum);
            right.Children.Add(_time);
            Grid.SetColumn(right, 1);
            header.Children.Add(left);
            header.Children.Add(right);

            Control body;
            if (_hasPatterns)
            {
                body = _pattern;
            }
            else
            {
                // No patterns to show: each channel's level, large, over the waveform.
                _meters = new ChannelMetersView { Margin = new Thickness(40, 30, 40, 30) };
                _scope = new ScopeView { Height = 120, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(30) };
                body = new Panel { Children = { _meters, _scope } };
            }
            var frame = new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderBrush = Brush("#1E2532"),
                BorderThickness = new Thickness(1),
                ClipToBounds = true,
                Background = look.Scene == SceneMode.Off ? Brush("#10141C") : Brush("#5510141C"),
                Child = body,
            };
            var track = new Border { Background = Brush("#222A38"), Height = 4, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 18, 0, 0), Child = _progress };

            var layout = new DockPanel { Margin = new Thickness(44, 34, 44, 30) };
            DockPanel.SetDock(header, Dock.Top);
            DockPanel.SetDock(track, Dock.Bottom);
            layout.Children.Add(header);
            layout.Children.Add(track);
            layout.Children.Add(frame);

            Root = new Panel { Width = f.Width, Height = f.Height, Background = Brush("#0B0E13"), Children = { _scene, layout } };
        }

        public void Show(IModuleDecoder decoder, double time, double total, float[] bands, float[] levels, float[] mono, int frame)
        {
            var position = decoder.Position;
            if (_hasPatterns && position.Pattern != _shownPattern)
            {
                _shownPattern = position.Pattern;
                if (!_patterns.TryGetValue(position.Pattern, out var data)) _patterns[position.Pattern] = data = decoder.GetPattern(position.Pattern);
                _pattern.Pattern = data;
            }
            _pattern.CurrentRow = position.Row;
            _pattern.Levels = levels;
            _pattern.Frame = frame;
            if (_meters is not null)
            {
                _meters.Levels = levels;
                _meters.Frame = frame;
            }
            if (_scope is not null)
            {
                _scope.Samples = mono;
                _scope.Frame = frame;
            }
            _spectrum.Bands = bands;
            _spectrum.Frame = frame;
            _scene.Bands = bands;
            _scene.Levels = levels;
            _scene.Step((float)time);
            var length = TimeSpan.FromSeconds(Math.Max(total, time));
            _time.Text = $"{TimeText.Format(TimeSpan.FromSeconds(time))} / {TimeText.Format(length)}";
            _fill.ScaleX = Math.Clamp(time / Math.Max(total, time), 0, 1);

            var size = new Size(Format.Width, Format.Height);
            Root.Measure(size);
            Root.Arrange(new Rect(size));
            _scene.InvalidateVisual();
        }
    }
}
