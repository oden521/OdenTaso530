using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace OdenEditor.Core;

public sealed record VoiceStyle(int Id, string Name);
public sealed record Speaker(string Name, IReadOnlyList<VoiceStyle> Styles);
public sealed record VoiceCatalog(string? Version, int ReportedSpeakers, IReadOnlyList<Speaker> Speakers);
public sealed record VoiceResult(byte[] Wave, double Duration, List<Phrase> Phrases);

public sealed class Voicevox(HttpClient client, int port)
{
    private readonly Uri address = port is > 0 and <= 65535 ? new($"http://127.0.0.1:{port}/") :
        throw new ArgumentOutOfRangeException(nameof(port), "ポートは 1〜65535 です。");

    public async Task<VoiceCatalog> RefreshAsync(CancellationToken cancel)
    {
        var list = await client.GetFromJsonAsync<ApiSpeaker?[]>(new Uri(address, "speakers"), cancel)
            ?? throw new JsonException("VOICEVOX のキャラクター一覧がありません。");
        var speakers = new List<Speaker>(list.Length);
        foreach (var item in list)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Name) || item.Styles is null)
                throw new JsonException("VOICEVOX のキャラクター情報を読み取れません。");

            var styles = new List<VoiceStyle>();
            foreach (var style in item.Styles)
            {
                if (style?.Id is not int id || string.IsNullOrWhiteSpace(style.Name))
                    throw new JsonException("VOICEVOX のスタイル情報を読み取れません。");
                if (style.Type is null || string.Equals(style.Type, "talk", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(style.Type, "streaming_talk", StringComparison.OrdinalIgnoreCase))
                    styles.Add(new(id, style.Name));
            }
            if (styles.Count > 0)
                speakers.Add(new(item.Name, styles));
        }
        return new(await ReadVersionAsync(cancel), list.Length, speakers);
    }

    private async Task<string?> ReadVersionAsync(CancellationToken cancel)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        request.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var version = await client.GetFromJsonAsync<string>(new Uri(address, "version"), request.Token);
            return string.IsNullOrWhiteSpace(version) ? null : version;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or NotSupportedException ||
                                   ex is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            // Version is informational. A valid /speakers response is enough to use the engine.
            return null;
        }
    }

    private sealed record ApiSpeaker(string? Name, ApiStyle?[]? Styles);
    private sealed record ApiStyle(int? Id, string? Name, string? Type);

    public async Task<VoiceResult> SynthesizeAsync(string text, int style, double speed, CancellationToken cancel)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("原稿が空です。");
        if (!double.IsFinite(speed) || speed is < 0.5 or > 2)
            throw new InvalidOperationException("速度は 0.5〜2.0 倍で入力してください。");

        var phrases = new List<Phrase>();
        using var pcm = new MemoryStream();
        const int sampleRate = 24000;
        foreach (string source in SplitText(text))
        {
            var path = $"audio_query?speaker={style}&text={Uri.EscapeDataString(source)}";
            using var queryResponse = await client.PostAsync(new Uri(address, path), null, cancel);
            queryResponse.EnsureSuccessStatusCode();
            var query = await queryResponse.Content.ReadFromJsonAsync<JsonObject>(cancel)
                ?? throw new InvalidDataException("VOICEVOX の音声設定を取得できません。");
            query["speedScale"] = speed;
            query["outputSamplingRate"] = sampleRate;
            query["outputStereo"] = false;
            using var synthesis = await client.PostAsJsonAsync(new Uri(address, $"synthesis?speaker={style}"), query, cancel);
            synthesis.EnsureSuccessStatusCode();
            var chunk = PcmWave.Read(await synthesis.Content.ReadAsByteArrayAsync(cancel));
            if (chunk.SampleRate != sampleRate || chunk.Channels != 1)
                throw new InvalidDataException("VOICEVOX が未対応の WAV 形式を返しました。");

            double offset = pcm.Length / (sampleRate * 2.0);
            var audible = chunk.Speech();
            if (audible.Count > 0)
                phrases.Add(new(source, offset + audible[0].Start, offset + audible[^1].End, offset, offset + chunk.Duration));
            else
                phrases.Add(new(source, -1, -1, offset, offset + chunk.Duration));
            pcm.Write(chunk.Bytes);
        }
        var audio = new PcmWave(sampleRate, 1, pcm.ToArray());
        return new(audio.Write(), audio.Duration, phrases);
    }

    private static IEnumerable<string> SplitText(string text)
    {
        foreach (Match sentence in Regex.Matches(text, @"[^。！？!?\r\n]+[。！？!?]*|[。！？!?]+"))
        {
            string source = sentence.Value.Trim();
            if (!source.Any(char.IsLetterOrDigit))
                continue;
            for (int start = 0; start < source.Length;)
            {
                int length = Math.Min(160, source.Length - start);
                if (start + length < source.Length && char.IsHighSurrogate(source[start + length - 1]))
                    length--;
                yield return source.Substring(start, length);
                start += length;
            }
        }
    }
}

