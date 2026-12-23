using System.Text;

namespace Yug;

// Turns Hindi and Gujarati text into the sounds the offline voice reads. The two scripts
// share one layout, so Gujarati letters are first mapped onto their Devanagari twins.
public static class Phonemes
{
    static readonly Dictionary<char, string> Consonants = new()
    {
        ['क'] = "k", ['ख'] = "kʰ", ['ग'] = "ɡ", ['घ'] = "ɡʰ", ['ङ'] = "ŋ", ['च'] = "c", ['छ'] = "cʰ", ['ज'] = "ɟ", ['झ'] = "ɟʰ", ['ञ'] = "ɲ",
        ['ट'] = "ʈ", ['ठ'] = "ʈʰ", ['ड'] = "ɖ", ['ढ'] = "ɖʰ", ['ण'] = "ɳ", ['त'] = "t", ['थ'] = "tʰ", ['द'] = "d", ['ध'] = "dʰ", ['न'] = "n",
        ['प'] = "p", ['फ'] = "pʰ", ['ब'] = "b", ['भ'] = "bʰ", ['म'] = "m", ['य'] = "j", ['र'] = "ɾ", ['ल'] = "l", ['ळ'] = "l", ['व'] = "ʋ",
        ['श'] = "ʃ", ['ष'] = "ʂ", ['स'] = "s", ['ह'] = "h"
    };
    static readonly Dictionary<char, string> Signs = new()
    {
        ['ा'] = "aː", ['ि'] = "ɪ", ['ी'] = "iː", ['ु'] = "ʊ", ['ू'] = "uː", ['ृ'] = "ɾʊ", ['े'] = "eː", ['ै'] = "ɛː", ['ो'] = "oː", ['ौ'] = "ɔː", ['ॅ'] = "ɛ", ['ॉ'] = "ɔ"
    };
    static readonly Dictionary<char, string> Vowels = new()
    {
        ['अ'] = "ə", ['आ'] = "aː", ['इ'] = "ɪ", ['ई'] = "iː", ['उ'] = "ʊ", ['ऊ'] = "uː", ['ऋ'] = "ɾʊ", ['ए'] = "eː", ['ऐ'] = "ɛː", ['ओ'] = "oː", ['औ'] = "ɔː", ['ऍ'] = "ɛ", ['ऑ'] = "ɔ"
    };
    static readonly string[] Hindi = ["शून्य", "एक", "दो", "तीन", "चार", "पाँच", "छह", "सात", "आठ", "नौ", "दस", "ग्यारह", "बारह", "तेरह", "चौदह", "पंद्रह", "सोलह", "सत्रह", "अठारह", "उन्नीस", "बीस"];
    static readonly string[] Gujarati = ["શૂન્ય", "એક", "બે", "ત્રણ", "ચાર", "પાંચ", "છ", "સાત", "આઠ", "નવ", "દસ", "અગિયાર", "બાર", "તેર", "ચૌદ", "પંદર", "સોળ", "સત્તર", "અઢાર", "ઓગણીસ", "વીસ"];
    // English words in the text are read letter by letter group, roughly as they sound.
    static readonly (string Latin, string Letters)[] English =
    [
        ("tion", "शन"), ("sh", "श"), ("ch", "च"), ("th", "थ"), ("ph", "फ"), ("ck", "क"), ("ee", "ी"), ("ea", "ी"), ("oo", "ू"), ("ai", "े"), ("ay", "े"), ("ou", "ाउ"),
        ("a", "ा"), ("b", "ब"), ("c", "क"), ("d", "ड"), ("e", "े"), ("f", "फ"), ("g", "ग"), ("h", "ह"), ("i", "ि"), ("j", "ज"), ("k", "क"), ("l", "ल"), ("m", "म"), ("n", "न"),
        ("o", "ो"), ("p", "प"), ("q", "क"), ("r", "र"), ("s", "स"), ("t", "ट"), ("u", "ु"), ("v", "व"), ("w", "व"), ("x", "क्स"), ("y", "ी"), ("z", "ज")
    ];

