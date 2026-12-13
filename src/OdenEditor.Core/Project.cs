using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OdenEditor.Core;

public enum LayerKind { 画像, タイトル, 説明文 }
public enum Motion { なし, フェードイン, フェードアウト, スライド }
public enum Anchor { シーン開始, 読み上げ開始, 読み上げ終了 }
public enum Track { BGM, 効果音 }

public sealed class Project
{
    public int Version { get; init; } = 1;
    public int VoicePort { get; set; } = 50021;
    public ObservableCollection<Scene> Scenes { get; init; } = [];
    public ObservableCollection<Clip> Clips { get; init; } = [];
    public double VoiceGain { get; set; } = 100;
    public double MusicGain { get; set; } = 100;
    public double EffectGain { get; set; } = 100;
    public bool VoiceMute { get; set; }
    public bool MusicMute { get; set; }
    public bool EffectMute { get; set; }
    public bool Subtitles { get; set; } = true;
    public double SubtitleSize { get; set; } = 54;
    public double SubtitleY { get; set; } = 870;
}

public sealed class Scene
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid? SplitNextId { get; set; }
    public string Name { get; set; } = "シーン";
    public string Text { get; set; } = "";
    public bool Silent { get; init; }
    public int? StyleId { get; set; }
    public double Speed { get; set; } = 1;
    public double Gain { get; set; } = 100;
    public double ManualDuration { get; set; } = 3;
    public double Before { get; set; }
    public double After { get; set; }
    public string? Audio { get; set; }
    public string? AudioVersion { get; set; }
    public string? AudioError { get; set; }
    public double AudioDuration { get; set; }
    public bool LipSync { get; set; }
    public string? MouthClosed { get; set; }
    public string? MouthOpen { get; set; }
    public double CharacterX { get; set; } = 1360;
    public double CharacterY { get; set; } = 560;
    public double CharacterWidth { get; set; } = 500;
    public List<Phrase> Phrases { get; set; } = [];
    public ObservableCollection<Layer> Layers { get; init; } = [];
    public ObservableCollection<Caption> Captions { get; init; } = [];

    [JsonIgnore] public string Fingerprint => Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(FormattableString.Invariant($"{StyleId}:{Speed:R}:{Text}"))));
    [JsonIgnore] public bool Current => !Silent && Audio is not null && AudioVersion == Fingerprint;
    [JsonIgnore] public double Duration => Silent ? ManualDuration : Before + (Current ? AudioDuration : ManualDuration) + After;
    [JsonIgnore] public string VoiceStatus => Silent ? "ナレーションなし" : AudioError is not null && !Current ?
        $"失敗 · {AudioError}" : Current ? "生成済み" : Audio is null ? "未生成" : "再出力が必要";
}

public sealed class Layer
{
    public LayerKind Kind { get; init; }
    public string Text { get; set; } = "";
    public string? Image { get; set; }
    public bool Visible { get; set; } = true;
    public double X { get; set; } = 100;
    public double Y { get; set; } = 100;
    public double Width { get; set; } = 1200;
    public double Height { get; set; } = 500;
    public double FontSize { get; set; } = 76;
    public string Color { get; set; } = "#FFFFFF";
    public int Z { get; set; }
    public double Start { get; set; }
    public double? End { get; set; }
    public Motion Motion { get; set; }
    public Anchor MotionAnchor { get; set; }
    public double Offset { get; set; }
    public double MotionDuration { get; set; } = 0.5;
    [JsonIgnore] public string Label => Kind == LayerKind.画像 ? Path.GetFileName(Image) ?? "画像" : $"{Kind} · {Text}";
}

public sealed record Phrase(string Source, double Start, double End, double AudioStart, double AudioEnd);

public sealed class Caption
{
    public string Source { get; set; } = "";
    public int Occurrence { get; set; }
    public string Text { get; set; } = "";
    public double Start { get; set; }
    public double End { get; set; }
    public bool ManualText { get; set; }
    public bool ManualTime { get; set; }
    public bool Unmatched { get; set; }
}

public sealed class Clip
{
    public string Asset { get; set; } = "";
    public Track Track { get; init; }
    public Guid? SceneId { get; set; }
    public double Start { get; set; }
    public double? Length { get; set; }
    public double Gain { get; set; } = 80;
    public double FadeIn { get; set; }
    public double FadeOut { get; set; }
    public bool Loop { get; set; }
    public double SourceDuration { get; set; }
    [JsonIgnore] public string Label => Path.GetFileName(Asset);
}

