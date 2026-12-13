using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using OdenEditor.Core;

namespace OdenEditor;

public partial class MainWindow
{
    private sealed record SplitItem(string Label, double Start, double End, Action<double, double> Move, Action Open);

    private void ReviewSplit(object sender, RoutedEventArgs e) => Execute(() =>
    {
        var first = NeedScene();
        var next = project.Scenes.FirstOrDefault(s => s.Id == first.SplitNextId);
        if (next is null)
        {
            Report("分割後に確認する項目はありません。");
            return;
        }
        if (!first.Current || !next.Current)
        {
            Report("前半と後半の音声を再出力すると、分割後の範囲を確認できます。");
            return;
        }

        while (true)
        {
            var items = SplitItems(first, next);
            if (items.Count == 0)
            {
                first.SplitNextId = null;
                Report("分割後の確認が完了しました。");
                return;
            }
            var dialog = new EditorDialog(this, "分割後の確認", "後半シーンへ移動", width: 590);
            dialog.Label($"{first.Name} · 要確認 {items.Count} 件");
            dialog.Label("前半に残す項目は、各タブで表示・再生時刻を調整してください。");
            var list = new ListBox { ItemsSource = items.Select(i => $"{i.Label} · {i.Start:F2}–{i.End:F2} 秒"),
                                     SelectedIndex = 0, MinHeight = 75, MaxHeight = 265 };
            dialog.Fields.Children.Add(list);
            var open = new Button { Content = "選んだ項目の設定を開く", HorizontalAlignment = HorizontalAlignment.Left,
                                    Margin = new(0, 8, 0, 0) };
            open.Click += (_, _) =>
            {
                if (list.SelectedIndex < 0) return;
                items[list.SelectedIndex].Open();
                dialog.Close();
            };
            dialog.Fields.Children.Add(open);
            if (dialog.ShowDialog() != true || list.SelectedIndex < 0) return;
            var selected = items[list.SelectedIndex];
            var position = new EditorDialog(this, "後半シーンへ移動", "移動を適用");
            position.Label($"{selected.Label} → {next.Name}（{next.Duration:F2} 秒）");
            double proposedStart = Math.Clamp(selected.Start - first.Duration, 0, Math.Max(0, next.Duration - .01));
            double proposedEnd = Math.Min(next.Duration, proposedStart + Math.Max(.01, selected.End - selected.Start));
            var start = position.Input("開始（後半シーンの先頭からの秒数）", proposedStart.ToString("0.###"));
            var end = position.Input("終了（後半シーンの先頭からの秒数）", proposedEnd.ToString("0.###"));
            if (position.ShowDialog() != true) continue;
            double from = ReadNumber(start.Text, "開始", 0, next.Duration + .0005);
            double to = Math.Min(next.Duration, ReadNumber(end.Text, "終了", 0, next.Duration + .0005));
            if (to <= from) throw new InvalidOperationException("終了時刻は開始時刻より後にしてください。");
            selected.Move(from, to);
            BindScene();
        }
    });

    private List<SplitItem> SplitItems(Scene first, Scene next)
    {
        var items = new List<SplitItem>();
        foreach (var layer in first.Layers.Where(l => l.Start >= first.Duration || l.End > first.Duration))
            items.Add(new(layer.Label, layer.Start, layer.End ?? layer.Start + 1, (from, to) =>
            {
                first.Layers.Remove(layer);
                if (layer.MotionAnchor == Anchor.シーン開始) layer.Offset += from - layer.Start;
                layer.Start = from;
                layer.End = to;
                next.Layers.Add(layer);
            }, () =>
            {
                Tabs.SelectedIndex = 1;
                Layers.SelectedItem = layer;
                LayerForm.BringIntoView();
            }));
        foreach (var caption in first.Captions.Where(c => c.End + first.Before > first.Duration || c.Unmatched && c.End <= c.Start))
            items.Add(new($"字幕 · {caption.Text}", caption.Start + first.Before, caption.End + first.Before, (from, to) =>
            {
                first.Captions.Remove(caption);
                var same = next.Captions.FirstOrDefault(c => c.Source == caption.Source && c.Occurrence == caption.Occurrence);
                if (same is not null) next.Captions.Remove(same);
                caption.Start = from - next.Before;
                caption.End = to - next.Before;
                caption.ManualTime = true;
                caption.Unmatched = false;
                next.Captions.Add(caption);
            }, () =>
            {
                Tabs.SelectedIndex = 2;
                BindCaptions(caption);
            }));
        foreach (var clip in project.Clips.Where(c => c.SceneId == first.Id && c.Start + (c.Length ?? c.SourceDuration) > first.Duration))
            items.Add(new($"効果音 · {clip.Label}", clip.Start, clip.Start + (clip.Length ?? clip.SourceDuration), (from, to) =>
            {
                clip.SceneId = next.Id;
                clip.Start = from;
                clip.Length = to - from;
            }, () =>
            {
                Tabs.SelectedIndex = 3;
                Clips.SelectedItem = clip;
                ClipForm.BringIntoView();
            }));
        return items;
    }

