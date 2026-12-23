using System.Globalization;
using System.Text.RegularExpressions;

namespace Yug;

// "Focus for an hour", "focus until 5 pm", "stop focus mode", "एक घंटे फोकस मोड चालू करो". While it is on,
// Yug keeps its own pings back. Reminders at their exact time and meeting prep still come through.
public static class Focus
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const string Length = @"(?<d>(?:an?|half an|\d{1,3}|\d{1,2} and a half)\s*(?:hours?|hrs?|minutes?|mins?)(?:\s+and a half)?)";
    static readonly Regex On = new($@"^(?:(?:i need|i want|start|turn on|begin|enter|go into|switch on|set)\s+)?(?:to\s+)?(?:a\s+|my\s+)?(?:{Length}\s+(?:of\s+)?)?focus(?:\s+(?:mode|time|session))?(?:\s+on)?(?:\s+(?:for\s+)?(?:the\s+next\s+)?{Length}|\s+(?:until|till)\s+(?<t>.+))?(?:\s+(?:now|please))?$", Opt);
    static readonly Regex Off = new(@"^(?:stop|end|exit|turn off|switch off|cancel|leave|finish)\s+(?:the\s+|my\s+)?focus(?:ing)?(?:\s+(?:mode|time|session))?$|^focus(?:\s+(?:mode|time|session))?\s+(?:off|over|done)$", Opt);
    static readonly Regex Native = new(@"\bfocus\b|फ़ोकस|फ़ोकस|फोकस|ફોકસ", Opt);
    static readonly Regex NativeOn = new(@"\b(?:karo|kar do|karna|chalu|shuru|lagao|kari do|karvu)\b|करो|कर दो|करना|चालू|शुरू|लगाओ|ચાલુ|શરૂ|કરો|કરી દો|કરવું", Opt);
    static readonly Regex NativeOff = new(@"\b(?:band|bandh|khatam|roko)\b|बंद|खत्म|ख़त्म|रोको|બંધ|ખતમ|પૂરું|રોકો", Opt);
    static readonly Regex Span = new(@"(?<n>\d{1,3}|an?|half an|aadha|adhdho|आधा|आधे|અડધો)?\s*(?<u>hours?|hrs?|ghante|ghanta|kalak|घंटे|घंटा|કલાક|minutes?|mins?|minat|मिनट|મિનિટ)(?<h>\s+and a half)?", Opt);

    public static Plan? Parse(string text, DateTimeOffset now)
    {
        text = Reminders.Digits(text.Trim().TrimEnd('.', '!', '?', '।', ' '));
        if (text.Length > 80 || !Native.IsMatch(text)) return null;
        if (Off.IsMatch(text)) return Stop;
        int minutes;
        if (On.Match(text) is { Success: true } m)
        {
            if (m.Groups["t"].Success)
            {
                var until = Reminders.Parse($"remind me at {Regex.Replace(m.Groups["t"].Value, "^at ", "", Opt)} to focus", now)!;
                minutes = (int)Math.Ceiling((until.At - now).TotalMinutes);
            }
            else minutes = m.Groups["d"].Success ? Minutes(m.Groups["d"].Value) : 60;
        }
        else if (text.Any(c => c > 127) || Regex.IsMatch(text, @"\b(?:karo|kar do|kari do|chalu|shuru|band|bandh|lagao)\b", Opt))
        {
            if (NativeOff.IsMatch(text)) return Stop;
            if (!NativeOn.IsMatch(text)) return null;
            minutes = Span.IsMatch(text) ? Minutes(text) : 60;
        }
        else return null;
        if (minutes is < 1 or > 480) throw new ArgumentException("Choose a focus time between 1 minute and 8 hours.");
        return new(Job.Focus, minutes.ToString(CultureInfo.InvariantCulture), $"Focus until {now.AddMinutes(minutes):h:mm tt}. Yug holds email alerts and early reminder warnings, and tells you about them afterwards. Reminders at their exact time and meeting prep still come through.");
    }
    static Plan Stop => new(Job.EndFocus, "", "End focus mode and show what was held back.");
    static int Minutes(string text)
    {
        var m = Span.Match(text);
        var n = m.Groups["n"].Value.ToLowerInvariant();
        bool hours = m.Groups["u"].Value.ToLowerInvariant()[0] is 'h' or 'g' or 'k' or 'घ' or 'ક';
        double count = n is "half an" or "aadha" or "adhdho" or "आधा" or "आधे" or "અડધો" ? 0.5 : int.TryParse(n, out var v) ? v : 1;
        return (int)((hours ? 60 : 1) * (count + (m.Groups["h"].Success ? 0.5 : 0)));
    }
}