    // One string of sounds per sentence.
    public static IReadOnlyList<string> Of(string text, Lang lang)
    {
        var sentences = new List<string>();
        var now = new StringBuilder();
        void End() { var s = now.ToString().Trim(); if (s.Any(char.IsLetter)) sentences.Add(s + "."); now.Clear(); }
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text.Normalize(NormalizationForm.FormC), @"\d+|[A-Za-z]+|[\u0900-\u0963\u0a80-\u0ae3\u200c\u200d]+|[.!?।\n]|[,;:–—]"))
        {
            var t = m.Value;
            if (t[0] is '.' or '!' or '?' or '।' or '\n') { End(); continue; }
            if (t[0] is ',' or ';' or ':' or '–' or '—') { if (now.Length > 0) now.Append(','); continue; }
            IEnumerable<string> words = char.IsAsciiDigit(t[0]) ? Number(t, lang) : char.IsAsciiLetter(t[0]) ? [Latin(t)] : [t];
            foreach (var w in words) now.Append(' ').Append(Word(w));
            if (now.Length > 260) End();
        }
        End();
        return sentences;
    }

    // Hindi or Gujarati words inside an English sentence, spelled so an English voice can read them:
    // "In 5 minutes: राहुल को कॉल" -> "In 5 minutes: rahul ko kol".
    static readonly (string Sound, string Letters)[] Spelled =
    [
        ("cʰ", "chh"), ("aː", "a"), ("iː", "ee"), ("uː", "oo"), ("eː", "e"), ("ɛː", "ai"), ("oː", "o"), ("ɔː", "au"), ("ʰ", "h"), ("ɡ", "g"), ("ŋ", "n"), ("c", "ch"), ("ɟ", "j"),
        ("ɲ", "n"), ("ʈ", "t"), ("ɖ", "d"), ("ɳ", "n"), ("j", "y"), ("ɾ", "r"), ("ʋ", "v"), ("ʃ", "sh"), ("ʂ", "sh"), ("ə", "a"), ("ɪ", "i"), ("ʊ", "u"), ("ɛ", "e"), ("ɔ", "o"), ("ˈ", ""), ("ˌ", "")
    ];
    public static string Roman(string text)
    {
        text = System.Text.RegularExpressions.Regex.Replace(text.Normalize(NormalizationForm.FormC), @"[\u0900-\u0963\u0a80-\u0ae3\u200c\u200d]+", m =>
        {
            var word = Word(m.Value);
            var sb = new StringBuilder();
            for (int i = 0; i < word.Length;)
            {
                var hit = Spelled.FirstOrDefault(p => string.CompareOrdinal(word, i, p.Sound, 0, p.Sound.Length) == 0);
                sb.Append(hit.Sound == null ? word[i].ToString() : hit.Letters);
                i += hit.Sound?.Length ?? 1;
            }
            return sb.ToString();
        });
        return string.Concat(text.Select(c => c switch { '।' => '.', >= '\u0966' and <= '\u096F' => (char)(c - 0x0966 + '0'), >= '\u0AE6' and <= '\u0AEF' => (char)(c - 0x0AE6 + '0'), _ => c }));
    }

    static IEnumerable<string> Number(string digits, Lang lang)
    {
        var names = lang == Lang.Gu ? Gujarati : Hindi;
        return digits.Length <= 2 && int.Parse(digits) is <= 20 and var n ? [names[n]] : digits.Select(d => names[d - '0']);
    }
    static string Latin(string word)
    {
        var sb = new StringBuilder();
        word = word.ToLowerInvariant();
        for (int i = 0; i < word.Length;)
        {
            var (latin, letters) = English.First(p => string.CompareOrdinal(word, i, p.Latin, 0, p.Latin.Length) == 0);
            i += latin.Length;
            if (latin == "e" && i == word.Length && word.Length > 2) break;   // silent, as in "note"
            // A vowel at the start of a word or after another vowel is a full letter, not a sign.
            if (Signs.ContainsKey(letters[0]) && (sb.Length == 0 || !Consonants.ContainsKey(sb[^1]))) letters = "अआइईउऊऋएऐओऔ"[Math.Max(0, "\0ािीुूृेैोौ".IndexOf(letters[0]))] + letters[1..];
            else if (Consonants.ContainsKey(letters[0]) && sb.Length > 0 && Consonants.ContainsKey(sb[^1])) sb.Append('्');
            sb.Append(letters);
        }
        return sb.ToString();
    }

    static string Word(string word)
    {
        // Each unit is a consonant (or nothing) with its vowel; "ə" marks the unwritten one.
        var units = new List<(string C, string V, bool Written, bool Nasal)>();
        bool joined = false;
        foreach (var raw in word)
        {
            var c = raw is >= '\u0a80' and <= '\u0aff' ? (char)(raw - 0x180) : raw;
            if (Consonants.TryGetValue(c, out var sound)) { units.Add((sound, "ə", false, false)); joined = false; }
            else if (Vowels.TryGetValue(c, out var vowel)) { units.Add(("", vowel, true, false)); joined = false; }
            else if (units.Count == 0) continue;
            else if (Signs.TryGetValue(c, out var sign)) units[^1] = units[^1] with { V = sign, Written = true };
            else if (c == '्') { units[^1] = units[^1] with { V = "", Written = true }; joined = true; }
            else if (c is 'ं' or 'ँ') units[^1] = units[^1] with { Nasal = true };
            else if (c == '़' && units[^1].C is "ɖ" or "ɖʰ") units[^1] = units[^1] with { C = "ɾ" };
            else if (c == '़' && units[^1].C == "ɟ") units[^1] = units[^1] with { C = "z" };
        }
        _ = joined;
        // The unwritten vowel is silent at the end of a word and between open syllables.
        for (int i = units.Count - 1; i > 0; i--)
        {
            var u = units[i];
            if (u.Written || u.V != "ə" || u.C == "" || u.Nasal) continue;
            bool cluster = units[i - 1].V == "";
            if (i == units.Count - 1) { if (!cluster || u.C is not ("j" or "ɾ" or "l" or "ʋ")) units[i] = u with { V = "" }; }
            else if (!cluster && units[i + 1].V != "" && units[i + 1].C != "") units[i] = u with { V = "" };
        }
        var sb = new StringBuilder("ˈ");
        for (int i = 0; i < units.Count; i++)
        {
            var u = units[i];
            sb.Append(u.C).Append(u.V);
            if (!u.Nasal) continue;
            var next = i + 1 < units.Count ? units[i + 1].C : "";
            sb.Append(next == "" ? "n" : next[0] switch { 'k' or 'ɡ' => "ŋ", 'c' or 'ɟ' => "ɲ", 'ʈ' or 'ɖ' => "ɳ", 'p' or 'b' or 'm' => "m", _ => "n" });
        }
        return sb.ToString();
    }
}