    private async void AutoEdit(object sender, RoutedEventArgs e)
    {
        var targets = NeededAudio();
        if (targets.Length > 0)
        {
            var dialog = new EditorDialog(this, "自動編集 · 音声の確認", "対象の音声を出力");
            dialog.Label("最新の音声を必要とするシーンがあります。");
            dialog.Label(string.Join("\n", targets.Select(s => $"{s.Name} · {s.VoiceStatus}")));
            if (dialog.ShowDialog() != true) return;
            await ExecuteAsync("自動編集用の音声を生成しています…", token => GenerateAsync(targets, null, token));
            if (NeededAudio().Length > 0) return;
        }
        await MakePreview(null);
    }

    private Scene[] NeededAudio() => project.Scenes.Where(s => !s.Silent && (!s.Current || !AssetExists(s.Audio))).ToArray();

    private async void PreviewScene(object sender, RoutedEventArgs e)
    {
        if (Selected is Scene scene) await MakePreview(scene.Id, inline: true);
    }

    private async void PreviewAll(object sender, RoutedEventArgs e) => await MakePreview(null);

    private async Task MakePreview(Guid? scene, double seek = 0, bool inline = false)
    {
        await ExecuteAsync("プレビューを作成しています…", async token =>
        {
            ValidateRenderInputs();
            ClosePreview();
            string path = Path.Combine(session.Path, Guid.NewGuid().ToString("N") + ".mp4");
            await Render(path, preview: true, scene, token);
            previewFile = path;
            previewVersion = ProjectStore.Serialize(project);
            previewScene = scene;
            previewStart = seek;
            voicePlayer.Close();
            if (inline)
            {
                InlinePreview.Visibility = Visibility.Visible;
                ScenePlayer.Source = new Uri(path);
                ScenePlayer.Play();
            }
            else
            {
                Tabs.SelectedIndex = 4;
                Player.Source = new Uri(path);
                Player.Play();
            }
            bool provisional = scene.HasValue
                ? NeededAudio().Any(s => s.Id == scene)
                : NeededAudio().Length > 0;
            string label = provisional ? "音声が未生成のシーンを仮の尺で表示しています。" :
                scene.HasValue ? "選択シーンのプレビュー" : "動画全体のプレビュー";
            if (inline) InlineStatus.Text = label;
            else PreviewStatus.Text = label;
            var splitReviews = project.Scenes.Count(s => s.SplitNextId.HasValue);
            Report(splitReviews > 0 ? $"プレビューを作成しました。分割後の確認 · {splitReviews} シーン" : "プレビューを作成しました。");
        });
    }

