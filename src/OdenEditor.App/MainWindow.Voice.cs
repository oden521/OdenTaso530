using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OdenEditor.Core;

namespace OdenEditor;

public partial class MainWindow
{
    private async void RefreshVoicevox(object sender, RoutedEventArgs e) => await RefreshVoicevoxAsync(rememberPort: true);

    private Task ConnectOnProjectLoadAsync() => voiceEnginePreferences.AutoStart ? RefreshVoicevoxAsync() : Task.CompletedTask;

    private Task RefreshVoicevoxAsync(bool rememberPort = false) => ExecuteAsync("VOICEVOX の接続とキャラクターを確認しています…", async cancel =>
    {
        int port = ReadVoicePort();
        if (rememberPort && port != voiceEnginePreferences.Port)
            SaveEnginePreferences(voiceEnginePreferences with { Port = port });
        project.VoicePort = port;
        Connection.Text = "更新中…";
        ConnectionDetail.Text = "";
        speakers = [];
        try
        {
            string? executable = voiceEnginePreferences.AutoStart ? voiceEnginePreferences.Executable : null;
            var connected = await voicevoxHost.ConnectAsync(port, executable, () =>
            {
                Connection.Text = "VOICEVOX Engine を起動中…";
                ConnectionDetail.Text = "キャラクター一覧の取得を待っています。";
                Report(ConnectionDetail.Text);
            }, cancel);
            var catalog = connected.Catalog;
            speakers = catalog.Speakers;
            var (status, result) = (catalog.ReportedSpeakers, speakers.Count) switch
            {
                (0, _) => ("キャラクターなし", "エンジンから返されたキャラクターは0件です。VOICEVOX 側でキャラクターを選べるか確認して、もう一度「更新」を押してください。"),
                (_, 0) => ("読み上げ用スタイルなし", "このエンジンに読み上げ用のスタイルがありません。読み上げ用の VOICEVOX とポートを確認してください。"),
                _ => ($"読み上げ {speakers.Count} キャラクター", $"キャラクター一覧を更新しました · {speakers.Count} 件")
            };
            string engineLabel = catalog.Version is string version ? $" · エンジン {version}" : "";
            string source = connected.StartedByEditor ? "アプリから起動" : "起動済みのエンジン";
            Connection.Text = $"接続済み{engineLabel} · {status} · {source}";
            ConnectionDetail.Text = result;
            Report(result);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Connection.Text = "更新を中止しました";
            ConnectionDetail.Text = "再取得するには「更新」を押してください。";
            throw;
        }
        catch (OperationCanceledException)
        {
            Connection.Text = "接続の応答待ちがタイムアウトしました";
            ConnectionDetail.Text = $"VOICEVOX が起動してから、ポート {port} で「更新」を押してください。";
            Report(ConnectionDetail.Text);
        }
        catch (VoicevoxLaunchException ex)
        {
            Connection.Text = "VOICEVOX Engine を起動できません";
            ConnectionDetail.Text = ex.Message;
            Report(ConnectionDetail.Text);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is null)
        {
            Connection.Text = "未接続";
            ConnectionDetail.Text = $"ポート {port} に接続できません。VOICEVOX を起動し、ポートを確認して「更新」を押してください。";
            Report(ConnectionDetail.Text);
        }
        catch (HttpRequestException ex) when (ex.StatusCode is { } code)
        {
            Connection.Text = "キャラクター一覧の取得に失敗しました";
            ConnectionDetail.Text = $"127.0.0.1:{port}/speakers が HTTP {(int)code} を返しました。VOICEVOX 本体で読み上げを試してください。";
            Report(ConnectionDetail.Text);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            Connection.Text = "キャラクター一覧の応答を読み取れません";
            ConnectionDetail.Text = $"127.0.0.1:{port}/speakers の応答が VOICEVOX のキャラクター一覧の形式と一致しません。";
            Report(ConnectionDetail.Text);
        }
        finally
        {
            BindVoiceChoices();
        }
    });

