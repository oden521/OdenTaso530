using System.Diagnostics;
using System.Globalization;
using static OdenEditor.Core.Editing;

namespace OdenEditor.Core;

public sealed record TextPlate(string Path, int Width, int Height);
public delegate TextPlate TextPainter(string text, double fontSize, string color, int width, int height, bool centered);

public sealed class Renderer(string ffmpeg = "ffmpeg", string ffprobe = "ffprobe")
{
    public async Task<double> ProbeAsync(string file, CancellationToken cancel)
    {
        string output = await RunAsync(ffprobe,
            ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=duration:format=duration",
             "-of", "default=nokey=1:noprint_wrappers=1", file], cancel);
        foreach (string value in output.Split('\n'))
            if (double.TryParse(value, CultureInfo.InvariantCulture, out double seconds) && double.IsFinite(seconds) && seconds > 0)
                return seconds;
        throw new InvalidDataException($"音声の長さを取得できません · {Path.GetFileName(file)}");
    }

    public async Task RenderAsync(Project project, ProjectStore store, string output, bool preview, Guid? onlyScene,
        TextPainter paint, CancellationToken cancel)
    {
        var scenes = project.Scenes.ToArray();
        if (scenes.Length == 0)
            throw new InvalidOperationException("原稿または無音シーンを追加してください。");
        var offsets = new Dictionary<Guid, double>();
        double total = 0;
        foreach (var scene in scenes)
        {
            ValidateDuration(scene);
            offsets.Add(scene.Id, total);
            total += scene.Duration;
        }
        Scene? selected = onlyScene.HasValue ? scenes.Single(s => s.Id == onlyScene) : null;
        double windowStart = selected is null ? 0 : offsets[selected.Id];
        double duration = selected?.Duration ?? total;
        // Round the overall duration once. Every overlay and audio clip uses the same cumulative timeline.
        double videoDuration = Math.Ceiling(duration * 30) / 30;
        int width = preview ? 960 : 1920, height = width * 9 / 16;
        double scale = width / 1920.0;

        using var temporary = new TemporaryDirectory();
        var builder = new Graph(width, height, videoDuration);
        foreach (var scene in selected is null ? scenes : [selected])
        {
            cancel.ThrowIfCancellationRequested();
            double start = offsets[scene.Id] - windowStart;
            foreach (var layer in scene.Layers.Where(l => l.Visible).OrderBy(l => l.Z))
            {
                double from = Math.Max(0, layer.Start);
                double to = Math.Min(scene.Duration, layer.End ?? scene.Duration);
                if (to <= from)
                    continue;
                double motion = start + layer.Offset + (layer.MotionAnchor switch
                {
                    Anchor.読み上げ開始 when !scene.Silent => scene.Before,
                    Anchor.読み上げ終了 when !scene.Silent => scene.Before + (scene.Current ? scene.AudioDuration : scene.ManualDuration),
                    _ => 0
                });
                int w = Pixels(layer.Width, scale, width), h = Pixels(layer.Height, scale, height);
                if (layer.Kind == LayerKind.画像 && layer.Image is not null)
                    builder.Image(Asset(layer.Image), w, h, layer.X * scale, layer.Y * scale, start + from, start + to,
                        layer.Motion, motion, layer.MotionDuration);
                else if (layer.Kind != LayerKind.画像 && !string.IsNullOrWhiteSpace(layer.Text))
                {
                    var image = paint(layer.Text, layer.FontSize * scale, layer.Color, w, h, false);
                    builder.Image(image.Path, image.Width, image.Height, layer.X * scale, layer.Y * scale,
                        start + from, start + to, layer.Motion, motion, layer.MotionDuration);
                }
            }

            if (scene.Current)
            {
                string audio = Asset(scene.Audio!);
                if (!project.VoiceMute)
                    builder.Audio(audio, start + scene.Before, 0, scene.AudioDuration,
                        Gain(project.VoiceGain) * Gain(scene.Gain), 0, 0, false);
            }
            else if (!preview && !scene.Silent)
                throw new InvalidOperationException($"音声を再出力してください · {scene.Name}");

            string? closed = ExistingAsset(scene.MouthClosed);
            string? open = ExistingAsset(scene.MouthOpen);
            if ((closed ?? open) is string still)
            {
                bool animated = scene.LipSync && scene.Current && closed is not null && open is not null;
                string? speech = animated ? string.Join("+", PcmWave.Read(File.ReadAllBytes(Asset(scene.Audio!))).Speech()
                    .Select(p => $"(gte(t,{Number(start + scene.Before + p.Start)})*lt(t,{Number(start + scene.Before + p.End)}))")) : null;
                int w = Pixels(scene.CharacterWidth, scale, width);
                double x = scene.CharacterX * scale, y = scene.CharacterY * scale;
                builder.Image(still, w, height, x, y, start, start + scene.Duration,
                    condition: string.IsNullOrEmpty(speech) ? null : $"not({speech})");
                if (!string.IsNullOrEmpty(speech))
                    builder.Image(open!, w, height, x, y, start, start + scene.Duration, condition: speech);
            }

            if (project.Subtitles && !scene.Silent)
            {
                foreach (var caption in scene.Captions.Where(c => c.End > 0 && !string.IsNullOrWhiteSpace(c.Text)))
                {
                    double from = Math.Max(0, scene.Before + caption.Start);
                    double to = Math.Min(scene.Duration, scene.Before + caption.End);
                    if (to <= from)
                        continue;
                    int w = width * 9 / 10;
                    var image = paint(caption.Text, project.SubtitleSize * scale, "#FFFFFF", w, height / 5, true);
                    builder.Image(image.Path, image.Width, image.Height, width / 20.0, project.SubtitleY * scale,
                        start + from, start + to);
                }
            }
        }
        foreach (var clip in project.Clips)
        {
            bool isMusic = clip.Track == Track.BGM;
            if (isMusic ? project.MusicMute : project.EffectMute)
                continue;
            double at = clip.Start;
            if (!isMusic)
            {
                var owner = scenes.FirstOrDefault(s => s.Id == clip.SceneId);
                if (owner is null || clip.Start >= owner.Duration)
                    continue;
                at += offsets[owner.Id];
            }
            double length = clip.Length ?? clip.SourceDuration;
            if (length <= 0 || !double.IsFinite(length))
                continue;
            if (!clip.Loop)
                length = Math.Min(length, clip.SourceDuration);
            double end = Math.Min(at + length, windowStart + duration);
            double from = Math.Max(at, windowStart);
            if (end > from)
                builder.Audio(Asset(clip.Asset), from - windowStart, from - at, end - from,
                    Gain(clip.Gain) * Gain(isMusic ? project.MusicGain : project.EffectGain),
                    clip.FadeIn, clip.FadeOut, clip.Loop, length);
        }

        string filter = Path.Combine(temporary.Path, "timeline.txt");
        await File.WriteAllTextAsync(filter, builder.Finish(), cancel);
        string extension = Path.GetExtension(output);
        string staging = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!, $".{Guid.NewGuid():N}{extension}");
        try
        {
            await RunAsync(ffmpeg, [.. builder.Arguments, "-filter_complex_script", filter,
                "-map", "[outv]", "-map", "[outa]", "-c:v", "libx264", "-preset", preview ? "ultrafast" : "fast",
                "-threads", "4", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k",
                "-movflags", "+faststart", "-t", Number(videoDuration), staging], cancel);
            File.Move(staging, output, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }

        string Asset(string relative) => ExistingAsset(relative) ??
            throw new FileNotFoundException($"素材が見つかりません。差し替えてください · {relative}");

        string? ExistingAsset(string? relative)
        {
            if (relative is null) return null;
            string path = store.Resolve(relative);
            return File.Exists(path) ? path : null;
        }
    }

    private static void ValidateDuration(Scene scene)
    {
        if (!double.IsFinite(scene.Duration) || scene.Duration <= 0 || scene.Duration > 3600 ||
            scene.Before < 0 || scene.After < 0)
            throw new InvalidOperationException($"シーンの長さと余白を確認してください · {scene.Name}");
    }

    private static int Pixels(double value, double scale, int maximum) =>
        Math.Clamp((int)Math.Round(value * scale), 2, maximum);

    private static double Gain(double percent) => Math.Clamp(percent, 0, 200) / 100;

    private sealed class Graph
    {
        private readonly List<string> filters = [];
        private readonly List<string> audio = [];
        private readonly double duration;
        private int input, video;

        public Graph(int width, int height, double duration)
        {
            this.duration = duration;
            filters.Add($"color=c=0x141D2D:s={width}x{height}:r=30:d={Number(duration)}[v0]");
            filters.Add($"anullsrc=r=48000:cl=stereo,atrim=duration={Number(duration)}[silence]");
            audio.Add("[silence]");
        }

        public List<string> Arguments { get; } = ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-filter_complex_threads", "1"];

        public void Image(string file, int width, int height, double x, double y, double from, double to,
            Motion motion = Motion.なし, double motionAt = 0, double motionDuration = 0, string? condition = null)
        {
            int id = input++;
            Arguments.AddRange(["-threads", "1", "-framerate", "30", "-i", file]);
            bool fade = motionDuration > 0 && motion is Motion.フェードイン or Motion.フェードアウト;
            string format = fade ? "rgba" : "yuva420p";
            string source = $"[{id}:v]scale={width}:{height}:force_original_aspect_ratio=decrease,format={format}";
            string xExpression = Number(x);
            if (motionDuration > 0)
            {
                string d = Number(motionDuration), at = Number(motionAt);
                if (fade)
                    source += $",tpad=stop_mode=clone:stop_duration={Number(to)},fade=t={(motion == Motion.フェードイン ? "in" : "out")}:st={Number(Math.Max(0, motionAt))}:d={d}:alpha=1";
                if (motion == Motion.スライド)
                    xExpression += $"-{Number(Math.Max(30, width / 3))}*(1-clip((t-({at}))/{d},0,1))";
            }
            filters.Add($"{source}[img{id}]");
            string active = $"gte(t,{Number(from)})*lt(t,{Number(to)})";
            if (condition is not null)
                active += $"*({condition})";
            filters.Add($"[v{video}][img{id}]overlay=x='{xExpression}':y={Number(y)}:enable='{active}'[v{video + 1}]");
            video++;
        }

        public void Audio(string file, double at, double skip, double length, double gain, double fadeIn, double fadeOut,
            bool loop, double? originalLength = null)
        {
            if (gain <= 0 || length <= 0)
                return;
            int id = input++;
            if (loop) Arguments.AddRange(["-stream_loop", "-1"]);
            Arguments.AddRange(["-threads", "1", "-i", file]);
            double end = originalLength ?? length;
            string source = $"[{id}:a]aformat=sample_rates=48000:sample_fmts=fltp:channel_layouts=stereo,volume={Number(gain)}";
            if (fadeIn > 0)
                source += $",afade=t=in:st=0:d={Number(Math.Min(fadeIn, end))}";
            if (fadeOut > 0)
                source += $",afade=t=out:st={Number(Math.Max(0, end - fadeOut))}:d={Number(Math.Min(fadeOut, end))}";
            long delay = (long)Math.Round(Math.Max(0, at) * 48000);
            source += $",atrim=start={Number(skip)}:duration={Number(length)},asetpts=PTS-STARTPTS,adelay={delay}S:all=1[a{id}]";
            filters.Add(source);
            audio.Add($"[a{id}]");
        }

        public string Finish()
        {
            filters.Add($"[v{video}]format=yuv420p[outv]");
            filters.Add($"{string.Concat(audio)}amix=inputs={audio.Count}:normalize=0:duration=first," +
                $"alimiter=limit=0.95:level=false:latency=true,atrim=duration={Number(duration)}[outa]");
            return string.Join(";\n", filters);
        }
    }

    private static async Task<string> RunAsync(string executable, IEnumerable<string> arguments, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true
        };
        foreach (string arg in arguments) start.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception exception)
        {
            throw new InvalidOperationException($"{executable} を起動できません。FFmpeg の bin フォルダーを PATH に追加してください。", exception);
        }
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(cancel); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException(await stderr);
        return await stdout;
    }
}

public sealed class TemporaryDirectory : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("OdenEditor-").FullName;
    public void Dispose() => Directory.Delete(Path, recursive: true);
}
