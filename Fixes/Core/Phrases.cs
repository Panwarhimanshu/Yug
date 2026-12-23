using System.Text.RegularExpressions;

namespace Yug;

// Turns common Hindi, Gujarati and romanized (Hinglish) PC commands into the
// English commands the planner already understands and validates.
// Hindi and Gujarati put the verb last: "कैलकुलेटर खोलो", "calculator kholo".
public static class Phrases
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline;

    static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["कैलकुलेटर"] = "Calculator", ["कैलक्युलेटर"] = "Calculator", ["કેલ્ક્યુલેટર"] = "Calculator", ["કેલક્યુલેટર"] = "Calculator",
        ["नोटपैड"] = "Notepad", ["નોટપેડ"] = "Notepad",
        ["डाउनलोड"] = "Downloads", ["डाउनलोड्स"] = "Downloads", ["ડાઉનલોડ"] = "Downloads", ["ડાઉનલોડ્સ"] = "Downloads", ["download"] = "Downloads",
        ["डॉक्यूमेंट्स"] = "Documents", ["डॉक्युमेंट्स"] = "Documents", ["ડોક્યુમેન્ટ્સ"] = "Documents", ["document"] = "Documents",
        ["डेस्कटॉप"] = "Desktop", ["ડેસ્કટોપ"] = "Desktop", ["पिक्चर्स"] = "Pictures", ["फ़ोटो"] = "Pictures", ["फोटो"] = "Pictures",
        ["ફોટા"] = "Pictures", ["ફોટો"] = "Pictures", ["photos"] = "Pictures",
        ["सेटिंग्स"] = "Settings", ["सेटिंग"] = "Settings", ["સેટિંગ્સ"] = "Settings", ["સેટિંગ"] = "Settings", ["setting"] = "Settings",
        ["क्रोम"] = "Chrome", ["ક્રોમ"] = "Chrome", ["एज"] = "Edge", ["યુટ્યુબ"] = "YouTube", ["यूट्यूब"] = "YouTube", ["यूट्यूब"] = "YouTube",
        ["जीमेल"] = "Gmail", ["જીમેલ"] = "Gmail", ["ब्लूटूथ"] = "Bluetooth", ["બ્લૂટૂથ"] = "Bluetooth", ["વાઇફાઇ"] = "Wi-Fi", ["वाईफाई"] = "Wi-Fi",
        ["पेंट"] = "Paint", ["પેઇન્ટ"] = "Paint", ["टास्क मैनेजर"] = "Task Manager", ["ટાસ્ક મેનેજર"] = "Task Manager",
        ["कैमरा"] = "Camera", ["કેમેરા"] = "Camera", ["घड़ी"] = "Clock", ["ઘડિયાળ"] = "Clock", ["नोट्स"] = "Notes", ["નોટ્સ"] = "Notes",
        ["कंट्रोल पैनल"] = "Control Panel", ["કંટ્રોલ પેનલ"] = "Control Panel", ["वर्ड"] = "Word", ["એક્સેલ"] = "Excel", ["एक्सेल"] = "Excel"
    };

    static readonly Regex Filler = new(@"^(?:(?:please|plz|zara|jara|kripya|yug|ज़रा|जरा|कृपया|युग|જરા|કૃપા કરીને|યુગ)[,\s]+)+", Opt);
    static readonly Regex Owner = new(@"^(?:mera|meri|mere|maru|mari|maro|my|मेरा|मेरी|मेरे|મારું|મારી|મારો|મારા)\s+", Opt);
    static readonly Regex Trailer = new(@"\s+(?:folder|app|फ़ोल्डर|फोल्डर|ऐप|ફોલ્ડર|એપ)$", Opt);
    static readonly Regex Object = new(@"\s+(?:ko|को|ne|ને)$", Opt);

    // Polite questions become plain requests: "क्या आप कैलकुलेटर खोल सकते हैं" -> "कैलकुलेटर खोलो",
    // "તું કેલ્ક્યુલેટર ખોલી શકે છે" -> "કેલ્ક્યુલેટર ખોલો".
    static readonly Regex You = new(@"^(?:(?:kya|shu|क्या|શું)\s+)?(?:aap|tum|tu|tame|आप|तुम|तू|તમે|તું|તુ)\s+", Opt);
    static readonly Regex Can = new(
        @"\s(?<v>khol|kar|dikha|bata|dhund|khoj|bana|खोल|कर|दिखा|बता|ढूंढ|ढूँढ|खोज|बना)\s+(?:sakte|sakta|sakti|सकते|सकता|सकती)(?:\s+(?:hain|hai|ho|हैं|है|हो))?$" +
        @"|\s(?<v>kholi|kari|batavi|shodhi|banavi|ખોલી|કરી|બતાવી|શોધી|બનાવી)\s+(?:shake|shako|shaksho|શકે|શકો|શકશો|શકીશ)(?:\s+(?:chhe|che|chho|cho|છે|છો))?$", Opt);
    static string Do(string verb) => verb.ToLowerInvariant() switch
    {
        "dikha" => "dikhao", "bata" => "batao", "bana" => "banao", "दिखा" => "दिखाओ", "बता" => "बताओ", "बना" => "बनाओ",
        "kholi" => "kholo", "kari" => "karo", "batavi" => "batavo", "shodhi" => "shodho", "banavi" => "banavo",
        "ખોલી" => "ખોલો", "કરી" => "કરો", "બતાવી" => "બતાવો", "શોધી" => "શોધો", "બનાવી" => "બનાવો",
        var v => v + (v[0] < 128 ? "o" : "ो")
    };

    static readonly (Regex Pattern, string English)[] Rules =
    [
        // Notes keep the original words: "नोट लो: दूध लाना", "दूध लाना नोट करो".
        (new(@"^(?:note lo|note karo|note kar lo|नोट लो|नोट करो|नोट कर लो|लिख लो|नोंध लो|નોંધ લો|નોંધ કરો|નોટ લો|નોટ કરો)\s*[:,-]?\s+(?<x>.+)$", Opt), "Take a note ${x}"),
        (new(@"^(?<x>.+?)\s+(?:note karo|note kar lo|नोट करो|नोट कर लो|लिख लो|નોંધ કરો|નોંધી લો|નોટ કરો|લખી લો)$", Opt), "Take a note ${x}"),
        (new(@"^(?<x>.+?)\s+(?:naam ka|naam nu|नाम का|નામનું|નામનો)\s+(?:folder|फ़ोल्डर|फोल्डर|ફોલ્ડર)\s+(?:banao|bana do|banavo|बनाओ|बना दो|બનાવો|બનાવી દો)$", Opt), "Create folder ${x}"),
        (new(@"^(?:folder|फ़ोल्डर|फोल्डर|ફોલ્ડર)\s+(?:banao|bana do|banavo|बनाओ|बना दो|બનાવો)\s*[:,-]?\s+(?<x>.+)$", Opt), "Create folder ${x}"),
        (new(@"^(?<x>.+?)\s+(?:file|files|फ़ाइल|फाइल|ફાઇલ|ફાઈલ)\s+(?:dhundo|dhoondo|khojo|shodho|ढूंढो|ढूँढो|खोजो|શોધો|શોધી આપો)$", Opt), "Find file ${x}"),
        (new(@"^(?<x>.+?)\s+(?:google karo|search karo|google par dhundo|गूगल करो|सर्च करो|गूगल पर खोजो|ગૂગલ કરો|સર્ચ કરો|ગૂગલ પર શોધો)$", Opt), "Search the web for ${x}"),
        (new(@"^(?:(?:pc|computer|system|पीसी|कंप्यूटर|सिस्टम|પીસી|કમ્પ્યુટર|સિસ્ટમ)\s+)?(?:lock karo|lock kar do|लॉक करो|लॉक कर दो|લૉક કરો|લોક કરો|લૉક કરી દો)$", Opt), "Lock my PC"),
        (new(@"^(?<x>.+?)\s+(?:kholo|khol do|kholiye|kholo na|chalu karo|start karo|खोलो|खोल दो|खोलिए|खोलें|चालू करो|ખોલો|ખોલી દો|ખોલ|ચાલુ કરો)$", Opt), "open ${x}"),
    ];

    static readonly Regex Status = new(@"status|स्टेटस|स्थिति|સ્ટેટસ|સ્થિતિ|disk space|डिस्क", Opt);
    static readonly Regex StatusOf = new(@"^(?:(?:pc|computer|system|पीसी|कंप्यूटर|सिस्टम|પીસી|કમ્પ્યુટર|સિસ્ટમ)\s*(?:ka|ki|nu|का|की|નું|ની)?\s*)?(?:status|स्टेटस|स्थिति|સ્ટેટસ|સ્થિતિ)\s*(?:dikhao|batao|batavo|check karo|दिखाओ|बताओ|चेक करो|બતાવો|જુઓ|ચેક કરો)?$", Opt);

    public static string? ToCommand(string text)
    {
        string input = Filler.Replace(text.Trim().TrimEnd('।', '.', '?', '!', '|').Trim(), "").Trim();
        input = Can.Replace(You.Replace(input, ""), m => " " + Do(m.Groups["v"].Value));
        if (input.Length == 0) return null;
        if (Status.IsMatch(input) && StatusOf.IsMatch(input)) return "Check PC status";
        foreach (var (pattern, english) in Rules)
        {
            var m = pattern.Match(input);
            if (!m.Success) continue;
            if (!english.StartsWith("open ")) return m.Result(english);
            var target = Object.Replace(Owner.Replace(m.Groups["x"].Value.Trim(), ""), "");
            target = Names.TryGetValue(target, out var known) ? known : Trailer.Replace(target, "");
            return "open " + (Names.TryGetValue(target, out known) ? known : target);
        }
        return null;
    }
}