    private async void ChooseVoicevoxEngine(object sender, RoutedEventArgs e)
    {
        bool changed = false;
        Execute(() =>
        {
            var picker = new OpenFileDialog
            {
                Title = "公式 VOICEVOX Engine の run.exe を選択",
                Filter = "VOICEVOX Engine (run.exe)|run.exe"
            };
            string[] candidates =
            [
                voiceEnginePreferences.Executable ?? "",
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "VOICEVOX", "vv-engine", "run.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "VOICEVOX", "vv-engine", "run.exe")
            ];
            if (candidates.FirstOrDefault(File.Exists) is string installed)
                picker.InitialDirectory = Path.GetDirectoryName(installed);
            if (picker.ShowDialog(this) != true) return;
            if (!string.Equals(Path.GetFileName(picker.FileName), "run.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("公式 VOICEVOX Engine の run.exe を選んでください。");
            SaveEnginePreferences(new(picker.FileName, AutoStart: true, Port: ReadVoicePort()));
            changed = true;
        });
        if (changed) await RefreshVoicevoxAsync();
    }

    private async void ToggleVoicevoxAutoStart(object sender, RoutedEventArgs e)
    {
        bool changed = false;
        Execute(() =>
        {
            SaveEnginePreferences(voiceEnginePreferences with { AutoStart = VoicevoxAutoStart.IsChecked == true, Port = ReadVoicePort() });
            changed = true;
        });
        BindEnginePreferences();
        if (changed && voiceEnginePreferences.AutoStart) await RefreshVoicevoxAsync();
    }

    private void SaveEnginePreferences(VoiceEnginePreferences preferences)
    {
        preferences.Save();
        voiceEnginePreferences = preferences;
        BindEnginePreferences();
    }

    private void BindEnginePreferences()
    {
        VoicevoxAutoStart.IsEnabled = voiceEnginePreferences.Executable is not null;
        VoicevoxAutoStart.IsChecked = voiceEnginePreferences.AutoStart;
        VoicevoxEnginePath.Text = voiceEnginePreferences.Executable ?? "自動起動するエンジンは未登録です";
        VoicevoxEnginePath.ToolTip = voiceEnginePreferences.Executable;
    }

    private int ReadVoicePort() => int.TryParse(Port.Text, out int port) && port is > 0 and <= 65535 ? port :
        throw new InvalidOperationException("VOICEVOX のポートは 1〜65535 です。");

    private Voicevox Engine => new(http, project.VoicePort);

    private void BindVoiceChoices()
    {
        if (Characters is null || Styles is null) return;
        bindingVoice = true;
        var speaker = speakers.FirstOrDefault(s => s.Styles.Any(v => v.Id == Selected?.StyleId));
        Characters.ItemsSource = speakers;
        Characters.SelectedItem = speaker;
        Styles.ItemsSource = speaker?.Styles;
        Styles.SelectedItem = speaker?.Styles.FirstOrDefault(v => v.Id == Selected?.StyleId);
        bindingVoice = false;
    }

    private void CharacterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (bindingVoice || Styles is null || Selected is not { Silent: false } scene) return;
        if (Characters.SelectedItem is not Speaker speaker) return;
        Styles.ItemsSource = speaker.Styles;
        Styles.SelectedIndex = 0;
        scene.AudioError = null;
    }

    private void StyleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (bindingVoice || Selected is not { Silent: false } scene || Styles.SelectedItem is not VoiceStyle voice) return;
        scene.StyleId = voice.Id;
        scene.AudioError = null;
        Report($"音声設定 · {scene.Name} · {scene.VoiceStatus}");
    }

    private void ImportText(object sender, RoutedEventArgs e) => Execute(() =>
    {
        var picker = new OpenFileDialog { Filter = "UTF-8 テキスト (*.txt)|*.txt", Multiselect = true };
        if (picker.ShowDialog(this) != true) return;
        var errors = new List<string>();
        Scene? first = null;
        int count = 0;
        foreach (string path in picker.FileNames)
        {
            try
            {
                string body = new UTF8Encoding(false, true).GetString(File.ReadAllBytes(path)).TrimStart('\uFEFF');
                var scene = new Scene { Name = Path.GetFileNameWithoutExtension(path), Text = body };
                project.Scenes.Add(scene);
                first ??= scene;
                count++;
            }
            catch (Exception ex) when (ex is IOException or DecoderFallbackException or UnauthorizedAccessException)
            {
                errors.Add(Path.GetFileName(path) + " · " + ex.Message);
            }
        }
        if (first is not null) SceneList.SelectedItem = first;
        CountLabel.Text = $"{project.Scenes.Count} 件";
        Report($"{count} 件を取り込みました。キャラクターを選んで音声を出力できます。");
        if (errors.Count > 0) MessageBox.Show(this, string.Join("\n", errors), "取り込めなかったファイル");
    });

    private void SaveText(object sender, RoutedEventArgs e) => Execute(() =>
    {
        var scene = NeedScene();
        var picker = new SaveFileDialog { Filter = "UTF-8 テキスト (*.txt)|*.txt", FileName = SafeName(scene.Name) + ".txt", AddExtension = true };
        if (picker.ShowDialog(this) != true) return;
        File.WriteAllText(picker.FileName, scene.Text, new UTF8Encoding(false));
        Report($"原稿を保存しました · {picker.FileName}");
    });

