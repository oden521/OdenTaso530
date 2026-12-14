using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using OdenEditor.Core;

if (args is ["--host", var host, "--port", var port])
{
    await EngineHostSmoke.RunServerAsync(host, int.Parse(port));
    return;
}

await EngineHostSmoke.CheckAsync();

using var folder = new TemporaryDirectory();
string path = Path.Combine(folder.Path, "日本語 素材");
var store = new ProjectStore(path);
var voiceFixture = new VoiceFixture { IsRunning = false };
using var http = new HttpClient(voiceFixture);
var engine = new Voicevox(http, 50021);
bool unavailable = false;
try { await engine.RefreshAsync(default); }
catch (HttpRequestException) { unavailable = true; }
Require(unavailable, "VOICEVOX 停止中は接続失敗として扱う");
voiceFixture.IsRunning = true;
var empty = await engine.RefreshAsync(default);
Require(empty is { Version: "0.25.0", ReportedSpeakers: 0, Speakers.Count: 0 }, "接続済みでキャラクターが0件");
voiceFixture.SpeakerResponse = """[{"name":"歌唱専用","styles":[{"id":8,"name":"歌唱","type":"sing"}]}]""";
var singing = await engine.RefreshAsync(default);
Require(singing is { ReportedSpeakers: 1, Speakers.Count: 0 }, "読み上げ用スタイルがない一覧と空の一覧を区別する");
voiceFixture.SpeakerResponse = """
    [{"name":"テスト","styles":[{"id":2,"name":"普通","type":"talk"},{"id":8,"name":"歌唱","type":"sing"}]},
     {"name":"旧形式","styles":[{"id":3,"name":"普通"}]}]
    """;
var catalog = await engine.RefreshAsync(default);
Require(catalog.Speakers is [{ Name: "テスト", Styles: [{ Id: 2 }] }, { Name: "旧形式", Styles: [{ Id: 3 }] }],
    "更新で現行形式と旧形式の読み上げスタイルを取り直す");
voiceFixture.SpeakerResponse = """[{"name":"ストリーミング対応","styles":[{"id":4,"name":"普通","type":"streaming_talk"}]}]""";
voiceFixture.HasVersion = false;
var streamingCatalog = await engine.RefreshAsync(default);
Require(streamingCatalog is { Version: null, Speakers: [{ Name: "ストリーミング対応", Styles: [{ Id: 4 }] }] },
    "バージョン情報がなくても streaming_talk を取得する");
var streamingVoice = await engine.SynthesizeAsync("こんにちは。", streamingCatalog.Speakers[0].Styles[0].Id, 1.25, default);
Require(streamingVoice.Duration > 0, "streaming_talk のスタイルIDで通常の音声合成を行う");
var voice = await engine.SynthesizeAsync("こんにちは。次の文です。", 2, 1.25, default);
Require(voice.Phrases.Count == 2 && voice.Phrases[1].Start > voice.Phrases[0].End, "実時間に基づく字幕");
Require(voice.Duration is > .74 and < .75, "PCM WAV の連結");
var silence = await engine.SynthesizeAsync("無音。", 2, 1.25, default);
Require(silence.Phrases.Single().Start < 0, "音声区間がない字幕");

var a = new Scene { Name = "原稿", Text = "こんにちは。次の文です。", Speed = 1.25, StyleId = 2, Before = .14, After = .1 };
a.Audio = store.AssetName(".wav", a.Name);
File.WriteAllBytes(store.Resolve(a.Audio), voice.Wave);
a.AudioVersion = a.Fingerprint;
a.AudioDuration = voice.Duration;
a.Phrases = voice.Phrases;
Editing.UpdateCaptions(a);
var firstCaption = a.Captions[0];
firstCaption.Text = "手修正";
firstCaption.ManualText = true;
var secondCaption = a.Captions[1];
secondCaption.ManualTime = true;
secondCaption.Start = .46;
a.Phrases = voice.Phrases.Select(p => p with { Start = p.Start + .01 }).ToList();
Editing.UpdateCaptions(a);
Require(a.Captions[0].Text == "手修正" && Math.Abs(a.Captions[0].Start - voice.Phrases[0].Start - .01) < .00001, "文言のみ手修正した字幕の追従");
Require(a.Captions[1].Start == .46 && Editing.Alignment(a, a.Captions[1]) is not null, "時刻の手修正を保持");
var alignment = Editing.Alignment(a, a.Captions[1], PcmWave.Read(voice.Wave).Speech());
Require(alignment is not null && Math.Abs(alignment.Start - voice.Phrases[1].Start) <= 1.0 / 30,
    "音声を読み直して字幕の時刻を再計算");