public sealed record PcmWave(int SampleRate, short Channels, byte[] Bytes)
{
    public double Duration => Bytes.Length / (SampleRate * Channels * 2.0);

    public static PcmWave Read(byte[] wave)
    {
        using var stream = new MemoryStream(wave, writable: false);
        using var reader = new BinaryReader(stream, Encoding.ASCII);
        if (Code() != "RIFF") throw InvalidWave();
        reader.ReadUInt32();
        if (Code() != "WAVE") throw InvalidWave();
        int rate = 0;
        short channels = 0;
        byte[]? data = null;
        while (stream.Length - stream.Position >= 8)
        {
            string id = Code();
            uint size = reader.ReadUInt32();
            long end = stream.Position + size;
            if (end > stream.Length)
                throw InvalidWave();
            if (id == "fmt " && size >= 16)
            {
                if (reader.ReadInt16() != 1) throw InvalidWave();
                channels = reader.ReadInt16();
                rate = reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadInt16();
                if (reader.ReadInt16() != 16) throw InvalidWave();
            }
            if (id == "data")
                data = reader.ReadBytes((int)size);
            stream.Position = end + (size & 1);
        }
        if (data is null || channels is < 1 or > 2 || rate < 8000 || data.Length % (channels * 2) != 0)
            throw InvalidWave();
        return new(rate, channels, data);

        string Code() => Encoding.ASCII.GetString(reader.ReadBytes(4));
        static InvalidDataException InvalidWave() => new("16-bit PCM WAV を読み込めませんでした。");
    }

    public byte[] Write()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        Code("RIFF"); writer.Write(36 + Bytes.Length); Code("WAVE");
        Code("fmt "); writer.Write(16); writer.Write((short)1); writer.Write(Channels);
        writer.Write(SampleRate); writer.Write(SampleRate * Channels * 2);
        writer.Write((short)(Channels * 2)); writer.Write((short)16);
        Code("data"); writer.Write(Bytes.Length); writer.Write(Bytes);
        return stream.ToArray();
        void Code(string code) => writer.Write(Encoding.ASCII.GetBytes(code));
    }

    public List<(double Start, double End)> Speech()
    {
        var periods = new List<(double Start, double End)>();
        int frameBytes = Channels * 2;
        int window = Math.Max(1, SampleRate / 30);
        int frames = Bytes.Length / frameBytes;
        for (int start = 0; start < frames; start += window)
        {
            int end = Math.Min(start + window, frames);
            double squared = 0;
            for (int i = start * frameBytes; i < end * frameBytes; i += 2)
            {
                double sample = (short)(Bytes[i] | Bytes[i + 1] << 8) / 32768.0;
                squared += sample * sample;
            }
            if (Math.Sqrt(squared / ((end - start) * Channels)) < 0.012)
                continue;
            double from = start / (double)SampleRate;
            double to = end / (double)SampleRate;
            if (periods.Count > 0 && from - periods[^1].End < 0.034)
                periods[^1] = (periods[^1].Start, to);
            else
                periods.Add((from, to));
        }
        return periods;
    }
}