    private void SplitText(object sender, RoutedEventArgs e) => Execute(() =>
    {
        var scene = NeedScene();
        int caret = ScriptText.CaretIndex;
        Editing.Split(project, scene, caret);
        RefreshScenes();
        ScriptText.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        Report("原稿を分割しました。両方の音声を出力した後、動画編集タブで「分割後の確認」を開けます。");
    });

    private async void OutputOne(object sender, RoutedEventArgs e)
    {
        if (Selected is not { Silent: false } scene) return;
        await ExecuteAsync("音声を生成しています…", token => GenerateAsync([scene], null, token));
    }

    private async void BatchOutput(object sender, RoutedEventArgs e)
    {
        var targets = SelectBatch("一括出力", "WAV を生成する原稿を選んでください。各原稿の音声設定を使います。");
        if (targets.Length > 0)
            await ExecuteAsync("一括出力しています…", token => GenerateAsync(targets, ChooseOutputFolder(), token));
    }

    private async void RetryAudio(object sender, RoutedEventArgs e)
    {
        var targets = project.Scenes.Where(s => !s.Silent && s.AudioError is not null).ToArray();
        if (targets.Length == 0) { Report("再出力する失敗項目はありません。"); return; }
        await ExecuteAsync("失敗した音声を再出力しています…", token => GenerateAsync(targets, null, token));
    }

    private string? ChooseOutputFolder()
    {
        var picker = new OpenFolderDialog { Title = "WAV の保存先を選択（キャンセルするとアプリ内のみに生成）" };
        return picker.ShowDialog(this) == true ? picker.FolderName : null;
    }

    private async Task GenerateAsync(Scene[] targets, string? folder, CancellationToken cancel)
    {
        CheckBindings();
        voicePlayer.Close();
        int success = 0;
        var failures = new List<string>();
        try
        {
            for (int i = 0; i < targets.Length; i++)
            {
                cancel.ThrowIfCancellationRequested();
                var scene = targets[i];
                Report($"音声出力 {i + 1}/{targets.Length} · {scene.Name}");
                try
                {
                    if (scene.StyleId is not int style)
                        throw new InvalidOperationException("キャラクターとしゃべり方を選択してください。");
                    var result = await Engine.SynthesizeAsync(scene.Text, style, scene.Speed, cancel);
                    if (result.Duration <= 0) throw new InvalidDataException("読み上げる文字がありません。");
                    string relative = store.AssetName(".wav", scene.Name);
                    await File.WriteAllBytesAsync(store.Resolve(relative), result.Wave, cancel);
                    scene.Audio = relative;
                    scene.AudioVersion = scene.Fingerprint;
                    scene.AudioDuration = result.Duration;
                    scene.Phrases = result.Phrases;
                    scene.AudioError = null;
                    Editing.UpdateCaptions(scene);
                }
                catch (Exception ex) when (!cancel.IsCancellationRequested)
                {
                    string error = ex is HttpRequestException { StatusCode: null }
                        ? "VOICEVOX に接続できません。起動とポートを確認してください。" : ex.Message;
                    scene.AudioError = error;
                    failures.Add($"{scene.Name} · {error}");
                    continue;
                }
                success++;
                if (folder is not null)
                {
                    try
                    {
                        File.Copy(store.Resolve(scene.Audio!), Path.Combine(folder, BatchName(folder, scene.Name)));
                    }
                    catch (IOException ex) { failures.Add($"{scene.Name} · WAV の保存に失敗しました。{ex.Message}"); }
                    catch (UnauthorizedAccessException ex) { failures.Add($"{scene.Name} · WAV の保存に失敗しました。{ex.Message}"); }
                }
            }
        }
        finally { RefreshScenes(); }
        Report($"音声生成 {success}/{targets.Length} 件 · 問題 {failures.Count} 件");
        if (failures.Count > 0)
        {
            var dialog = new EditorDialog(this, "音声出力の結果", "閉じる");
            dialog.Label(string.Join("\n", failures));
            dialog.ShowDialog();
        }
    }

    private void PlayVoice(object sender, RoutedEventArgs e) => Execute(() =>
    {
        if (voicePlayer.Source is not null)
        {
            voicePlayer.Close();
            return;
        }
        var scene = NeedAudio();
        voicePlayer.Open(new Uri(store.Resolve(scene.Audio!)));
        voicePlayer.MediaEnded -= VoiceEnded;
        voicePlayer.MediaEnded += VoiceEnded;
        voicePlayer.Play();
    });