var project = new Project();
project.Scenes.Add(a);
var opening = new Scene { Silent = true, Name = "導入", ManualDuration = .413 };
project.Scenes.Insert(0, opening);
var ending = new Scene { Silent = true, Name = "終わり", ManualDuration = .547 };
project.Scenes.Add(ending);
string red = Image(245, 23, 12), green = Image(16, 235, 50), blue = Image(30, 60, 230), white = Image(240, 240, 240);
opening.Layers.Add(new() { Kind = LayerKind.画像, Image = red, X = 0, Y = 0, Width = 1920, Height = 1080 });
a.Layers.Add(new() { Kind = LayerKind.画像, Image = green, X = 0, Y = 0, Width = 1920, Height = 1080 });
a.Layers.Add(new() { Kind = LayerKind.タイトル, Text = "日本語", X = 140, Y = 90, Motion = Motion.フェードイン, Offset = .1 });
a.Layers.Add(new() { Kind = LayerKind.説明文, Text = "説明", X = 450, Y = 334, Motion = Motion.スライド, Offset = .04 });
a.LipSync = true;
a.MouthClosed = red;
a.MouthOpen = blue;
ending.Layers.Add(new() { Kind = LayerKind.画像, Image = blue, X = 0, Y = 0, Width = 1920, Height = 1080 });
project.Clips.Add(new() { Track = Track.BGM, Asset = a.Audio, SourceDuration = voice.Duration, Loop = true,
    Length = 1.48, Gain = 42, FadeIn = .2, FadeOut = .3 });
project.Clips.Add(new() { Track = Track.効果音, SceneId = ending.Id, Asset = a.Audio, SourceDuration = voice.Duration, Start = .1 });

store.Save(project);
store.Save(project);
Require(File.Exists(Path.Combine(path, "project.json.bak")), "前回の保存のバックアップ");
string relocated = Path.Combine(folder.Path, "移動した プロジェクト");
Directory.Move(path, relocated);
store = new ProjectStore(relocated);
var copy = ProjectStore.Load(Path.Combine(relocated, ProjectStore.FileName));
Require(copy.Scenes[1].Id == a.Id && copy.Scenes[1].Current && File.Exists(store.Resolve(copy.Scenes[1].Audio!)), "相対パスで復元");
int plates = 0;
var renderer = new Renderer();
Require(await renderer.ProbeAsync(store.Resolve(a.Audio), default) > .7, "ffprobe 音声素材");
var target = Path.Combine(folder.Path, "日本語 出力.mp4");
await renderer.RenderAsync(copy, store, target, false, null, Plate, default);
var preview = Path.Combine(folder.Path, "プレビュー.mp4");
await renderer.RenderAsync(copy, store, preview, true, a.Id, Plate, default);
Require(plates >= 6, "字幕・タイトル・説明文の描画");
using var details = JsonDocument.Parse(await Command("ffprobe", "-v", "error", "-show_streams", "-of", "json", target));
var video = details.RootElement.GetProperty("streams")[0];
var audio = details.RootElement.GetProperty("streams")[1];
Require(video.GetProperty("codec_name").GetString() == "h264" && video.GetProperty("width").GetInt32() == 1920 &&
        video.GetProperty("height").GetInt32() == 1080 && video.GetProperty("r_frame_rate").GetString() == "30/1" &&
        audio.GetProperty("codec_name").GetString() == "aac", "MP4 のコーデック・解像度・フレームレート");
string[] durations = (await Command("ffprobe", "-v", "error", "-show_entries", "format=duration", "-of",
    "default=nw=1:nk=1", target)).Trim().Split('\n');
double actual = double.Parse(durations[0], System.Globalization.CultureInfo.InvariantCulture);
Require(Math.Abs(actual - copy.Scenes.Sum(s => s.Duration)) < .034, "フレーム単位で動画尺を検証");
int frames = video.GetProperty("nb_frames").GetString() is string count ? int.Parse(count) : 0;
var raw = Path.Combine(folder.Path, "colors.rgb");
await Command("ffmpeg", "-v", "error", "-i", target, "-vf", "crop=2:2:0:0,format=rgb24", "-an", "-f", "rawvideo", raw);
byte[] colors = File.ReadAllBytes(raw);
int boundary1 = Enumerable.Range(0, frames).First(i => colors[i * 12 + 1] > 130);
int boundary2 = Enumerable.Range(0, frames).First(i => colors[i * 12 + 2] > 130);
Require(Math.Abs(boundary1 / 30.0 - opening.Duration) <= 1.0 / 30.0 &&
        Math.Abs(boundary2 / 30.0 - opening.Duration - a.Duration) <= 1.0 / 30.0, "複数シーンの映像切替時刻");

