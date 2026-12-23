using System.Text.RegularExpressions;

namespace Yug;

// Work on copied text: "translate this to Gujarati", "make this an email", "summarize the clipboard".
// The review shows the exact text before it goes to OpenAI.
public static class Clip
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const string This = @"(?:this(?:\s+(?:text|message|paragraph))?|(?:the|my)\s+(?:clipboard|copied text)|clipboard|what i(?:['’]ve| have)?(?: just)? copied)";
    const string Yeh = @"(?:isko|ise|yeh|ye|aane|aa|इसको|इसे|यह|ये|આને|આ)";
    static readonly Regex Translate = new($@"^translate\s+{This}\s+(?:in)?to\s+(?<l>\p{{L}}+(?: \p{{L}}+)?)$|^{Yeh}\s+(?<l>[\p{{L}}\p{{M}}]+)\s+(?:me|mein|ma|में|માં)\s+(?:translate|anuvad|अनुवाद|ट्रांसलेट|અનુવાદ|ટ્રાન્સલેટ)(?:\s+\S+){{0,2}}$|^{Yeh}\s+(?<l>[\p{{L}}\p{{M}}]+?)(?:માં)\s+(?:અનુવાદ|ટ્રાન્સલેટ)(?:\s+\S+){{0,2}}$", Opt);
    static readonly (Regex When, string Do)[] Jobs =
    [
        (new($@"^(?:make|turn|write|convert|change|rewrite|put)\s+{This}\s+(?:(?:in)?to\s+|as\s+|in\s+)?(?:an?\s+)?(?:(?:professional|formal|polite|proper)\s+)?e-?mail$|^{Yeh}\s+(?:ka |ko |का |को |નો |ને )?(?:e-?mail|ईमेल|मेल|ઈમેલ|મેલ)\s+(?:bana\S*|बना\S*|બનાવ\S*)(?:\s+\S+)?$", Opt),
            "Turn the text into a clear, polite email in the language of the text. Start with a line “Subject: …”, then the greeting, body and sign-off. Use only facts from the text and leave a [placeholder] for anything missing, such as names."),
        (new($@"^(?:summari[sz]e|sum up|shorten)\s+{This}$|^make\s+{This}\s+short(?:er)?$|^{Yeh}\s+(?:ka |का |નો )?(?:summary|saransh|सारांश|સારાંશ)(?:\s+\S+){{0,2}}$", Opt), "Summarize the text briefly in its own language. Keep names, numbers and dates exact."),
        (new($@"^(?:fix|correct|check|proofread|improve)\s+(?:the\s+)?(?:grammar|spelling|english)(?:\s+(?:of|in)\s+{This})?$|^(?:fix|correct|proofread|improve)\s+{This}$", Opt), "Correct grammar, spelling and awkward wording. Keep the meaning, language and length."),
        (new($@"^(?:make|rewrite)\s+{This}\s+(?:more\s+|sound\s+(?:more\s+)?)?(?<s>polite|formal|professional|friendly|friendlier|simple|simpler|casual)$", Opt), "Rewrite the text so it sounds ${s}. Keep the meaning, facts and language."),
        (new($@"^(?:write|draft|make)\s+(?:a\s+)?reply\s+to\s+{This}$|^reply\s+to\s+(?:the clipboard|the copied text|what i(?:['’]ve| have)? copied)$", Opt), "Write a short, helpful reply to this message in its language. Do not promise anything or invent facts; leave a [placeholder] instead."),
        (new($@"^explain\s+{This}$|^{Yeh}\s+(?:samjhao|samjao|समझाओ|સમજાવો)$", Opt), "Explain the text in simple words."),
    ];
    static readonly Dictionary<string, string> Languages = new(StringComparer.OrdinalIgnoreCase)
    {
        ["हिंदी"] = "Hindi", ["हिन्दी"] = "Hindi", ["गुजराती"] = "Gujarati", ["अंग्रेजी"] = "English", ["अंग्रेज़ी"] = "English", ["इंग्लिश"] = "English",
        ["હિન્દી"] = "Hindi", ["હિંદી"] = "Hindi", ["ગુજરાતી"] = "Gujarati", ["અંગ્રેજી"] = "English", ["ઇંગ્લિશ"] = "English"
    };

    public static Plan? Parse(string text)
    {
        text = text.Trim().TrimEnd('.', '!', '?', '।', ' ');
        if (Translate.Match(text) is { Success: true } t)
        {
            var to = Languages.GetValueOrDefault(t.Groups["l"].Value, t.Groups["l"].Value);
            return new(Job.Clip, $"Translate the text to {char.ToUpperInvariant(to[0]) + to[1..]}. Keep names, numbers and formatting.", "");
        }
        foreach (var (when, act) in Jobs) if (when.Match(text) is { Success: true } m) return new(Job.Clip, act.Replace("${s}", m.Groups["s"].Value), "");
        return null;
    }
    public static Plan WithText(Plan plan, string? copied)
    {
        copied = copied?.Trim() ?? "";
        if (copied.Length == 0) throw new ArgumentException("Copy some text first (Ctrl + C), then ask me again.");
        if (copied.Length > 12000) throw new ArgumentException("That’s too much text. Copy up to 12,000 characters.");
        return plan with { Data = copied, Description = $"Send the copied text below to OpenAI. The answer replaces it on your clipboard.\n\n{plan.Target.Split(". ")[0].TrimEnd('.')}\n\n{copied}" };
    }
}
