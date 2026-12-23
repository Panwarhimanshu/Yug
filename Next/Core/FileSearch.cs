using System.Globalization;
using System.Text.RegularExpressions;

namespace Yug;

public sealed record FoundFile(string Path, DateTime Modified, DateTime Created);
public sealed record FileQuery(string[] Words, string[] Types, DateTime? From, DateTime? To);

// "Find the VAS sheet from last week", "show me the pdf I downloaded yesterday", "पिछले हफ्ते की VAS शीट ढूंढो".
public static class FileSearch
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly Regex Find = new(@"^(?:please\s+)?(?<v>find|search for|look for|where(?:\s+is|\s+are|['’]s)|show me|get me)\s+(?:me\s+)?(?<x>.+)$", Opt);
    static readonly Regex Last = new(@"^(?<x>.+?)\s+(?:dhundo|dhoondo|dhund do|khojo|shodho|shodhi aapo|dikhao|batavo|ढूंढो|ढूँढो|ढूंढ दो|खोजो|दिखाओ|શોધો|શોધી આપો|બતાવો)$", Opt);
    static readonly Regex Mail = new(@"\b(?:e-?mails?|mails?|inbox|gmail)\b|ईमेल|मेल|ઈમેલ|મેલ", Opt);
    static readonly Regex Word = new(@"\bfiles?\b|फ़ाइल\S*|फ़ाइल\S*|फाइल\S*|ફાઇલ\S*|ફાઈલ\S*", Opt);
    static readonly (Regex Word, string[] Types)[] Kinds =
    [
        (new(@"\b(?:spread)?sheets?\b|\bexcel\b|शीट|एक्सेल|શીટ|એક્સેલ", Opt), [".xlsx", ".xls", ".xlsm", ".csv", ".ods", ".gsheet"]),
        (new(@"\bpdfs?\b|पीडीएफ|પીડીએફ", Opt), [".pdf"]),
        (new(@"\bword (?:docs?|documents?)\b|\b(?:docs?|documents?)\b|डॉक्यूमेंट|ડોક્યુમેન્ટ", Opt), [".docx", ".doc", ".odt", ".rtf", ".gdoc", ".pdf", ".txt"]),
        (new(@"\b(?:ppts?|powerpoints?|presentations?|slides?|decks?)\b|प्रेजेंटेशन|પ્રેઝન્ટેશન", Opt), [".pptx", ".ppt", ".odp", ".gslides"]),
        (new(@"\b(?:photos?|images?|pictures?|screenshots?)\b|फ़ोटो|फोटो|ફોટો|ફોટા", Opt), [".png", ".jpg", ".jpeg", ".heic", ".webp", ".gif", ".bmp"]),
        (new(@"\bvideos?\b|वीडियो|વિડિયો|વીડિયો", Opt), [".mp4", ".mov", ".mkv", ".avi", ".webm"]),
        (new(@"\bzips?\b", Opt), [".zip", ".rar", ".7z"]),
    ];
    static readonly HashSet<string> Filler = new(StringComparer.OrdinalIgnoreCase)
    {
        "the","a","an","my","me","that","which","i","we","from","of","in","on","at","since","was","were","is","named","called","downloaded","saved","made","created","opened","worked","edited","modified","changed","got","received","please","about","with","for","and","file","files","one",
        "ka","ki","ke","ko","wali","wala","wale","ni","nu","no","na","ne","mari","maru","meri","mera","mere","का","की","के","को","वाली","वाला","वाले","से","मेरी","मेरा","मेरे","ની","નું","નો","ના","ને","વાળી","મારી","મારું","મારો"
    };

    public static Plan? Parse(string text, DateTime now)
    {
        text = text.Trim().TrimEnd('.', '!', '?', '।', ' ');
        var m = Find.Match(text);
        if (!m.Success) m = Last.Match(text);
        if (!m.Success || Mail.IsMatch(text)) return null;
        var rest = " " + m.Groups["x"].Value + " ";
        var (from, to) = When(ref rest, now);
        bool file = Word.IsMatch(rest);
        string[] types = [];
        foreach (var (word, kind) in Kinds)
            if (word.IsMatch(rest)) { types = kind; rest = word.Replace(rest, " "); break; }
        var verb = m.Groups["v"].Success ? m.Groups["v"].Value.ToLowerInvariant() : "";
        // "Find file invoice" keeps its simple search; other verbs must clearly be about files.
        if (from == null && types.Length == 0) return null;
        if (verb != "find" && types.Length == 0 && !file) return null;
        if (verb == "search for" && (from == null || types.Length == 0 && !file)) return null;
        var words = Regex.Matches(Word.Replace(rest, " "), @"[\p{L}\p{M}\p{N}]+").Select(w => w.Value).Where(w => !Filler.Contains(w)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (words.Length == 0 && from == null) return null;
        var what = (words.Length > 0 ? $"names containing “{string.Join(" ", words)}”" : "files") + (types.Length > 0 ? $" ({string.Join(", ", types.Select(t => t[1..]))})" : "");
        var dates = from == null ? "" : to!.Value.AddDays(-1).Date == from.Value.Date ? $", changed or added on {from:d MMM yyyy}" : $", changed or added from {from:d MMM} to {to.Value.AddDays(-1):d MMM yyyy}";
        return new(Job.Find, words.Length > 0 ? string.Join(" ", words) : "recent files", $"Look for {what}{dates} in Desktop, Downloads, Documents and Pictures, skipping links and hidden items. Nothing leaves this PC.") { Files = new(words, types, from, to) };
    }

    static readonly string[] Days = ["sunday", "monday", "tuesday", "wednesday", "thursday", "friday", "saturday"];
    static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];
    const string Month = "(?<mon>jan(?:uary)?|feb(?:ruary)?|mar(?:ch)?|apr(?:il)?|may|june?|july?|aug(?:ust)?|sep(?:t|tember)?|oct(?:ober)?|nov(?:ember)?|dec(?:ember)?)";
    static (DateTime?, DateTime?) When(ref string text, DateTime now)
    {
        var today = now.Date;
        var week = today.AddDays(-((int)today.DayOfWeek + 6) % 7);
        var s = Reminders.Digits(text);
        Match? hit = null;
        bool Is(string pattern) { hit = Regex.Match(s, @"(?<![\p{L}\p{M}])(?:(?:from|on|in|since|during)\s+)?(?:the\s+)?(?:" + pattern + @")(?![\p{L}\p{M}])", Opt); return hit.Success; }
        DateTime from, to;
        if (Is(@"day before yesterday|parso|परसों|પરમ દિવસ\S*")) (from, to) = (today.AddDays(-2), today.AddDays(-1));
        else if (Is(@"yesterday|kal|gai ?kale|gaikale|कल|ગઈકાલ\S*|ગઇકાલ\S*|કાલ\S*")) (from, to) = (today.AddDays(-1), today);
        else if (Is(@"today|aaj|aaje|आज|આજ\S*")) (from, to) = (today, today.AddDays(1));
        else if (Is(@"(?:last|past|previous)\s+(?<n>\d{1,3})\s+days|(?:pichhle|pichle|पिछले|છેલ્લા)\s+(?<n>\d{1,3})\s+(?:din|दिन|દિવસ\S*)")) (from, to) = (today.AddDays(-int.Parse(hit!.Groups["n"].Value, CultureInfo.InvariantCulture)), today.AddDays(1));
        else if (Is(@"(?<n>\d{1,3})\s+days?\s+ago")) { from = today.AddDays(-int.Parse(hit!.Groups["n"].Value, CultureInfo.InvariantCulture)); to = from.AddDays(1); }
        else if (Is(@"(?:last|previous|past)\s+week|(?:pichhle|pichle|gaye|gaya)\s+(?:hafte|hafta|athvadiye|athvadiya|week)|पिछले\s+(?:हफ़्ते|हफ़्ते|हफ्ते|सप्ताह)|ગયા\s+અઠવાડિય\S*")) (from, to) = (week.AddDays(-7), week);
        else if (Is(@"this\s+week|is\s+hafte|aa\s+athvadiye|इस\s+(?:हफ़्ते|हफ़्ते|हफ्ते|सप्ताह)|આ\s+અઠવાડિય\S*")) (from, to) = (week, today.AddDays(1));
        else if (Is(@"(?:last|previous|past)\s+month|(?:pichhle|pichle|gaye|gaya)\s+(?:mahine|month)|पिछले\s+(?:महीने|माह)|ગયા\s+(?:મહિન\S*|મહીન\S*)")) { to = new(today.Year, today.Month, 1); from = to.AddMonths(-1); }
        else if (Is(@"this\s+month|is\s+mahine|इस\s+(?:महीने|माह)|આ\s+(?:મહિન\S*|મહીન\S*)")) (from, to) = (new(today.Year, today.Month, 1), today.AddDays(1));
        else if (Is(@"(?:last\s+)?(?<d>sunday|monday|tuesday|wednesday|thursday|friday|saturday)"))
        {
            int back = ((int)today.DayOfWeek - Array.IndexOf(Days, hit!.Groups["d"].Value.ToLowerInvariant()) + 7) % 7;
            from = today.AddDays(back == 0 ? -7 : -back); to = from.AddDays(1);
        }
        else if (Is($@"(?<n>\d{{1,2}})(?:st|nd|rd|th)?\s+(?:of\s+)?{Month}|{Month}\s+(?<n>\d{{1,2}})(?:st|nd|rd|th)?"))
        {
            int month = Array.IndexOf(Months, hit!.Groups["mon"].Value.ToLowerInvariant()[..3]) + 1, day = int.Parse(hit.Groups["n"].Value, CultureInfo.InvariantCulture);
            if (day < 1 || day > DateTime.DaysInMonth(2024, month)) return (null, null);
            int year = today.Year;
            while (day > DateTime.DaysInMonth(year, month) || new DateTime(year, month, day) > today) year--;
            from = new(year, month, day); to = from.AddDays(1);
        }
        else if (Is($@"(?:last\s+)?{Month}") && hit!.Value.TrimStart().Contains(' '))   // "in November", not a bare "may"
        {
            int month = Array.IndexOf(Months, hit.Groups["mon"].Value.ToLowerInvariant()[..3]) + 1;
            from = new(month > today.Month ? today.Year - 1 : today.Year, month, 1); to = from.AddMonths(1);
        }
        else return (null, null);
        text = s.Remove(hit!.Index, hit.Length).Insert(hit.Index, " ");
        return (from, to);
    }

    static string Plain(string s) => Regex.Replace(s.ToLowerInvariant(), @"[^\p{L}\p{M}\p{N}]+", " ");
    public static bool Named(FileQuery q, string path)
    {
        var name = Plain(Path.GetFileNameWithoutExtension(path));
        return q.Words.All(w => name.Contains(Plain(w).Trim()));
    }
    static bool Dated(FileQuery q, FoundFile f) => q.From == null || f.Modified >= q.From && f.Modified < q.To || f.Created >= q.From && f.Created < q.To;
    static bool Typed(FileQuery q, FoundFile f) => q.Types.Length == 0 || q.Types.Contains(Path.GetExtension(f.Path).ToLowerInvariant());

    // Exact matches, newest first. With none, the closest ones by name, saying what doesn't fit.
    public static (List<FoundFile> Files, string Note) Pick(FileQuery q, IEnumerable<FoundFile> files)
    {
        static DateTime Newest(FoundFile f) => f.Modified > f.Created ? f.Modified : f.Created;
        var named = files.Where(f => Named(q, f.Path)).OrderByDescending(Newest).ToList();
        var exact = named.Where(f => Dated(q, f) && Typed(q, f)).ToList();
        if (exact.Count > 0) return (exact.Take(20).ToList(), exact.Count == 1 ? "Found it." : $"{exact.Count} files match{(exact.Count > 20 ? ". The newest 20 are listed" : "")}.");
        if (q.Words.Length == 0) return ([], "No files match.");
        var other = named.Where(f => Dated(q, f)).ToList();
        if (other.Count > 0 && q.Types.Length > 0) return (other.Take(5).ToList(), "Nothing of that type, but these names and dates match.");
        other = named.Where(f => Typed(q, f)).ToList();
        if (other.Count > 0) return (other.Take(5).ToList(), "Nothing from those dates. These names match from other days.");
        return (named.Take(5).ToList(), named.Count > 0 ? "No exact match. These names are close." : "No files match.");
    }
}