copy.MusicMute = copy.EffectMute = true;
string narrationOnly = Path.Combine(folder.Path, "ナレーションのみ.mp4");
await renderer.RenderAsync(copy, store, narrationOnly, true, null, Plate, default);
string decoded = Path.Combine(folder.Path, "decoded.wav");
await Command("ffmpeg", "-v", "error", "-i", narrationOnly, "-vn", "-c:a", "pcm_s16le", decoded);
var speech = PcmWave.Read(File.ReadAllBytes(decoded)).Speech();
Require(speech.Count == 2 && Math.Abs(speech[0].Start - opening.Duration - a.Before - voice.Phrases[0].Start) <= 1.0 / 30,
    "MP4 のナレーション開始時刻とトラック消音");

var splitFirst = copy.Scenes[1];
var splitSecond = Editing.Split(copy, splitFirst, "こんにちは。".Length);
Require(!splitFirst.Current && !splitSecond.Current && splitSecond.StyleId == 2 && splitSecond.Speed == 1.25 &&
        copy.Scenes[2] == splitSecond && splitFirst.Text == "こんにちは。" && splitSecond.Text == "次の文です。",
        "分割後の音声設定と並び順");
Require(splitFirst.Layers.Count == 3 && splitFirst.SplitNextId == splitSecond.Id, "分割後の確認用に前半を保存");
Console.WriteLine("すべてのスモークチェックに合格しました。");

string Image(byte r, byte g, byte b)
{
    // FFmpeg reads PPM directly. The checker contains no image library dependency.
    string file = store.AssetName(".ppm", "色");
    using var output = File.Create(store.Resolve(file));
    output.Write(Encoding.ASCII.GetBytes("P6\n16 9\n255\n"));
    for (int i = 0; i < 16 * 9; i++) output.Write([r, g, b]);
    return file;
}

TextPlate Plate(string text, double size, string color, int width, int height, bool centered)
{
    plates++;
    return new(store.Resolve(white), Math.Min(width, 160), Math.Min(height, 90));
}

static void Require(bool result, string test)
{
    if (!result) throw new InvalidOperationException(test);
    Console.WriteLine($"PASS · {test}");
}

static async Task<string> Command(string file, params string[] arguments)
{
    using var process = new Process { StartInfo = new(file) { RedirectStandardOutput = true, RedirectStandardError = true } };
    foreach (string arg in arguments) process.StartInfo.ArgumentList.Add(arg);
    process.Start();
    var stdout = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync();
    if (process.ExitCode != 0) throw new InvalidOperationException(await errors);
    return await stdout;
}

sealed class VoiceFixture : HttpMessageHandler
{
    private bool silent;
    public bool IsRunning { get; set; }
    public bool HasVersion { get; set; } = true;
    public string SpeakerResponse { get; set; } = "[]";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!IsRunning) throw new HttpRequestException("VOICEVOX は停止しています。");
        var uri = request.RequestUri!;
        HttpContent content;
        switch (uri.AbsolutePath)
        {
            case "/version" when HasVersion:
                content = new StringContent("\"0.25.0\"", Encoding.UTF8, "application/json");
                break;
            case "/speakers":
                content = new StringContent(SpeakerResponse, Encoding.UTF8, "application/json");
                break;
            case "/audio_query" when uri.Query.Contains("speaker=2&") || uri.Query.Contains("speaker=4&"):
                silent = Uri.UnescapeDataString(uri.Query).Contains("無音");
                content = new StringContent("{}", Encoding.UTF8, "application/json");
                break;
            case "/synthesis" when request.Content is not null:
                using (var json = JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken)))
                    if (json.RootElement.GetProperty("speedScale").GetDouble() != 1.25)
                        throw new InvalidOperationException("VOICEVOX の速度パラメーター");
                byte[] samples = new byte[8928 * 2];
                for (int i = 1380; !silent && i < 7200; i++)
                {
                    short sample = (short)(Math.Sin(i * 2 * Math.PI * 440 / 24000) * 10000);
                    samples[i * 2] = (byte)sample;
                    samples[i * 2 + 1] = (byte)(sample >> 8);
                }
                content = new ByteArrayContent(new PcmWave(24000, 1, samples).Write());
                break;
            default:
                return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }
}