public sealed class ProjectStore(string directory)
{
    public const string FileName = "project.json";
    public string DirectoryPath { get; } = Path.GetFullPath(directory);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string Serialize(Project project) => JsonSerializer.Serialize(project, Options);
    public static Project Load(string path)
    {
        var project = JsonSerializer.Deserialize<Project>(File.ReadAllText(path), Options);
        if (project is null || project.Version != 1)
            throw new InvalidDataException("対応していないプロジェクト形式です。");
        return project;
    }

    public void Save(Project project)
    {
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath, FileName);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, Serialize(project));
            if (File.Exists(path))
                File.Replace(temporary, path, path + ".bak");
            else
                File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public string Import(string path)
    {
        var relative = AssetName(Path.GetExtension(path), Path.GetFileNameWithoutExtension(path));
        File.Copy(path, Resolve(relative));
        return relative;
    }

    public string AssetName(string extension, string name)
    {
        Directory.CreateDirectory(Path.Combine(DirectoryPath, "assets"));
        name = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim(' ', '.');
        name = name.Length > 60 ? name[..60] : name;
        return $"assets/{name}_{Guid.NewGuid():N}{extension}";
    }

    public string Resolve(string relative)
    {
        var root = Path.TrimEndingDirectorySeparator(DirectoryPath) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (Path.IsPathRooted(relative) || !path.StartsWith(root,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("素材のパスはプロジェクト内にある必要があります。");
        return path;
    }
}

public static class Editing
{
    public static Scene Split(Project project, Scene first, int caret)
    {
        if (first.Silent || caret <= 0 || caret >= first.Text.Length ||
            (char.IsHighSurrogate(first.Text[caret - 1]) && char.IsLowSurrogate(first.Text[caret])) ||
            string.IsNullOrWhiteSpace(first.Text[..caret]) || string.IsNullOrWhiteSpace(first.Text[caret..]))
            throw new InvalidOperationException("分ける位置にカーソルを置いてください。前後に原稿が必要です。");
        if (first.SplitNextId is not null)
            throw new InvalidOperationException("このシーンには分割後の確認があります。先に確認を完了してください。");

        var next = new Scene
        {
            Name = first.Name + "（後半）", Text = first.Text[caret..], StyleId = first.StyleId,
            Speed = first.Speed, Gain = first.Gain, After = first.After
        };
        first.Text = first.Text[..caret];
        first.After = 0;
        first.AudioError = null;
        first.SplitNextId = next.Id;
        project.Scenes.Insert(project.Scenes.IndexOf(first) + 1, next);
        return next;
    }

    public static void UpdateCaptions(Scene scene)
    {
        var old = scene.Captions.ToDictionary(c => (c.Source, c.Occurrence));
        var occurrences = new Dictionary<string, int>();
        scene.Captions.Clear();
        foreach (var phrase in scene.Phrases)
        {
            int ordinal = occurrences.GetValueOrDefault(phrase.Source);
            occurrences[phrase.Source] = ordinal + 1;
            if (!old.Remove((phrase.Source, ordinal), out var caption))
                caption = new() { Source = phrase.Source, Occurrence = ordinal, Text = phrase.Source };
            if (!caption.ManualTime && phrase.Start >= 0)
                (caption.Start, caption.End) = (phrase.Start, phrase.End);
            caption.Unmatched = phrase.Start < 0;
            scene.Captions.Add(caption);
        }
        foreach (var caption in old.Values.Where(c => c.ManualTime || c.ManualText || scene.SplitNextId is not null))
        {
            caption.Unmatched = true;
            scene.Captions.Add(caption);
        }
    }

    public static Phrase? Alignment(Scene scene, Caption caption, IReadOnlyList<(double Start, double End)>? speech = null)
    {
        var phrase = scene.Phrases.Where(p => p.Source == caption.Source).Skip(caption.Occurrence).FirstOrDefault();
        if (phrase is null) return null;
        if (speech is null) return phrase.Start >= 0 ? phrase : null;
        var audible = speech.Where(p => p.Start < phrase.AudioEnd && p.End > phrase.AudioStart).ToArray();
        return audible.Length == 0 ? null : phrase with
        {
            Start = Math.Max(phrase.AudioStart, audible[0].Start),
            End = Math.Min(phrase.AudioEnd, audible[^1].End)
        };
    }

    public static string Number(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
}
