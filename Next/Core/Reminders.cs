using System.Globalization;
using System.Text.RegularExpressions;

namespace Yug;

public sealed record Reminder(string Id, string Text, DateTimeOffset At, int Told = 0)
{
    // Announced 10 minutes before, 5 minutes before and at the time itself: stages 1, 2 and 3.
    public int Stage(DateTimeOffset now) => At <= now ? 3 : At - now <= TimeSpan.FromMinutes(5) ? 2 : At - now <= TimeSpan.FromMinutes(10) ? 1 : 0;

    // What to say at this stage, in the reminder's own language.
    public string Announce(DateTimeOffset now, Lang lang)
    {
        int minutes = (int)Math.Ceiling((At - now).TotalMinutes);
        return (minutes > 0, lang) switch
        {
            (true, Lang.Hi) => $"{minutes} मिनट में: {Text}",
            (true, Lang.Gu) => $"{minutes} મિનિટમાં: {Text}",
            (true, _) => $"In {minutes} minute{(minutes == 1 ? "" : "s")}: {Text}",
            (_, Lang.Hi) => $"समय हो गया: {Text}",
            (_, Lang.Gu) => $"સમય થઈ ગયો: {Text}",
            _ => $"It’s time: {Text}"
        };
    }
}

// "Remind me to call the vendor after lunch", "मुझे 5 बजे वेंडर को कॉल करना याद दिलाना",
// "મને કાલે સવારે 10 વાગ્યે રિપોર્ટ મોકલવાનું યાદ કરાવજે". The review always shows the exact time.
public static class Reminders
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const string Edge = @"(?=$|[\s,.!?।])";
    static readonly Regex Trigger = new(
        @"(?:\b(?:please\s+)?(?:can you\s+|could you\s+)?(?:remind me|set (?:a )?reminder|yaad (?:dila|kara|karav|apav)\w*)\b(?:\s+(?:dena|do|dejo))?|याद\s+(?:दिला|करा)\S*(?:\s+(?:देना|दो|दीजिए))?|યાદ\s+(?:કરાવ|અપાવ|દેવડાવ)\S*(?:\s+(?:દેજે|દેજો))?)", Opt);
    static readonly Regex Iso = new(@"\b(?:at|on)?\s*(?<d>\d{4}-\d{2}-\d{2})[ T](?<t>\d{1,2}:\d{2})\b", Opt);
    static readonly Regex After = new(@"(?:\b(?:in|after)\s+)?(?<n>\d{1,3}|an?|ek|एक|એક|half an)\s*(?<u>minutes?|mins?|hours?|hrs?|minat|ghante|ghanta|kalak|मिनट|घंटे|घंटा|મિનિટ|કલાક)(?:\s*(?:from now|later|baad|mein|me|pachi|pachhi|बाद|में|પછી|માં))?" + Edge, Opt);
    static readonly Regex Clock = new(@"(?:\b(?:at|by)\s+)?(?<h>\d{1,2})(?::(?<m>\d{2}))?\s*(?:(?<p>a\.?m\.?|p\.?m\.?)|baje|vagye|vage|o'?clock|बजे|વાગ્યે|વાગે)" + Edge + @"|\bat\s+(?<h>\d{1,2})(?::(?<m>\d{2}))?" + Edge, Opt);
    static readonly Regex Tomorrow = new(@"\b(?:tomorrow|kal|kaale|aavtikale)\b|कल" + Edge + "|(?:આવતી)?કાલે" + Edge, Opt);
    static readonly Regex Today = new(@"\b(?:today|aaj|aaje)\b|आज" + Edge + "|આજે" + Edge, Opt);
    static readonly (Regex Word, int Hour)[] Parts =
    [
        (new(@"\b(?:after lunch|lunch ke baad|lunch pachi|lunch pachhi)\b|लंच\s+के\s+बाद|લંચ\s+પછી|જમ્યા\s+પછી", Opt), 14),
        (new(@"\b(?:in the |this )?morning\b|\b(?:subah|savare)\b|सुबह|સવારે", Opt), 9),
        (new(@"\b(?:in the |this )?afternoon\b|\b(?:dopahar|bapore)\b|दोपहर|બપોરે", Opt), 14),
        (new(@"\b(?:in the |this )?evening\b|\b(?:shaam|sham|sanje)\b|शाम|સાંજે", Opt), 18),
        (new(@"\b(?:tonight|at night)\b|\b(?:raat|raate)\b|रात|રાત્રે|રાતે", Opt), 20),
    ];
    static readonly Regex Lead = new(@"^(?:(?:to|that|about|ko|ki|ke|mujhe|mane|मुझे|को|कि|के लिए|का|મને|કે|માટે|નું)[\s,]+)+", Opt);
    static readonly Regex Tail = new(@"(?:[\s,]+(?:to|at|on|ko|ki|ke liye|mate|को|के लिए|के|का|માટે|નું|મને|मुझे|please))+$", Opt);

    // Speech recognition writes hours and minutes as words: "five pm", "पाँच बजे", "પાંચ વાગ્યે".
    static readonly Dictionary<string, int> Numbers = new(StringComparer.OrdinalIgnoreCase);
    static readonly Regex Spoken;
    static Reminders()
    {
        void Add(int first, string words) { foreach (var group in words.Split(' ')) { foreach (var w in group.Split('/')) Numbers[w] = first; first++; } }
        Add(1, "one two/tu three four/fo five/fv/faiv six seven eight/ate nine ten eleven twelve");
        Add(1, "ek do teen char paanch/panch chhe/che saat/sat aath/ath nau das gyarah barah");
        Add(1, "एक दो तीन चार पाँच/पांच/पाच छह/छः/छे सात आठ नौ दस ग्यारह बारह");
        Add(1, "એક બે ત્રણ ચાર પાંચ/પાચ છ સાત આઠ નવ દસ અગિયાર/અગ્યાર બાર");
        Add(15, "fifteen/pandrah/पंद्रह/પંદર"); Add(20, "twenty/bees/बीस/વીસ"); Add(30, "thirty/tees/तीस/ત્રીસ");
        foreach (var (w, n) in new[] { ("twenty five", 25), ("forty", 40), ("forty five", 45), ("fifty", 50), ("sixty", 60), ("ninety", 90), ("chalis", 40), ("chaalis", 40), ("paintalis", 45), ("चालीस", 40), ("पैंतालीस", 45), ("ચાલીસ", 40), ("પિસ્તાલીસ", 45) }) Numbers[w] = n;
        Spoken = new(@"(?<=^|\s)(?<n>" + string.Join('|', Numbers.Keys.OrderByDescending(k => k.Length).Select(Regex.Escape)) +
            @")(?=\s*(?:a\.?m\b|p\.?m\b|o'?clock|baje|vagye|vage|minutes?\b|mins?\b|minat|hours?\b|hrs?\b|days?\b|ghante|ghanta|din\b|kalak|बजे|વાગ્યે|વાગે|मिनट|घंटे|घंटा|दिन|મિનિટ|કલાક|દિવસ))", Opt);
    }
    // "Two hours" -> "2 hours".
    internal static string Digits(string text) => Spoken.Replace(text, m => Numbers[Regex.Replace(m.Groups["n"].Value, @"\s+", " ")].ToString(CultureInfo.InvariantCulture));

    public static bool Mentions(string text) => Trigger.IsMatch(text);

    public static Reminder? Parse(string text, DateTimeOffset now)
    {
        if (!Trigger.IsMatch(text)) return null;
        text = Digits(text);
        var rest = " " + Trigger.Replace(text, " ", 1) + " ";
        DateTime? at = null;
        Match Take(Regex r) { var m = r.Match(rest); if (m.Success) rest = rest.Remove(m.Index, m.Length).Insert(m.Index, " "); return m; }

        if (Take(Iso) is { Success: true } iso)
        {
            if (!DateTime.TryParseExact(iso.Groups["d"].Value + " " + iso.Groups["t"].Value, "yyyy-MM-dd H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact)) throw NoTime();
            at = exact;
        }
        else if (Take(After) is { Success: true } after)
        {
            var unit = after.Groups["u"].Value.ToLowerInvariant();
            bool hours = unit[0] is 'h' or 'g' or 'k' or 'घ' or 'ક';
            var n = after.Groups["n"].Value.ToLowerInvariant();
            double count = n == "half an" ? 0.5 : int.TryParse(n, out var number) ? number : 1;
            at = now.DateTime + (hours ? TimeSpan.FromHours(count) : TimeSpan.FromMinutes(count));
        }
        else
        {
            bool tomorrow = Take(Tomorrow).Success, today = Take(Today).Success;
            int? part = null;
            foreach (var (word, hour) in Parts) if (Take(word).Success) { part = hour; break; }
            var clock = Take(Clock);
            var day = now.Date.AddDays(tomorrow ? 1 : 0);
            if (clock.Success)
            {
                int h = int.Parse(clock.Groups["h"].Value, CultureInfo.InvariantCulture), m = clock.Groups["m"].Success ? int.Parse(clock.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
                if (h > 23 || m > 59) throw NoTime();
                var half = clock.Groups["p"].Value.ToLowerInvariant();
                if (half.StartsWith('p')) h = h < 12 ? h + 12 : h;
                else if (half.StartsWith('a')) h = h == 12 ? 0 : h;
                else if (part is int p && h < 12) h = p >= 14 && !(p == 14 && h is 10 or 11) ? h + 12 : h;
                else if (part == null && h is > 0 and < 12)
                {
                    // "At 5" means the next 5 o'clock; tomorrow without more detail means working hours.
                    if (tomorrow ? h < 8 : day.AddHours(h).AddMinutes(m) <= now.DateTime) h += 12;
                }
                at = day.AddHours(h).AddMinutes(m);
            }
            else if (part is int hour) at = day.AddHours(hour);
            else if (tomorrow) at = day.AddHours(9);
            if (at <= now.DateTime && !today && !tomorrow) at = at.Value.AddDays(1);
        }
        if (at is not DateTime when) throw NoTime();
        if (when <= now.DateTime) throw new ArgumentException("That time has already passed. Say a later time.");
        if (when > now.DateTime.AddYears(1)) throw new ArgumentException("Choose a time within one year.");
        rest = Regex.Replace(rest, @"\s+", " ").Trim(' ', ',', '.', '!', '?', '।', ':');
        rest = Tail.Replace(Lead.Replace(rest, ""), "").Trim();
        if (rest.Length is 0 or > 500) throw new ArgumentException("What should I remind you about?");
        var made = new Reminder(Guid.NewGuid().ToString("N"), rest, new DateTimeOffset(when, TimeZoneInfo.Local.GetUtcOffset(when)));
        return made with { Told = made.Stage(now) };   // "in 5 minutes" shouldn't be announced straight away
    }
    static ArgumentException NoTime() => new("When should I remind you? For example: “remind me at 4 pm to call the vendor”.");
}
