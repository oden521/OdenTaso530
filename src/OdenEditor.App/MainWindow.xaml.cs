using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using OdenEditor.Core;

namespace OdenEditor;

public partial class MainWindow : Window
{
    private readonly TemporaryDirectory session = new();
    private readonly Renderer renderer = new();
    private readonly HttpClient http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(90) };
    private readonly VoicevoxHost voicevoxHost;
    private readonly MediaPlayer voicePlayer = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private VoiceEnginePreferences voiceEnginePreferences = VoiceEnginePreferences.Load();
    private Project project;
    private ProjectStore store;
    private string saved = "";
    private bool untitled = true;
    private CancellationTokenSource? work;
    private IReadOnlyList<Speaker> speakers = [];
    private bool bindingVoice, settingSeek;
    private string? previewVersion;
    private Guid? previewScene;
    private double previewStart;
    private string? previewFile;
    private Scene? Selected => SceneList.SelectedItem as Scene;

    public MainWindow()
    {
        project = new() { VoicePort = voiceEnginePreferences.Port };
        voicevoxHost = new(http);
        store = TemporaryStore();
        InitializeComponent();
        MotionChoices.ItemsSource = Enum.GetValues<Motion>();
        AnchorChoices.ItemsSource = Enum.GetValues<Anchor>();
        timer.Tick += (_, _) =>
        {
            settingSeek = true;
            if (Player.Source is not null && Player.NaturalDuration.HasTimeSpan)
            {
                Seek.Value = Player.Position.TotalSeconds;
                PlayTime.Text = $"{Player.Position:hh\\:mm\\:ss} / {Player.NaturalDuration.TimeSpan:hh\\:mm\\:ss}";
            }
            if (ScenePlayer.Source is not null && ScenePlayer.NaturalDuration.HasTimeSpan)
                InlineSeek.Value = ScenePlayer.Position.TotalSeconds;
            settingSeek = false;
        };
        timer.Start();
        voicePlayer.MediaFailed += (_, e) => Report($"試聴に失敗しました · {e.ErrorException.Message}");
        BindProject();
        Report("TXTを取り込むか、「動画編集」で無音シーンを追加してください。");
        Loaded += async (_, _) => await ConnectOnProjectLoadAsync();
    }

    private ProjectStore TemporaryStore() => new(Path.Combine(session.Path, Guid.NewGuid().ToString("N")));

    private void BindProject()
    {
        ClosePreview();
        voicePlayer.Close();
        SceneList.ItemsSource = project.Scenes;
        SceneList.SelectedIndex = project.Scenes.Count > 0 ? 0 : -1;
        Clips.ItemsSource = project.Clips;
        ClipScenes.ItemsSource = project.Scenes;
        CaptionOptions.DataContext = MixForm.DataContext = project;
        Port.Text = project.VoicePort.ToString();
        speakers = [];
        Connection.Text = "未接続";
        ConnectionDetail.Text = "「エンジンを選ぶ」で自動起動を設定できます。起動済みの VOICEVOX には「更新」で接続できます。";
        BindEnginePreferences();
        BindScene();
        saved = ProjectStore.Serialize(project);
        ProjectLabel.Text = untitled ? "未保存のプロジェクト" : store.DirectoryPath;
    }

    private void SceneChanged(object sender, SelectionChangedEventArgs e)
    {
        if (InlinePreview is not null && InlinePreview.Visibility == Visibility.Visible && Selected?.Id != previewScene)
            ClosePreview();
        BindScene();
    }

    private void BindScene()
    {
        if (VoiceForm is null) return;
        var scene = Selected;
        VoiceForm.DataContext = VideoForm.DataContext = SceneMix.DataContext = scene;
        VoiceForm.IsEnabled = scene is { Silent: false };
        VideoForm.IsEnabled = SceneMix.IsEnabled = scene is not null;
        Layers.SelectedIndex = scene?.Layers.Count > 0 ? 0 : -1;
        LayerChanged(Layers, null!);
        BindVoiceChoices();
        BindCaptions();
        RefreshMouth();
        CountLabel.Text = $"{project.Scenes.Count} 件";
    }

    private void RefreshSceneLabels(object sender, RoutedEventArgs e) => RefreshScenes();

    private void RefreshScenes()
    {
        var selected = Selected;
        SceneList.Items.Refresh();
        if (selected is not null) SceneList.SelectedItem = selected;
        BindScene();
    }

    private void TabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source != Tabs || Player is null) return;
        if (Tabs.SelectedIndex != 4 && Player.Source is not null) Player.Pause();
        if (Tabs.SelectedIndex != 1 && ScenePlayer.Source is not null) ScenePlayer.Pause();
        if (Tabs.SelectedIndex != 0) voicePlayer.Stop();
        if (Tabs.SelectedIndex == 2) BindCaptions();
        if (Tabs.SelectedIndex == 4 && previewFile is not null && !PreviewIsCurrent())
            PreviewStatus.Text = "編集内容が変わりました。プレビューを作り直してください。";
    }

    private void Report(string message) => Status.Text = message;

    private void ShowError(Exception exception)
    {
        Report(exception.Message);
        MessageBox.Show(this, exception.Message, "処理を完了できませんでした", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void Execute(Action action)
    {
        if (work is not null) return;
        try { action(); }
        catch (Exception ex) { ShowError(ex); }
    }

    private async Task ExecuteAsync(string description, Func<CancellationToken, Task> action)
    {
        if (work is not null) return;
        using var cancel = new CancellationTokenSource();
        work = cancel;
        WorkArea.IsEnabled = false;
        BusyBar.Visibility = CancelButton.Visibility = Visibility.Visible;
        Report(description);
        try { await action(cancel.Token); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { Report("処理を中止しました。"); }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            work = null;
            WorkArea.IsEnabled = true;
            BusyBar.Visibility = CancelButton.Visibility = Visibility.Collapsed;
        }
    }

    private void CancelWork(object sender, RoutedEventArgs e) => work?.Cancel();

    private async void NewProject(object sender, RoutedEventArgs e)
    {
        var previous = project;
        Execute(() =>
        {
            if (!CanLeave()) return;
            project = new() { VoicePort = voiceEnginePreferences.Port };
            store = TemporaryStore();
            untitled = true;
            BindProject();
            Report("新しいプロジェクトを開きました。");
        });
        if (project != previous) await ConnectOnProjectLoadAsync();
    }

    private async void OpenProject(object sender, RoutedEventArgs e)
    {
        int? missing = null;
        Execute(() =>
        {
            var picker = new OpenFileDialog { Filter = "プロジェクト (project.json; project.json.bak)|project.json;project.json.bak|JSON (*.json)|*.json" };
            if (picker.ShowDialog(this) != true || !CanLeave()) return;
            var loaded = ProjectStore.Load(picker.FileName);
            store = new(Path.GetDirectoryName(picker.FileName)!);
            project = loaded;
            untitled = false;
            BindProject();
            missing = MissingAssets().Count;
        });
        if (missing is null) return;
        await ConnectOnProjectLoadAsync();
        Report(missing == 0 ? "プロジェクトを開きました。" : $"素材が見つかりません · {missing} 件。各タブから差し替えてください。");
    }

    private void SaveProject(object sender, RoutedEventArgs e) => Execute(() => Save());

    private bool Save()
    {
        CheckBindings();
        if (untitled)
        {
            var picker = new OpenFolderDialog { Title = "プロジェクト専用のフォルダーを選択" };
            if (picker.ShowDialog(this) != true) return false;
            var target = new ProjectStore(picker.FolderName);
            if (File.Exists(Path.Combine(target.DirectoryPath, ProjectStore.FileName)))
                throw new IOException("このフォルダーには別のプロジェクトがあります。");
            string assets = Path.Combine(store.DirectoryPath, "assets");
            if (Directory.Exists(assets))
                foreach (var file in Directory.EnumerateFiles(assets))
                {
                    string copy = target.Resolve("assets/" + Path.GetFileName(file));
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    if (!File.Exists(copy)) File.Copy(file, copy);
                }
            target.Save(project);
            store = target;
            untitled = false;
            ProjectLabel.Text = store.DirectoryPath;
        }
        else store.Save(project);
        saved = ProjectStore.Serialize(project);
        Report("プロジェクトを保存しました。");
        return true;
    }

    private bool CanLeave()
    {
        if (saved == ProjectStore.Serialize(project)) return true;
        var choice = MessageBox.Show(this, "現在のプロジェクトを保存しますか？", "未保存の変更",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return choice == MessageBoxResult.No || (choice == MessageBoxResult.Yes && Save());
    }

    private void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (work is not null)
        {
            work.Cancel();
            e.Cancel = true;
            return;
        }
        try { e.Cancel = !CanLeave(); }
        catch (Exception ex) { ShowError(ex); e.Cancel = true; }
        if (e.Cancel) return;
        try { voicevoxHost.Dispose(); }
        catch (Exception ex) { ShowError(ex); e.Cancel = true; return; }
        timer.Stop();
        Player.Close();
        ScenePlayer.Close();
        voicePlayer.Close();
        http.Dispose();
        try { session.Dispose(); } catch (IOException) { }
    }

    private bool AssetExists(string? path) => path is not null && File.Exists(store.Resolve(path));

    private List<string> MissingAssets()
    {
        var paths = new List<string?>();
        foreach (var scene in project.Scenes)
        {
            paths.AddRange(scene.Layers.Select(l => l.Image));
            if (scene.Current) paths.Add(scene.Audio);
            paths.Add(scene.MouthClosed);
            paths.Add(scene.MouthOpen);
        }
        paths.AddRange(project.Clips.Select(c => c.Asset));
        return paths.Where(p => p is not null && !AssetExists(p)).Cast<string>().Distinct().ToList();
    }

    private static double ReadNumber(string input, string label, double min, double max)
    {
        if (!double.TryParse(input, out double n) || !double.IsFinite(n) || n < min || n > max)
            throw new InvalidOperationException($"{label}は {min}〜{max} の範囲で入力してください。");
        return n;
    }

    private Scene NeedScene() => Selected ?? throw new InvalidOperationException("シーンを選択してください。");

    private static string? ChooseFile(Window owner, string filter)
    {
        var picker = new OpenFileDialog { Filter = filter };
        return picker.ShowDialog(owner) == true ? picker.FileName : null;
    }

    private void CheckBindings()
    {
        if (HasError(WorkArea))
            throw new InvalidOperationException("入力欄に数値として読み取れない値があります。");
        static bool HasError(DependencyObject parent)
        {
            if (Validation.GetHasError(parent)) return true;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                if (HasError(VisualTreeHelper.GetChild(parent, i))) return true;
            return false;
        }
    }
}
