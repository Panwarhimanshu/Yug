using System.Text;
using System.Text.RegularExpressions;

namespace Yug;

public sealed record ActionItem(string Task, string Owner, string Due, string Context, string Evidence, bool Verified);
public sealed record Decision(string Text, string Evidence, bool Verified);
public sealed record Minutes(string Summary, IReadOnlyList<Decision> Decisions, IReadOnlyList<ActionItem> Actions,
                             Lang Language, double LanguageConfidence, string Source);

public static class Meetings
{
    public const string Unknown = "Unknown";
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    static readonly Regex ActionCue = new(
        @"\b(?:will|shall|is going to|are going to|needs? to|has to|have to|action item|to do|follow up|take care of|responsible for)\b" +
        @"|करेगा|करेगी|करेंगे|करूँगा|करूंगा|करूँगी|करूंगी|करना है|करनी है|भेजेगा|भेजेगी|भेजेंगे|देखेगा|देखेगी|देखेंगे|ज़िम्मेदारी|जिम्मेदारी" +
        @"|કરશે|કરીશ|કરીશું|કરવાનું છે|કરવાની છે|મોકલશે|જોશે|જવાબદારી", Opt);
    static readonly Regex DecisionCue = new(
        @"\b(?:decided|agreed|we will go with|final decision|approved|finali[sz]ed)\b|तय हुआ|तय किया|फ़ैसला|फैसला|मंज़ूर|मंजूर|નક્કી થયું|નક્કી કર્યું|નિર્ણય|મંજૂર", Opt);
    static readonly Regex DueWords = new(
        @"\b(?:today|tonight|tomorrow|eod|end of (?:the )?(?:day|week|month)|next week|next month|(?:by |on |before )?(?:monday|tuesday|wednesday|thursday|friday|saturday|sunday)|\d{1,2}(?:st|nd|rd|th)? (?:jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)\w*|\d{1,2}/\d{1,2}(?:/\d{2,4})?)\b" +
        @"|(?:आज|कल|परसों|सोमवार|मंगलवार|बुधवार|गुरुवार|शुक्रवार|शनिवार|रविवार|अगले हफ्ते|अगले हफ़्ते|अगले सप्ताह)(?:\s*तक)?" +
        @"|(?:આજે|કાલે|સોમવાર|મંગળવાર|બુધવાર|ગુરુવાર|શુક્રવાર|શનિવાર|રવિવાર|આવતા અઠવાડિયે)(?:\s*સુધીમાં|\s*સુધી)?", Opt);
    // A named person at the start of the sentence, followed by the commitment.
    static readonly Regex EnglishOwner = new(@"^(?<who>[A-Z][a-z]+(?: [A-Z][a-z]+)?)(?:,)? (?:will|shall|is going to|needs to|has to|to)\b");
    static readonly Regex IndianOwner = new(@"^(?<who>[^\s,]+)(?:\s+(?:जी|ji|ભાઈ|બેન|भाई))?\s+");
    static readonly HashSet<string> Pronouns = new(StringComparer.OrdinalIgnoreCase)
    {
        "I", "We", "You", "They", "He", "She", "It", "Someone", "Everyone", "Let's", "This", "That", "The", "Then", "So",
        "मैं", "हम", "आप", "तुम", "वो", "वह", "वे", "यह", "ये", "इसे", "हमें", "मुझे", "कोई",
        "હું", "અમે", "આપણે", "તમે", "તે", "એ", "તેઓ", "આ", "કોઈ", "મને", "અમને"
    };

    public static List<string> Sentences(string transcript) =>
        Regex.Split(transcript, @"(?<=[.!?।])\s+|\r?\n+").Select(s => s.Trim()).Where(s => s.Length > 2).ToList();

    // Rule-based minutes for when AI is unavailable. Conservative on purpose.
    public static Minutes Rules(string transcript)
    {
        var lang = Langs.Detect(transcript, out double confidence);
        var sentences = Sentences(transcript);
        var decisions = sentences.Where(s => DecisionCue.IsMatch(s)).Select(s => new Decision(s, s, true)).ToList();
        var actions = new List<ActionItem>();
        foreach (var s in sentences.Where(s => ActionCue.IsMatch(s) && !DecisionCue.IsMatch(s)))
        {
            string owner = Unknown;
            var en = EnglishOwner.Match(s);
            if (en.Success && !Pronouns.Contains(en.Groups["who"].Value.Split(' ')[0])) owner = en.Groups["who"].Value;
            else if (lang != Lang.En && IndianOwner.Match(s) is { Success: true } m && !Pronouns.Contains(m.Groups["who"].Value) && m.Groups["who"].Value.Length > 1)
                owner = m.Groups["who"].Value;
            var due = DueWords.Match(s);
            actions.Add(new(s, owner, due.Success ? due.Value.Trim() : Unknown, "", s, true));
        }
        string summary = sentences.Count == 0 ? "The transcript is empty."
            : string.Join(" ", sentences.Take(2)) + (sentences.Count > 2 ? " …" : "");
        return new(summary, decisions, actions, lang, confidence, "Rules (no AI). Review carefully.");
    }

    static string Norm(string s) => Regex.Replace(s.ToLowerInvariant(), @"[\s\p{P}]+", " ").Trim();

