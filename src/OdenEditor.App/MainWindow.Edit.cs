using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using OdenEditor.Core;

namespace OdenEditor;

public partial class MainWindow
{
    private const string Pictures = "画像 (*.png;*.jpg;*.jpeg)|*.png;*.jpg;*.jpeg";
    private const string AudioFiles = "音声 (*.wav;*.mp3)|*.wav;*.mp3";

    private void AddSilent(object sender, RoutedEventArgs e) => Execute(() =>
    {
        var dialog = new EditorDialog(this, "無音シーンを追加", "追加");
        var name = dialog.Input("シーン名", "タイトル");
        var duration = dialog.Input("長さ（秒）", "3");
        if (dialog.ShowDialog() != true) return;
        var scene = new Scene
        {
            Name = string.IsNullOrWhiteSpace(name.Text) ? "無音シーン" : name.Text,
            Silent = true, ManualDuration = ReadNumber(duration.Text, "長さ", 0.04, 3600)
        };
        int index = Selected is { } current ? project.Scenes.IndexOf(current) + 1 : project.Scenes.Count;
        project.Scenes.Insert(index, scene);
        SceneList.SelectedItem = scene;
    });

    private void MoveUp(object sender, RoutedEventArgs e) => MoveScene(-1);
    private void MoveDown(object sender, RoutedEventArgs e) => MoveScene(1);

    private void MoveScene(int direction) => Execute(() =>
    {
        var scene = NeedScene();
        int index = project.Scenes.IndexOf(scene), destination = index + direction;
        if (destination >= 0 && destination < project.Scenes.Count) project.Scenes.Move(index, destination);
        SceneList.SelectedItem = scene;
    });