    private async void ExportVideo(object sender, RoutedEventArgs e)
    {
        if (work is not null) return;
        try
        {
            ValidateRenderInputs();
            var needed = NeededAudio();
            if (needed.Length > 0)
            {
                Tabs.SelectedIndex = 0;
                SceneList.SelectedItem = needed[0];
                throw new InvalidOperationException("書き出す前に最新の音声を出力してください。\n" + string.Join("\n", needed.Select(s => s.Name)));
            }
            var picker = new SaveFileDialog { Filter = "MP4 (*.mp4)|*.mp4", FileName = "動画.mp4", AddExtension = true };
            if (picker.ShowDialog(this) != true) return;
            Player.Pause();
            voicePlayer.Close();
            await ExecuteAsync("MP4 を書き出しています…", async token =>
            {
                await Render(picker.FileName, preview: false, null, token);
                Report($"MP4 を書き出しました · {picker.FileName}");
            });
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task Render(string path, bool preview, Guid? scene, CancellationToken token)
    {
        using var plates = new TemporaryDirectory();
        await Task.Run(() => renderer.RenderAsync(project, store, path, preview, scene,
            (text, fontSize, color, width, height, centered) =>
                Dispatcher.Invoke(() => Paint(plates.Path, text, fontSize, color, width, height, centered)), token), token);
    }

    private static TextPlate Paint(string directory, string content, double size, string color, int width, int height, bool centered)
    {
        double fontSize = Math.Clamp(size, 6, 220);
        var fill = (Color)ColorConverter.ConvertFromString(color);
        FormattedText text;
        while (true)
        {
            text = new FormattedText(content, CultureInfo.GetCultureInfo("ja-JP"), FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Meiryo, Yu Gothic UI, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                fontSize, new SolidColorBrush(fill), 1)
            {
                MaxTextWidth = Math.Max(1, width - 16),
                TextAlignment = centered ? TextAlignment.Center : TextAlignment.Left
            };
            if (text.Height <= height - 12 || fontSize <= 6) break;
            fontSize = Math.Max(6, fontSize * .8);
        }
        if (text.Height > height - 12)
            throw new InvalidOperationException("文字が表示枠に収まりません。文章を短くするか、枠を広げてください。");
        var drawing = new DrawingVisual();
        using (DrawingContext dc = drawing.RenderOpen())
        {
            if (centered)
            {
                var geometry = text.BuildGeometry(new Point(8, 4));
                dc.DrawGeometry(Brushes.Black, new Pen(Brushes.Black, Math.Max(2, fontSize / 7)), geometry);
            }
            dc.DrawText(text, new Point(8, 4));
        }
        // An even-sized transparent plate matches the output pixel grid used by the renderer.
        int plateHeight = (int)Math.Ceiling((text.Height + 12) / 2) * 2;
        var bitmap = new RenderTargetBitmap(width, plateHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".png");
        using (var file = File.Create(path)) encoder.Save(file);
        return new(path, width, plateHeight);
    }

    private void ValidateRenderInputs()
    {
        CheckBindings();
        foreach (var scene in project.Scenes)
        {
            if (!double.IsFinite(scene.Duration) || scene.Duration <= 0)
                throw new InvalidOperationException($"シーンの長さを確認してください · {scene.Name}");
            foreach (var layer in scene.Layers)
            {
                if (!double.IsFinite(layer.Start) || layer.Start < 0 ||
                    (layer.End is double end && (!double.IsFinite(end) || end <= layer.Start)) ||
                    !double.IsFinite(layer.Width) || !double.IsFinite(layer.Height) || layer.Width < 2 || layer.Height < 2 ||
                    !double.IsFinite(layer.MotionDuration) || layer.MotionDuration < 0)
                    throw new InvalidOperationException($"表示区間・サイズ・アニメーションの長さを確認してください · {scene.Name} / {layer.Label}");
            }
        }
        foreach (var clip in project.Clips)
        {
            if (!double.IsFinite(clip.Start) || clip.Start < 0 || clip.Length is double length && (!double.IsFinite(length) || length <= 0)
                || clip.FadeIn < 0 || clip.FadeOut < 0)
                throw new InvalidOperationException($"開始・長さ・フェードを確認してください · {clip.Label}");
        }
    }

    private bool PreviewIsCurrent() => previewVersion == ProjectStore.Serialize(project);

    private void ClosePreview()
    {
        Player.Close();
        Player.Source = null;
        ScenePlayer.Close();
        ScenePlayer.Source = null;
        InlinePreview.Visibility = Visibility.Collapsed;
        if (previewFile is not null)
        {
            try { File.Delete(previewFile); } catch (IOException) { }
        }
        previewFile = null;
        previewVersion = null;
        PreviewStatus.Text = "プレビューを作ると、ここで再生できます。";
    }

    private void MediaOpened(object sender, RoutedEventArgs e)
    {
        if (!Player.NaturalDuration.HasTimeSpan) return;
        Seek.Maximum = Player.NaturalDuration.TimeSpan.TotalSeconds;
        Player.Position = TimeSpan.FromSeconds(Math.Min(previewStart, Seek.Maximum));

    }

    private void InlineMediaOpened(object sender, RoutedEventArgs e)
    {
        if (ScenePlayer.NaturalDuration.HasTimeSpan)
            InlineSeek.Maximum = ScenePlayer.NaturalDuration.TimeSpan.TotalSeconds;
    }

    private void InlineSeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!settingSeek && ScenePlayer?.Source is not null)
            ScenePlayer.Position = TimeSpan.FromSeconds(e.NewValue);
    }

    private async void PlayInline(object sender, RoutedEventArgs e)
    {
        if (Selected is not Scene scene) return;
        if (ScenePlayer.Source is null || !PreviewIsCurrent())
            await MakePreview(scene.Id, inline: true);
        else
            ScenePlayer.Play();
    }

    private void PauseInline(object sender, RoutedEventArgs e)
    {
        if (ScenePlayer.Source is not null) ScenePlayer.Pause();
    }

    private void MediaFailed(object sender, ExceptionRoutedEventArgs e) => Report($"再生できませんでした · {e.ErrorException.Message}");

    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!settingSeek && Player?.Source is not null)
            Player.Position = TimeSpan.FromSeconds(e.NewValue);
    }

    private async void PlayVideo(object sender, RoutedEventArgs e)
    {
        if (Player.Source is null || !PreviewIsCurrent())
        {
            await MakePreview(previewScene);
            return;
        }
        voicePlayer.Close();
        Player.Play();
    }

    private void PauseVideo(object sender, RoutedEventArgs e) { if (Player.Source is not null) Player.Pause(); }
    private void StopVideo(object sender, RoutedEventArgs e) { if (Player.Source is not null) Player.Stop(); }

    private async void JumpScene(object sender, RoutedEventArgs e)
    {
        if (Selected is not Scene scene) return;
        double start = project.Scenes.TakeWhile(s => s != scene).Sum(s => s.Duration);
        if (previewScene is not null || !PreviewIsCurrent() || Player.Source is null)
            await MakePreview(null, start);
        else
            Player.Position = TimeSpan.FromSeconds(start);
    }
}
