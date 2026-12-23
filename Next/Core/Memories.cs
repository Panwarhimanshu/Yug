using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Yug;

// One thing the user asked Yug to remember, in their own words.
public sealed record Memory(string Id, string Text, DateTimeOffset At);

// "Remember that Rahul is the vendor lead", "what do you know about Rahul?", "forget about Rahul",
// also in Hindi and Gujarati. Only the user's own requests add memories, never emails, files or AI output.
public static class Memories
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline;
    public const int Most = 500;
    static readonly Regex Save = new(
        @"^(?:please\s+)?(?:remember|keep in mind|don['’]?t forget|do not forget)(?:\s+this)?(?:\s+that\b|\s*[:,])?\s+(?<x>.+)$|" +
        @"^(?:(?:yeh|ye|yah|यह|ये|આ)\s+)?(?:yaad\s+rakh\w*|याद\s+(?:रखो|रखना|रखिए|रखिएगा|रख\s+लो|रखें)|યાદ\s+રાખ\S*)(?:\s+(?:ki|ke|कि|કે))?[\s,:]+(?<x>.+)$|" +
        @"^(?<x>.+?)[\s,।]+(?:(?:yeh|ye|yah|यह|ये|આ|એ)\s+)?(?:yaad\s+rakh\w*|याद\s+(?:रखो|रखना|रखिए|रखिएगा|रख\s+लो|रखें)|યાદ\s+રાખ\S*)$", Opt);
    static readonly Regex All = new(@"^(?:show|list|tell me|what is|what are)?\s*(?:me\s+)?(?:everything you (?:remember|know)(?: about me)?|(?:all )?(?:my|your) memor(?:y|ies)|what (?:do )?you (?:remember|know)(?: about me)?|what do you (?:remember|know)(?: about me)?)$|" +
        @"^(?:tumhe|aapko|tane|तुम्हें|आपको|તને|તમને)\s+(?:kya|shu|क्या|શું)(?:\s+(?:kya|shu|क्या|શું))?\s+(?:yaad|याद|યાદ)\s+(?:hai|chhe|है|છે)$", Opt);
    static readonly Regex Ask = new(@"^(?:what (?:do|did) you (?:know|remember)|what (?:did|have) i (?:tell|told|say|said)(?: to)?(?: you)?|do you (?:remember|know)(?: anything)?)(?:\s+(?:about|regarding))?\s+(?<x>.+)$", Opt);
    // These may also be general questions, so they only count when something saved matches.
    static readonly Regex Maybe = new(@"^(?:who(?:\s+is|['’]s)|tell me about|what about)\s+(?<x>.+)$|" +
        @"^(?<x>.+?)\s+(?:kaun hai|kon chhe|कौन (?:है|हैं)|કોણ (?:છે|છો))$|" +
        @"^(?<x>.+?)\s+(?:ke ba+re me(?:in)?|vishe|के बारे में|વિશે)(?:\s+.+)?$", Opt);
    static readonly Regex Drop = new(@"^(?:please\s+)?forget(?:\s+(?:about|that|what i (?:told|said)(?: you)? about))?\s+(?<x>.+)$|" +
        @"^(?<x>.+?)\s+(?:ko\s+|ke ba+re me(?:in)?\s+|vishe\s+|को\s+|के बारे में\s+|વિશે\s+|ને\s+)?(?:bhool ja\w*|bhuli ja\w*|भूल\s+जा\S*|ભૂલી\s+જા\S*)$", Opt);
    static readonly Regex Secret = new(@"\b(?:password|passcode|passwd|pin(?: code| number)?|otp|cvv|(?:credit|debit|atm) card|card number|private key|api key|aadhaa?r|bank account)\b|पासवर्ड|पिन|ओटीपी|आधार\s+(?:कार्ड|नंबर)|પાસવર્ડ|પિન|ઓટીપી|આધાર\s+(?:કાર્ડ|નંબર)", Opt);

    static string End(string s) => s.Trim().TrimEnd('.', '?', '!', '।', ' ');

    public static Plan? Parse(string text)
    {
        text = End(text);
        if (All.IsMatch(text)) return Recalling("");
        if (Ask.Match(text) is { Success: true } ask) return Recalling(ask.Groups["x"].Value);
        if (Drop.Match(text) is { Success: true } drop)
        {
            var what = End(drop.Groups["x"].Value);
            if (Regex.IsMatch(what, @"^(?:about )?(?:it|that|this|इसे|यह|આ|એ|isko|yeh)$", Opt)) return null;   // "forget it" just means never mind
            return new(Job.Forget, Regex.IsMatch(what, @"^(?:everything|all)(?: (?:you (?:know|remember)|memories|my memories|about me))*$", Opt) ? "" : what, "");
        }
        if (Save.Match(text) is not { Success: true } save) return null;
        var fact = End(save.Groups["x"].Value);
        // "Remember to call Rahul at 5" is a reminder; without a time it asks for one.
        if (Regex.Match(text, @"^(?:please\s+)?(?:remember|don['’]?t forget|do not forget) to\s+(?<x>.+)$", Opt) is { Success: true } todo) return Planner.Reminding("remind me to " + todo.Groups["x"].Value);
        if (Secret.IsMatch(fact)) throw new ArgumentException("I don’t keep passwords, PINs, codes, card, bank or ID numbers. Use a password manager for those.");
        if (fact.Length is < 3 or > 500) throw new ArgumentException("Tell me one thing to remember, up to 500 characters.");
        return new(Job.Remember, fact, fact + "\n\nSaved encrypted on this PC. Say “forget” and the name or topic to delete it.");
    }
    static Plan Recalling(string about) => new(Job.Recall, End(about), about.Length > 0 ? "Show what you told Yug about " + End(about) + "." : "Show everything you asked Yug to remember.");

    // A question that may be about something saved: "who is Rahul?", "when is the Falcon deadline?".
    public static Plan? Answer(string question, IReadOnlyList<Memory> all)
    {
        var m = Maybe.Match(End(question));
        var about = m.Success ? End(m.Groups["x"].Value) : question;
        var words = Keys(about);
        if (words.Count == 0) return null;
        // Every name or topic in "who is ..." has to match; for other questions more than half of the words.
        var best = all.Select(x => Score(x, words)).DefaultIfEmpty(0).Max();
        return m.Success ? best == words.Count ? Recalling(about) : null : best * 2 > words.Count && Asks.IsMatch(question) ? Recalling(about) : null;
    }
    static readonly Regex Asks = new(@"\?\s*$|^(?:who|what|when|where|which|how|is|are|does|do|did|tell|kaun|kya|kab|kahan|kon|shu|kyare|kya\w*)\b|कौन|क्या|कब|कहाँ|कहां|कितन|કોણ|શું|ક્યારે|ક્યાં|કેટલ", Opt);

    static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "a","an","the","is","are","was","were","be","am","do","does","did","has","have","had","i","me","my","mine","we","our","you","your","he","his","she","her","it","its","they","their","this","that","these","those",
        "who","whom","what","when","where","which","how","why","of","in","on","at","to","for","from","by","with","about","and","or","but","if","not","no","can","could","will","would","should","tell","know","remember","please","yug","now","new",
        "hai","hain","ka","ki","ke","ko","se","mein","kya","kaun","kab","kahan","mera","meri","mere","chhe","che","nu","no","ne","maru","mari","maro","kon","shu","kyare",
        "है","हैं","का","की","के","को","से","में","मेरा","मेरी","मेरे","क्या","कौन","कब","कहाँ","कहां","और","यह","वह","छे","છે","નું","નો","ની","ના","ને","મારું","મારી","મારો","મારા","શું","કોણ","ક્યારે","ક્યાં","અને","આ","એ","થી","માં"
    };
    public static List<string> Keys(string text) => Regex.Matches(text.Normalize(NormalizationForm.FormC), @"[\p{L}\p{M}\p{N}]+(?:['’]s)?").Select(m => Regex.Replace(m.Value, "['’]s$", "").ToLowerInvariant())
        .Where(w => !Common.Contains(w) && (w.Length > 1 || char.IsDigit(w[0]))).Distinct().ToList();
    static int Score(Memory m, List<string> words) => Matches(m.Text, words);
    public static int Matches(string text, List<string> words) { var has = Keys(text); return words.Count(w => has.Any(h => Alike(h, w))); }

    // Forgives plurals, small spelling slips and the same name in another script.
    static bool Alike(string a, string b)
    {
        if (a == b || a.TrimEnd('s') == b.TrimEnd('s') && a.Length > 3 && b.Length > 3) return true;
        if (a.Any(char.IsDigit) || b.Any(char.IsDigit)) return false;
        bool latinA = a[0] < 128, latinB = b[0] < 128;
        if (latinA && latinB) return a[0] == b[0] && Contacts.Close(a, b) && Math.Min(a.Length, b.Length) >= 4;
        if (Script(a) == Script(b)) return false;
        var x = Bones(a);
        return x.Length >= 2 && x == Bones(b);
    }
    static int Script(string s) => s[0] < 128 ? 0 : s[0] >= 0x0A80 && s[0] <= 0x0AFF ? 2 : 1;
    const string Indic = "कखगघङचछजझञटठडढणतथदधनपफबभमयरलळवशषसह", Latin = "kkggnccjjnttddnttddnpfbbmyrllvsssh";
    static string Bones(string s)
    {
        var made = new StringBuilder();
        if (s[0] < 128)
            s = Regex.Replace(Regex.Replace(s.Replace("ph", "f").Replace("w", "v").Replace("z", "j").Replace("q", "k").Replace("x", "ks"), "(?<=[bcdgjkpst])h", ""), "[aeiou]", "");
        else
        {
            foreach (var c in s)
            {
                char d = c is >= (char)0x0A80 and <= (char)0x0AFF ? (char)(c - 0x180) : c;   // Gujarati letters sit in the same order as Devanagari
                int i = Indic.IndexOf(d);
                if (i >= 0) made.Append(Latin[i]); else if (d is 'ं' or 'ँ') made.Append('n');
            }
            s = made.ToString();
        }
        return Regex.Replace(s, @"(.)\1+", "$1");
    }

    // Best matches first, then the newest. Everything when nothing in particular is asked.
    public static List<Memory> Find(IReadOnlyList<Memory> all, string about)
    {
        if (about.Length == 0) return all.OrderByDescending(m => m.At).ToList();
        var words = Keys(about);
        var scored = all.Select(m => (m, score: Score(m, words))).Where(x => x.score > 0).ToList();
        return scored.Where(x => x.score * 2 > scored.Max(y => y.score)).OrderByDescending(x => x.score).ThenByDescending(x => x.m.At).Select(x => x.m).ToList();
    }

    public static List<Memory> Add(IReadOnlyList<Memory> all, string text, DateTimeOffset now)
    {
        var kept = all.Where(m => !string.Equals(m.Text, text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (kept.Count >= Most) throw new InvalidOperationException($"I already remember {Most} things. Ask me to forget some first.");
        kept.Add(new(Guid.NewGuid().ToString("N"), text, now));
        return kept;
    }

    public static string List(IEnumerable<Memory> found) => string.Join("\n", found.Select(m => $"• {m.Text}  ({m.At.LocalDateTime.ToString("d MMM yyyy", CultureInfo.InvariantCulture)})"));

    // The review names exactly what will be deleted, and only that is deleted.
    // "Forget everything" also clears the log of finished work.
    public static Plan Resolve(Plan plan, IReadOnlyList<Memory> all, int logged = 0)
    {
        if (plan.Kind == Job.Batch) return Planner.Together(plan.Steps!.Select(s => Resolve(s, all, logged)).ToList());
        if (plan.Kind != Job.Forget || plan.Data.Length > 0) return plan;
        var words = Keys(plan.Target);
        var found = plan.Target.Length == 0 ? all.ToList() : all.Where(m => words.Count > 0 && Score(m, words) == words.Count).ToList();
        bool log = plan.Target.Length == 0 && logged > 0;
        if (found.Count == 0 && !log) throw new ArgumentException(plan.Target.Length == 0 ? "I don’t have anything saved." : $"I don’t remember anything about {plan.Target}.");
        return plan with { Data = string.Join(',', found.Select(m => m.Id)), Description = $"Delete {(found.Count == 1 ? "this memory" : $"these {found.Count} memories")}{(log ? $" and the log of finished work ({logged} entries)" : "")}. This can’t be undone.\n\n{List(found)}" };
    }

    static readonly Regex Address = new(@"[\w.+-]+@[\w-]+(?:\.[\w-]+)+", Opt);
    // "Dhrumil's email is dhrumil@example.com": the address the user gave for that person.
    public static string? Email(IReadOnlyList<Memory> all, string who)
    {
        var words = Keys(who);
        if (words.Count == 0) return null;
        var found = all.Where(m => Address.Matches(m.Text).Count == 1 && Matches(Address.Replace(m.Text, " "), words) == words.Count)
            .OrderByDescending(m => m.At).Select(m => Address.Match(m.Text).Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return found.Count == 0 ? null : found[0];
    }

    // "Call my manager" after "my manager is Rahul": the saved contact that memory names, if there is exactly one.
    public static Plan Person(Plan plan, IReadOnlyList<Memory> all, IReadOnlyList<Contact> people)
    {
        if (plan.Kind == Job.Batch) return Planner.Together(plan.Steps!.Select(s => Person(s, all, people)).ToList());
        if (plan.Kind != Job.Call || plan.Data.Length > 0) return plan;
        var words = Keys(plan.Target);
        if (words.Count == 0 || people.Any(p => Matches(p.Name, words) > 0)) return plan;
        var named = all.Where(m => Matches(m.Text, words) == words.Count).SelectMany(m => people.Where(p => Keys(p.Name) is { Count: > 0 } n && Matches(m.Text, n) == n.Count)).DistinctBy(p => p.Name).ToList();
        return named.Count == 1 ? plan with { Target = named[0].Name } : plan;
    }

    // Memories that fit a request, for the AI prompt. Nothing unrelated is included.
    public static string Context(IReadOnlyList<Memory> all, string about)
    {
        var words = Keys(about);
        var fit = all.Select(m => (m, score: Score(m, words))).Where(x => x.score > 0).OrderByDescending(x => x.score).ThenByDescending(x => x.m.At).Take(12).Select(x => x.m).ToList();
        return fit.Count == 0 ? "" : List(fit);
    }
}