    private void DeleteScene(object sender, RoutedEventArgs e) => Execute(() =>
    {
        var scene = NeedScene();
        if (MessageBox.Show(this, $"「{scene.Name}」をプロジェクトから削除しますか？", "シーンを削除",
            MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        foreach (var clip in project.Clips.Where(c => c.SceneId == scene.Id).ToArray()) project.Clips.Remove(clip);
        foreach (var item in project.Scenes.Where(s => s.SplitNextId == scene.Id)) item.SplitNextId = null;
        int index = project.Scenes.IndexOf(scene);
        project.Scenes.Remove(scene);
        SceneList.SelectedIndex = Math.Min(index, project.Scenes.Count - 1);
        BindScene();
    });

    private void AddImage(object sender, RoutedEventArgs e) => Execute(() =>
    {
        var scene = NeedScene();
        string? path = ChooseFile(this, Pictures);
        if (path is null) return;
        var layer = new Layer { Kind = LayerKind.画像, Image = store.Import(path), Width = 1000, Height = 780 };
        scene.Layers.Add(layer);
        Layers.SelectedItem = layer;
    });

    private void AddTitle(object sender, RoutedEventArgs e) => AddTextLayer(LayerKind.タイトル);
    private void AddDescription(object sender, RoutedEventArgs e) => AddTextLayer(LayerKind.説明文);

    private void AddTextLayer(LayerKind kind) => Execute(() =>
    {
        var scene = NeedScene();
        bool title = kind == LayerKind.タイトル;
        var layer = new Layer { Kind = kind, Text = kind.ToString(), Y = title ? 86 : 650,
                                FontSize = title ? 76 : 54, Height = title ? 240 : 280, Z = 10 };
        scene.Layers.Add(layer);
        Layers.SelectedItem = layer;
        LayerText.Focus();
        LayerText.SelectAll();
    });

    private void ReplaceLayer(object sender, RoutedEventArgs e) => Execute(() =>
    {
        if (Layers.SelectedItem is not Layer { Kind: LayerKind.画像 } layer)
            throw new InvalidOperationException("差し替える画像を選んでください。");
        string? path = ChooseFile(this, Pictures);
        if (path is null) return;
        layer.Image = store.Import(path);
        Layers.Items.Refresh();
    });

    private void RemoveLayer(object sender, RoutedEventArgs e) => Execute(() =>
    {
        if (Layers.SelectedItem is Layer layer) NeedScene().Layers.Remove(layer);
    });

    private void LayerChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LayerForm is null) return;
        var layer = Layers.SelectedItem as Layer;
        LayerForm.DataContext = layer;
        LayerForm.Visibility = layer is null ? Visibility.Collapsed : Visibility.Visible;
        LayerText.Visibility = layer?.Kind == LayerKind.画像 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SetMouthClosed(object sender, RoutedEventArgs e) => SetMouth(false);
    private void SetMouthOpen(object sender, RoutedEventArgs e) => SetMouth(true);

    private void SetMouth(bool open) => Execute(() =>
    {
        var scene = NeedScene();
        string? path = ChooseFile(this, Pictures);
        if (path is null) return;
        if (open) scene.MouthOpen = store.Import(path);
        else scene.MouthClosed = store.Import(path);
        RefreshMouth();
    });

    private void RefreshMouth()
    {
        if (MouthState is null) return;
        MouthState.Text = Selected is not Scene scene ? "" :
            $"閉じた口 · {(AssetExists(scene.MouthClosed) ? "登録済み" : "未設定")}　開いた口 · {(AssetExists(scene.MouthOpen) ? "登録済み" : "未設定")}";
    }

    private async void AddMusic(object sender, RoutedEventArgs e) => await AddClip(Track.BGM);
    private async void AddEffect(object sender, RoutedEventArgs e) => await AddClip(Track.効果音);

    private async Task AddClip(Track track)
    {
        if (track == Track.効果音 && Selected is null) { Report("効果音を置くシーンを選んでください。"); return; }
        var scene = Selected;
        string? path = ChooseFile(this, AudioFiles);
        if (path is null) return;
        await ExecuteAsync("音声素材を取り込んでいます…", async token =>
        {
            double length = await renderer.ProbeAsync(path, token);
            var clip = new Clip { Track = track, SceneId = track == Track.効果音 ? scene?.Id : null,
                                  Asset = store.Import(path), SourceDuration = length };
            project.Clips.Add(clip);
            Clips.SelectedItem = clip;
            Report($"{track} を追加しました。");
        });
    }

    private async void ReplaceClip(object sender, RoutedEventArgs e)
    {
        if (Clips.SelectedItem is not Clip clip) return;
        string? path = ChooseFile(this, AudioFiles);
        if (path is null) return;
        await ExecuteAsync("音声素材を差し替えています…", async token =>
        {
            clip.SourceDuration = await renderer.ProbeAsync(path, token);
            clip.Asset = store.Import(path);
            Clips.Items.Refresh();
            Report("音声素材を差し替えました。");
        });
    }

    private void RemoveClip(object sender, RoutedEventArgs e) => Execute(() =>
    {
        if (Clips.SelectedItem is Clip clip) project.Clips.Remove(clip);
    });

    private void ClipChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ClipForm is null) return;
        var clip = Clips.SelectedItem as Clip;
        ClipForm.DataContext = clip;
        ClipForm.Visibility = clip is null ? Visibility.Collapsed : Visibility.Visible;
        ClipScenes.Visibility = clip?.Track == Track.効果音 ? Visibility.Visible : Visibility.Collapsed;
        ClipBasis.Text = clip?.Track == Track.効果音 ? "開始時刻はシーンの先頭を基準にします。" : "開始時刻は動画全体の先頭を基準にします。";
    }

    private sealed record CaptionRow(Caption Item, string Status)
    {
        public string Source => Item.Source;
        public string Text => Item.Text;
        public double Start => Item.Start;
        public double End => Item.End;
    }

    private void BindCaptions(Caption? selected = null)
    {
        if (Captions is null) return;
        var scene = Selected;
        var rows = scene?.Captions.Select(c => new CaptionRow(c,
            c.Unmatched || c.Start < 0 || c.End > scene.Duration - scene.Before || c.End <= c.Start ? "要確認" :
            c.ManualTime ? "手入力の時刻" : c.ManualText ? "手入力の文言" : "自動")).ToArray() ?? [];
        Captions.ItemsSource = rows;
        Captions.SelectedItem = rows.FirstOrDefault(r => r.Item == selected) ?? rows.FirstOrDefault();
        CaptionTitle.Text = scene is null ? "字幕" : $"字幕 · {scene.Name}";
        int review = rows.Count(r => r.Status == "要確認");
        CaptionStatus.Text = scene is null ? "シーンを選択してください。" :
            !scene.Silent && !scene.Current ? "最新の音声を出力すると字幕を作成できます。" :
            $"{rows.Length} 件 · 要確認 {review} 件（原稿との対応または表示区間を確認してください）";
        CaptionChanged(Captions, null!);
    }

    private void CaptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CaptionForm is null) return;
        var caption = (Captions.SelectedItem as CaptionRow)?.Item;
        CaptionForm.IsEnabled = caption is not null;
        CaptionText.Text = caption?.Text ?? "";
        CaptionStart.Text = caption?.Start.ToString("0.###") ?? "";
        CaptionEnd.Text = caption?.End.ToString("0.###") ?? "";
    }

    private void ApplyCaption(object sender, RoutedEventArgs e) => Execute(() =>
    {
        if (Captions.SelectedItem is not CaptionRow row) return;
        var scene = NeedScene();
        double from = ReadNumber(CaptionStart.Text, "開始", 0, scene.Duration - scene.Before);
        double to = ReadNumber(CaptionEnd.Text, "終了", 0, scene.Duration - scene.Before);
        if (to <= from) throw new InvalidOperationException("終了時刻は開始時刻より後にしてください。");
        var caption = row.Item;
        if (caption.Text != CaptionText.Text)
        {
            caption.Text = CaptionText.Text;
            caption.ManualText = true;
        }
        if (Math.Abs(caption.Start - from) >= .0005 || Math.Abs(caption.End - to) >= .0005)
        {
            caption.Start = from;
            caption.End = to;
            caption.ManualTime = true;
            caption.Unmatched = false;
        }
        BindCaptions(caption);
        Report("字幕の変更を適用しました。");
    });

    private void RebuildCaptionTimes(object sender, RoutedEventArgs e) => Execute(() =>
    {
        var scene = NeedAudio();
        var wave = PcmWave.Read(File.ReadAllBytes(store.Resolve(scene.Audio!)));
        var speech = wave.Speech();
        double duration = wave.Duration;
        var chosen = Captions.SelectedItems.OfType<CaptionRow>().Select(row => row.Item).ToArray();
        if (chosen.Length == 0) { Report("時刻を作り直す字幕を選んでください。"); return; }
        var updates = chosen.Select(c => (Caption: c, Phrase: Editing.Alignment(scene, c, speech))).ToArray();
        var dialog = new EditorDialog(this, "字幕の時刻を作り直す", "時刻を適用");
        dialog.Label("最新の音声を読み込みました。文言と改行は保持されます。");
        foreach (var item in updates)
            dialog.Label(item.Phrase is { } alignment && alignment.End <= duration + .001
                ? $"{item.Caption.Text}\n{item.Caption.Start:F3}–{item.Caption.End:F3} 秒 → {alignment.Start:F3}–{alignment.End:F3} 秒"
                : $"{item.Caption.Text}\n要確認 · 対応する読み上げが見つかりません。");
        if (dialog.ShowDialog() != true) return;
        foreach (var (c, phrase) in updates)
        {
            c.Unmatched = phrase is null || phrase.End > duration + .001;
            if (c.Unmatched) continue;
            c.Start = phrase!.Start;
            c.End = phrase.End;
            c.ManualTime = false;
        }
        BindCaptions(chosen[0]);
        Report("字幕の時刻を更新しました。");
    });

    private async void PlayCaption(object sender, RoutedEventArgs e)
    {
        if (Selected is not Scene scene || Captions.SelectedItem is not CaptionRow row) return;
        await MakePreview(scene.Id, Math.Max(0, scene.Before + row.Start));
    }
}
