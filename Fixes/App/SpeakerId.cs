using System.Collections.Concurrent;
using System.IO;

namespace Yug;

// Checks that the enrolled owner is speaking, on this PC, with a free model.
// The profile is a voice fingerprint (numbers), not a recording.
internal sealed class SpeakerId(byte[] saved) : IDisposable
{
    // In tests with recorded voices, full sentences by the same voice scored 0.65 or more and by
    // others 0.51 or less. "Do it" is too short to score that high, so short answers need less.
    const float Match = 0.57f, ShortMatch = 0.42f;
    const int Needed = 24;   // seconds of speech to enroll
    // The profile holds the voice as enrolled and, after it, as learned since. The learned part follows
    // how the owner really sounds from day to day but may never move far from the enrollment.
    const int Size = 192;
    const float Sure = 0.72f, Near = 0.85f;
    readonly float[] enrolled = Floats(saved)[..Math.Min(Size, saved.Length / 4)];
    float[] learned = saved.Length / 4 >= Size * 2 ? Floats(saved)[Size..(Size * 2)] : Floats(saved);
    public event Action<byte[]>? Learned;

    float Alike(float[] print) => Math.Max(Offline.Similarity(enrolled, print), Offline.Similarity(learned, print));

    // Only a full sentence that clearly matches the enrollment itself teaches anything.
    void Learn(float[] print)
    {
        if (print.Length != Size || Offline.Similarity(enrolled, print) < Sure) return;
        float length = MathF.Sqrt(print.Sum(x => x * x)), old = MathF.Sqrt(learned.Sum(x => x * x));
        var next = learned.Select((x, i) => 0.92f * x / old + 0.08f * print[i] / length).ToArray();
        if (Offline.Similarity(enrolled, next) < Near) return;
        learned = next;
        var bytes = new byte[Size * 8];
        Buffer.BlockCopy(enrolled, 0, bytes, 0, Size * 4);
        Buffer.BlockCopy(next, 0, bytes, Size * 4, Size * 4);
        Learned?.Invoke(bytes);
    }
    public int MinSamples => Mic.Rate * 12 / 10;

    static float[] Floats(byte[] b) { var f = new float[b.Length / 4]; Buffer.BlockCopy(b, 0, f, 0, f.Length * 4); return f; }

    // Similarity between this audio and the enrolled owner, 0 to 1.
    public float Score(short[] pcm) => Alike(Offline.Fingerprint(Speech(pcm)));
    public bool IsOwner(short[] pcm)
    {
        var speech = Speech(pcm);
        if (speech.Length < Mic.Rate * 4 / 10) return false;
        var print = Offline.Fingerprint(speech);
        lock (enrolled)
        {
            bool sentence = speech.Length >= Mic.Rate * 3 / 2, match = Alike(print) >= (sentence ? Match : ShortMatch);
            if (match && sentence) Learn(print);
            return match;
        }
    }

    // Cuts the silence around the words, which would blur the fingerprint.
    static short[] Speech(short[] pcm)
    {
        var level = pcm.Chunk(480).Select(f => Math.Sqrt(f.Average(x => (double)x * x))).ToArray();
        if (level.Length == 0) return pcm;
        double limit = Math.Max(150, level.Max() * 0.08);
        int first = Array.FindIndex(level, l => l > limit), last = Array.FindLastIndex(level, l => l > limit);
        return first < 0 ? [] : pcm[Math.Max(0, (first - 2) * 480)..Math.Min(pcm.Length, (last + 3) * 480)];
    }

    // Reads the microphone until there is enough speech, then returns the profile.
    public static async Task<byte[]> Enroll(IProgress<int> progress, CancellationToken token)
    {
        if (!Offline.HasSpeaker) throw new InvalidOperationException("The voice files are missing. Run the Yug update from its original folder again.");
        using var mic = new Mic();
        var chunks = new BlockingCollection<short[]>();
        mic.Samples += chunks.Add;
        mic.Start();
        return await Task.Run(() =>
        {
            var speech = new List<short>();
            var levels = new List<double>();
            var limit = DateTime.UtcNow.AddMinutes(2);
            while (speech.Count < Needed * Mic.Rate)
            {
                token.ThrowIfCancellationRequested();
                if (DateTime.UtcNow > limit) throw new TimeoutException("I couldn’t hear enough speech. Check your microphone and try again in a quieter room.");
                if (!chunks.TryTake(out var chunk, 200, token)) continue;
                double rms = Math.Sqrt(chunk.Average(x => (double)x * x));
                levels.Add(rms);
                double floor = levels.TakeLast(300).Order().ElementAt(Math.Min(levels.Count, 300) / 10);
                if (rms < Math.Max(200, floor * 2)) continue;   // a pause
                speech.AddRange(chunk);
                progress.Report(speech.Count * 100 / (Needed * Mic.Rate));
            }
            return Profile(speech.ToArray());
        }, token);
    }

    // Averages the fingerprint of several parts; they must sound like one person.
    internal static byte[] Profile(short[] speech)
    {
        int size = Mic.Rate * 4;
        var parts = speech.Chunk(size).Where(p => p.Length == size).Select(Offline.Fingerprint).Where(p => p.Length > 0).ToList();
        if (parts.Count < 3) throw new InvalidOperationException("There wasn’t enough clear speech. Try again.");
        var mean = new float[parts[0].Length];
        foreach (var p in parts)
        {
            float length = MathF.Sqrt(p.Sum(x => x * x));
            for (int i = 0; i < mean.Length; i++) mean[i] += p[i] / length / parts.Count;
        }
        if (parts.Any(p => parts.Any(q => Offline.Similarity(p, q) < 0.4f)))
            throw new InvalidOperationException("The recording didn’t sound like one clear voice. Try again in a quiet room with no one else talking.");
        var bytes = new byte[mean.Length * 4];
        Buffer.BlockCopy(mean, 0, bytes, 0, bytes.Length);
        return bytes;
    }

    public void Dispose() { }
}