    // Keeps only what the transcript supports: evidence must be a quote from it, and an owner
    // or due date must appear in that evidence. Anything else becomes Unknown.
    public static Minutes Verify(string transcript, Minutes m)
    {
        var text = Norm(transcript);
        bool Found(string quote) => quote.Trim().Length >= 4 && text.Contains(Norm(quote));
        var actions = m.Actions.Select(a =>
        {
            bool ok = Found(a.Evidence);
            var ev = Norm(a.Evidence);
            string owner = ok && a.Owner.Trim().Length > 0 && a.Owner != Unknown && ev.Contains(Norm(a.Owner)) ? a.Owner.Trim() : Unknown;
            string due = ok && a.Due.Trim().Length > 0 && a.Due != Unknown && ev.Contains(Norm(a.Due)) ? a.Due.Trim() : Unknown;
            return a with { Owner = owner, Due = due, Verified = ok };
        }).Where(a => a.Task.Trim().Length > 0).ToList();
        var decisions = m.Decisions.Select(d => d with { Verified = Found(d.Evidence) }).Where(d => d.Text.Trim().Length > 0).ToList();
        return m with { Actions = actions, Decisions = decisions };
    }

    public static string Render(Minutes m, DateTime when, string title = "Minutes of Meeting")
    {
        static string Cell(string s) => s.Replace("|", "/").Replace("\n", " ").Trim();
        var sb = new StringBuilder();
        sb.AppendLine($"# {title}");
        sb.AppendLine($"Date: {when:dd MMM yyyy, HH:mm}");
        sb.AppendLine($"Language (estimated): {Langs.English(m.Language)} ({m.LanguageConfidence:P0})");
        sb.AppendLine($"Prepared by: {m.Source}");
        sb.AppendLine("Speakers are not identified automatically. Owners and dates appear only when the transcript states them.");
        sb.AppendLine();
        sb.AppendLine("## Summary").AppendLine(m.Summary).AppendLine();
        sb.AppendLine("## Decisions");
        if (m.Decisions.Count == 0) sb.AppendLine("None recorded.");
        foreach (var d in m.Decisions) sb.AppendLine($"- {d.Text}{(d.Verified ? "" : "  (not found in transcript — check)")}");
        sb.AppendLine().AppendLine("## Action items");
        if (m.Actions.Count == 0) sb.AppendLine("None recorded.");
        else
        {
            sb.AppendLine("| # | Task | Owner | Due | Context |").AppendLine("|---|------|-------|-----|---------|");
            int n = 1;
            foreach (var a in m.Actions)
                sb.AppendLine($"| {n++} | {Cell(a.Task)}{(a.Verified ? "" : " (not found in transcript — check)")} | {Cell(a.Owner)} | {Cell(a.Due)} | {Cell(a.Context.Length > 0 ? a.Context : "—")} |");
        }
        return sb.ToString().TrimEnd();
    }
}

// Minimal WAV helpers for 16-bit PCM: header writing and splitting long recordings
// into pieces small enough for a transcription upload.
public static class Wav
{
    public static byte[] Header(int dataBytes, int rate = 16000, short bits = 16, short channels = 1)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int block = channels * bits / 8;
        w.Write("RIFF"u8); w.Write(36 + dataBytes); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write(channels); w.Write(rate); w.Write(rate * block); w.Write((short)block); w.Write(bits);
        w.Write("data"u8); w.Write(dataBytes);
        return ms.ToArray();
    }

    public static byte[] FromPcm(short[] pcm, int rate = 16000)
    {
        var data = new byte[pcm.Length * 2];
        Buffer.BlockCopy(pcm, 0, data, 0, data.Length);
        return [.. Header(data.Length, rate), .. data];
    }

    public static List<byte[]> Split(byte[] wav, int maxSeconds)
    {
        if (wav.Length < 44 || Encoding.ASCII.GetString(wav, 0, 4) != "RIFF" || Encoding.ASCII.GetString(wav, 8, 4) != "WAVE")
            throw new ArgumentException("Not a WAV file.");
        int pos = 12, rate = 0, bytesPerSecond = 0, dataStart = -1, dataLength = 0;
        short bits = 16, channels = 1, block = 2;
        while (pos + 8 <= wav.Length)
        {
            string id = Encoding.ASCII.GetString(wav, pos, 4);
            int size = BitConverter.ToInt32(wav, pos + 4);
            if (id == "fmt ")
            {
                channels = BitConverter.ToInt16(wav, pos + 10); rate = BitConverter.ToInt32(wav, pos + 12);
                bytesPerSecond = BitConverter.ToInt32(wav, pos + 16); block = BitConverter.ToInt16(wav, pos + 20); bits = BitConverter.ToInt16(wav, pos + 22);
            }
            else if (id == "data") { dataStart = pos + 8; dataLength = Math.Min(size, wav.Length - dataStart); break; }
            pos += 8 + size + (size & 1);
        }
        if (dataStart < 0 || bytesPerSecond == 0) throw new ArgumentException("The WAV file has no audio data.");
        int chunk = Math.Max(block, bytesPerSecond * maxSeconds / block * block);
        var parts = new List<byte[]>();
        for (int at = 0; at < dataLength; at += chunk)
        {
            int n = Math.Min(chunk, dataLength - at);
            parts.Add([.. Header(n, rate, bits, channels), .. wav.AsSpan(dataStart + at, n)]);
        }
        return parts;
    }
}