    private void VoiceEnded(object? sender, EventArgs e) => voicePlayer.Close();

    private void SaveWave(object sender, RoutedEventArgs e) => Execute(() =>
    {
        var scene = NeedAudio();
        var picker = new SaveFileDialog { Filter = "WAV (*.wav)|*.wav", AddExtension = true, FileName = SafeName(scene.Name) + ".wav" };
        if (picker.ShowDialog(this) != true) return;
        File.Copy(store.Resolve(scene.Audio!), picker.FileName, overwrite: true);
        Report($"WAV を保存しました · {picker.FileName}");
    });

    private Scene NeedAudio()
    {
        var scene = NeedScene();
        if (!scene.Current || !AssetExists(scene.Audio))
            throw new InvalidOperationException("先に、この原稿の最新の音声を出力してください。");
        return scene;
    }

    private Scene[] SelectBatch(string title, string explanation)
    {
        var eligible = project.Scenes.Where(s => !s.Silent).ToArray();
        if (eligible.Length == 0) { Report("原稿を取り込んでください。"); return []; }
        var dialog = new EditorDialog(this, title, "選んだ原稿で続ける");
        dialog.Label(explanation);
        var all = new CheckBox { Content = "全件を選択", IsChecked = true };
        dialog.Fields.Children.Add(all);
        var boxes = eligible.Select(s => new CheckBox { Content = s.Name, IsChecked = true }).ToArray();
        foreach (var box in boxes) dialog.Fields.Children.Add(box);
        all.Checked += (_, _) => { foreach (var box in boxes) box.IsChecked = true; };
        all.Unchecked += (_, _) => { foreach (var box in boxes) box.IsChecked = false; };
        return dialog.ShowDialog() == true ? eligible.Where((s, i) => boxes[i].IsChecked == true).ToArray() : [];
    }

    private void BatchEdit(object sender, RoutedEventArgs e) => Execute(() =>
    {
        var target = SelectBatch("一括編集", "音声設定を変更する原稿を選んでください。");
        if (target.Length == 0) return;
        var dialog = new EditorDialog(this, "一括編集", "設定を適用");
        dialog.Label($"{target.Length} 件の設定を変更します。音声の生成は一括出力から行えます。");
        var changeCharacter = new CheckBox { Content = "キャラクターも変更する" };
        dialog.Fields.Children.Add(changeCharacter);
        dialog.Label("キャラクター（スタイル候補の選択元）");
        var character = new ComboBox { ItemsSource = speakers, DisplayMemberPath = "Name" };
        var style = new ComboBox { DisplayMemberPath = "Name" };
        character.SelectionChanged += (_, _) => style.ItemsSource = (character.SelectedItem as Speaker)?.Styles;
        dialog.Fields.Children.Add(character);
        dialog.Label("しゃべり方（未選択なら保持）");
        dialog.Fields.Children.Add(style);
        var speed = dialog.Input("速度（未入力なら保持）", "");
        if (dialog.ShowDialog() != true) return;
        double? value = string.IsNullOrWhiteSpace(speed.Text) ? null : ReadNumber(speed.Text, "速度", 0.5, 2);
        if (changeCharacter.IsChecked == true && style.SelectedItem is null)
            throw new InvalidOperationException("キャラクターを変更する場合はしゃべり方も選んでください。");
        if (style.SelectedItem is VoiceStyle && changeCharacter.IsChecked != true &&
            character.SelectedItem is Speaker speaker && target.Any(s => !speaker.Styles.Any(v => v.Id == s.StyleId)))
            throw new InvalidOperationException("選んだスタイルを使えない原稿があります。キャラクターも変更するか、対象を絞ってください。");
        foreach (var scene in target)
        {
            if (style.SelectedItem is VoiceStyle choice) scene.StyleId = choice.Id;
            if (value is double rate) scene.Speed = rate;
            scene.AudioError = null;
        }
        RefreshScenes();
        Report($"{target.Length} 件の設定を更新しました。");
    });

    private static string SafeName(string name)
    {
        string clean = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim(' ', '.');
        return string.IsNullOrEmpty(clean) ? "原稿" : clean[..Math.Min(60, clean.Length)];
    }

    private static string BatchName(string folder, string name)
    {
        string clean = SafeName(name);
        string file = clean + ".wav";
        for (int sequence = 2; File.Exists(Path.Combine(folder, file)); sequence++)
            file = $"{clean}_{sequence}.wav";
        return file;
    }
}
