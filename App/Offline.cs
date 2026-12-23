using System.IO;
using SherpaOnnx;

namespace Yug;

// Speech that runs entirely on this PC with free models: words in Hindi, Gujarati and English,
// a check of who is speaking, and a voice for Hindi and Gujarati. No account, key or internet.
internal static class Offline
{
    internal static string Dir = "";   // the installed "voice" folder
    static readonly object loading = new();
    static OfflineRecognizer? recognizer;
    static SpeakerEmbeddingExtractor? speakers;
    static OfflineTts? voice;

    static string F(params string[] parts) => Path.Combine([Dir, .. parts]);
    internal static bool HasSpeech => File.Exists(F("speech", "model.int8.onnx")) && File.Exists(F("speech", "tokens.txt"));
    internal static bool HasSpeaker => File.Exists(F("speaker.onnx"));
    internal static bool HasVoice(Lang lang) => lang != Lang.En && File.Exists(F("voice.onnx"));

    static float[] Floats(short[] pcm) => Array.ConvertAll(pcm, s => s / 32768f);
    static int Threads => Math.Clamp(Environment.ProcessorCount / 2, 1, 6);

    // The words in a recorded phrase.
    internal static string Transcribe(short[] pcm)
    {
        if (pcm.Length < 1600) return "";
        OfflineRecognizer r;
        lock (loading)
        {
            if (recognizer == null)
            {
                var c = new OfflineRecognizerConfig();
                c.ModelConfig.Omnilingual.Model = F("speech", "model.int8.onnx");
                c.ModelConfig.Tokens = F("speech", "tokens.txt");
                c.ModelConfig.NumThreads = Threads;
                recognizer = new OfflineRecognizer(c);
            }
            r = recognizer;
        }
        lock (r)
        {
            using var stream = r.CreateStream();
            stream.AcceptWaveform(16000, Floats(pcm));
            r.Decode(stream);
            return stream.Result.Text.Trim();
        }
    }

    // A fingerprint of the voice in this audio; compare two with Similarity.
    internal static float[] Fingerprint(short[] pcm)
    {
        lock (loading)
        {
            speakers ??= new SpeakerEmbeddingExtractor(new SpeakerEmbeddingExtractorConfig { Model = F("speaker.onnx"), NumThreads = 2, Debug = 0, Provider = "cpu" });
            using var stream = speakers.CreateStream();
            stream.AcceptWaveform(16000, Floats(pcm));
            stream.InputFinished();
            return speakers.IsReady(stream) ? speakers.Compute(stream) : [];
        }
    }
    internal static float Similarity(float[] a, float[] b)
    {
        if (a.Length == 0 || a.Length != b.Length) return 0;
        double dot = 0, x = 0, y = 0;
        for (int i = 0; i < a.Length; i++) { dot += a[i] * b[i]; x += a[i] * a[i]; y += b[i] * b[i]; }
        return x == 0 || y == 0 ? 0 : (float)(dot / Math.Sqrt(x * y));
    }

    // Speaks Hindi or Gujarati text: 16-bit samples and their rate. One voice reads both.
    internal static (short[] Pcm, int Rate) Say(string text, Lang lang, int speaker = 0)
    {
        lock (loading)
        {
            if (voice == null)
            {
                var c = new OfflineTtsConfig();
                c.Model.Vits.Model = F("voice.onnx");
                c.Model.Vits.Tokens = F("voice-tokens.txt");
                c.Model.NumThreads = 2;
                voice = new OfflineTts(c);
            }
            var sounds = Phonemes.Of(text, lang).Select(s => s.EnumerateRunes().Select(r => r.Value).ToArray()).ToArray();
            if (sounds.Length == 0) return ([], 22050);
            var audio = voice.GenerateWithConfig("", new OfflineTtsGenerationConfig { Speed = 1f, Sid = speaker, SilenceScale = 0.3f, PhonemeCodepoints = sounds }, null!);
            return (Array.ConvertAll(audio.Samples, f => (short)Math.Clamp(f * 32767f, -32768, 32767)), audio.SampleRate);
        }
    }
}
