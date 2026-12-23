using System.Text.RegularExpressions;

namespace Yug;

public enum Lang { En, Hi, Gu }

// Detects Hindi, Gujarati or English from script and common romanized words,
// and recognizes requests to switch the reply language.
public static class Langs
{
    public static string Code(Lang l) => l switch { Lang.Hi => "hi-IN", Lang.Gu => "gu-IN", _ => "en-IN" };
    public static string Native(Lang l) => l switch { Lang.Hi => "हिन्दी", Lang.Gu => "ગુજરાતી", _ => "English" };
    public static string English(Lang l) => l switch { Lang.Hi => "Hindi", Lang.Gu => "Gujarati", _ => "English" };
    public static string Script(Lang l) => l switch { Lang.Hi => "Devanagari", Lang.Gu => "Gujarati", _ => "Latin" };
    public static Lang? FromCode(string? code) => code?.ToLowerInvariant() switch
    {
        "en" or "en-in" or "en-us" => Lang.En, "hi" or "hi-in" => Lang.Hi, "gu" or "gu-in" => Lang.Gu, _ => null
    };

    static readonly HashSet<string> HiRoman = [
        "kya", "hai", "hain", "mera", "meri", "mere", "mujhe", "karo", "kijiye", "kholo", "dikhao", "batao", "nahi",
        "nahin", "haan", "aap", "aapka", "kaise", "kaun", "kab", "kitna", "chahiye", "bhejo", "likho", "dekho", "aur",
        "abhi", "shuru", "band", "kuch", "hum", "tum", "yeh", "woh", "kal", "aaj", "raha", "rahi", "gaya", "dijiye"
    ];
    static readonly HashSet<string> GuRoman = [
        "chhe", "che", "maru", "mari", "mara", "maro", "mane", "tame", "tamaru", "shu", "kem", "batavo", "batav", "nathi",
        "joie", "joiye", "moklo", "lakho", "juo", "ane", "saru", "kyare", "ketlu", "bandh", "aapo", "karvu", "karvanu",
        "thay", "hatu", "hase", "kaale", "aaje", "kari", "dyo"
    ];

    public static Lang Detect(string text) => Detect(text, out _);

    // Confidence is a rough 0-1 estimate, shown to the user as an estimate only.
    public static Lang Detect(string text, out double confidence)
    {
        int dev = 0, guj = 0, latin = 0;
        foreach (var c in text)
        {
            if (c is >= '\u0900' and <= '\u097F') dev++;
            else if (c is >= '\u0A80' and <= '\u0AFF') guj++;
            else if (char.IsAsciiLetter(c)) latin++;
        }
        int letters = dev + guj + latin;
        if (letters == 0) { confidence = 0; return Lang.En; }
        if (guj > 0 && guj >= dev) { confidence = (double)guj / letters; return Lang.Gu; }
        if (dev > 0) { confidence = (double)dev / letters; return Lang.Hi; }
        var words = Regex.Matches(text.ToLowerInvariant(), "[a-z]+").Select(m => m.Value).ToList();
        int hi = words.Count(HiRoman.Contains), gu = words.Count(GuRoman.Contains);
        int best = Math.Max(hi, gu);
        // A single romanized word in a long English sentence is not enough.
        if (best >= 1 && (double)best / words.Count >= 0.25)
        {
            confidence = Math.Min(0.9, (double)best / words.Count + 0.3);
            return gu > hi ? Lang.Gu : Lang.Hi;
        }
        confidence = 0.8;
        return Lang.En;
    }


    // Yug works in English, Hindi and Gujarati only. A transcript in another script (Hindi speech
    // is sometimes written in Urdu script) needs another try.
    public static bool OtherScript(string text) =>
        text.Any(c => char.IsLetter(c) && c is not (<= '\u024F' or >= '\u0900' and <= '\u097F' or >= '\u0A80' and <= '\u0AFF'));

    static readonly Regex HindiName = new(@"\b(hindi)\b|हिंदी|हिन्दी|હિન્દી|હિંદી", RegexOptions.IgnoreCase);
    static readonly Regex GujaratiName = new(@"\b(gujarati|gujrati)\b|गुजराती|ગુજરાતી", RegexOptions.IgnoreCase);
    static readonly Regex EnglishName = new(@"\b(english|angrezi|angreji)\b|अंग्रेज़ी|अंग्रेजी|इंग्लिश|અંગ્રેજી|ઇંગ્લિશ|ઈંગ્લિશ", RegexOptions.IgnoreCase);
    static readonly Regex SwitchWord = new(
        @"\b(speak|talk|reply|respond|answer|switch|use|change|language|bolo|baat|karo|me|mein|ma|maa|bolje|bolo)\b|में|बोलो|बात|भाषा|जवाब|માં|બોલો|વાત|ભાષા|જવાબ",
        RegexOptions.IgnoreCase);

    // "Reply in Hindi", "गुजराती में बोलो", "ગુજરાતીમાં વાત કરો", "english me baat karo".
    public static Lang? ParseSwitch(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length is 0 or > 7 || !SwitchWord.IsMatch(text)) return null;
        bool hi = HindiName.IsMatch(text), gu = GujaratiName.IsMatch(text), en = EnglishName.IsMatch(text);
        if ((hi ? 1 : 0) + (gu ? 1 : 0) + (en ? 1 : 0) != 1) return null;
        return hi ? Lang.Hi : gu ? Lang.Gu : Lang.En;
    }
}
