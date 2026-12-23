using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Yug;

// Something finished: work the user told Yug about, or an approved action such as a sent email.
public sealed record Done(DateTimeOffset At, string Text);
public sealed record MeetingNote(DateTime When, string Summary, IReadOnlyList<string> Decisions, IReadOnlyList<string> Actions, string All);
public sealed record CalendarEvent(string Id, string Title, DateTimeOffset Start, IReadOnlyList<string> People);

// Looks back and ahead: the 6 PM wrap-up, the weekly report and the notes shown just before a call.
// Everything comes from this PC (plus Gmail and Google Calendar if connected) and nothing is invented.
public static class Day
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly Regex Finished = new(@"^(?:log|note)\s+that\s+i\s+(?:(?:have|just)\s+)*(?:finished|completed|did)\s+(?<x>.+)$|^i(?:['’]ve|\s+have)?\s+(?:just\s+|already\s+)?(?:finished|completed|wrapped up|am done with|submitted|delivered)\s+(?:with\s+)?(?<x>.+)$|^i['’]m\s+done\s+with\s+(?<x>.+)$|^log(?:\s+work)?\s*:\s*(?<x>.+)$|" +
        @"^(?:maine|main ne|mein ne|में ने|मैंने|मैने|me|mein|મેં)\s+(?<x>.+?)\s+(?:pura|poora|puru|khatam|complete|पूरा|पूरी|खत्म|ख़त्म|कंप्लीट|પૂરું|પૂરો|પૂરી|ખતમ|કમ્પ્લીટ)\s+(?:kar\s+diya|kar\s+di|kar\s+liya|kiya|ki|karyu|kari\s+didhu|कर\s+दिया|कर\s+दी|कर\s+लिया|किया|की|કર્યું|કર્યો|કરી|કરી\s+દીધું|કરી\s+દીધો)$", Opt);
    static readonly Regex Wrap = new(@"^(?:give me |show me |show |do )?(?:my |the |a )?(?:wrap[- ]?up(?: (?:my|the) day)?|(?:daily |day |evening )wrap[- ]?up|end[- ]of[- ]day(?: report| summary| wrap[- ]?up)?|eod(?: report| summary)?|day(?:['’]s)? summary)$|^wrap (?:my|the) day up$|^what (?:did|have) i (?:do|done|finish|finished|get done|complete)(?: today)?$|^(?:aaj\s+)?maine\s+(?:aaj\s+)?kya\s+kiya$|^(?:आज\s+)?मैंने\s+(?:आज\s+)?क्या(?:\s+क्या)?\s+किया$|^(?:આજે\s+)?મેં\s+(?:આજે\s+)?શું(?:\s+શું)?\s+કર્યું$", Opt);
    static readonly Regex Weekly = new(@"^(?:(?:make|create|write|prepare|draft|show|give|do)\s+(?:me\s+)?)?(?:my |the |a )?(?:weekly (?:report|summary|update)|report (?:for|of) (?:the|this) week|week(?:['’]s)? (?:report|summary))$|^what (?:did|have) i (?:do|done|finish|finished|get done) this week$|^(?:meri |mari )?weekly report\s+(?:banao|bana do|banavo|dikhao)$|^(?:मेरी\s+)?(?:हफ़्ते|हफ्ते|हफ़्ते|वीकली|साप्ताहिक)\s*(?:की)?\s*रिपोर्ट(?:\s+\S+){0,2}$|^(?:મારો\s+)?(?:અઠવાડિયાનો|વીકલી|સાપ્તાહિક)\s+(?:રિપોર્ટ|અહેવાલ)(?:\s+\S+){0,2}$", Opt);
    static readonly Regex PrepFor = new(@"^(?:prep(?:are)?(?:\s+me)?|brief me|get me ready)\s+(?:for|about|on)\s+(?:my\s+|the\s+|a\s+)?(?:next\s+)?(?:meeting|call)(?:\s+with\s+(?<x>.+))?$|^what (?:did we|was)\s+(?:agree|agreed|decide|decided|discuss|discussed)(?:\s+on)?\s+(?:last time\s+)?with\s+(?<x>.+?)(?:\s+last time)?$", Opt);

    public static Plan? Parse(string text)
    {
        text = text.Trim().TrimEnd('.', '!', '?', '।', ' ');
        if (Wrap.IsMatch(text)) return new(Job.Wrap, "", "Show what you finished today, what is still open and what comes first tomorrow.");
        if (Weekly.IsMatch(text)) return new(Job.Weekly, "", "Draft a report of this week from your finished work, meetings, sent email and reminders. You review it before using it.");
        if (PrepFor.Match(text) is { Success: true } p) return new(Job.Prep, p.Groups["x"].Value.Trim(), "Show who it is with, what was agreed last time and what is still open.");
        if (Finished.Match(text) is { Success: true } f)
        {
            var what = Regex.Replace(f.Groups["x"].Value.Trim(), @"\s+(?:today|just now|aaj|आज|આજે)$", "", Opt);
            if (what.Length is < 2 or > 300) return null;
            return new(Job.Log, char.ToUpper(what[0], CultureInfo.InvariantCulture) + what[1..], "Add this to your finished work for the 6 PM wrap-up and weekly report.\n\n" + what);
        }
        return null;
    }

    // What an approved action adds to the finished work. Opening and searching things isn't work done.
    public static string? Entry(Plan p) => p.Kind switch
    {
        Job.Log => p.Target,
        Job.MailSend => $"Sent “{p.Draft!.Subject}” to {p.Draft.To}",
        Job.CreateFolder => "Created the folder " + Path.GetFileName(p.Target),
        _ => null
    };

    // Reads minutes as Yug writes them; edited minutes still work while the headings stay.
    public static MeetingNote Read(DateTime when, string minutes, string transcript = "")
    {
        var part = "";
        var summary = new StringBuilder(); var decisions = new List<string>(); var actions = new List<string>();
        foreach (var raw in minutes.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("## ")) { part = line[3..].ToLowerInvariant(); continue; }
            if (line.Length == 0 || line == "None recorded.") continue;
            if (part == "summary") summary.Append(summary.Length > 0 ? " " : "").Append(line);
            else if (part == "decisions" && line.StartsWith("- ")) decisions.Add(line[2..]);
            else if (part == "action items" && line.StartsWith('|') && line.Trim('|').Split('|').Select(c => c.Trim()).ToArray() is { Length: >= 4 } c && int.TryParse(c[0], out _))
                actions.Add(c[1] + (c[2] is "" or Meetings.Unknown ? "" : $" ({c[2]})") + (c[3] is "" or Meetings.Unknown ? "" : $", due {c[3]}"));
        }
        return new(when, summary.ToString(), decisions, actions, minutes + "\n" + transcript);
    }

    static bool IsDone(string task, IReadOnlyList<Done> done)
    {
        var words = Memories.Keys(task);
        return words.Count > 0 && done.Any(d => Memories.Matches(d.Text, words) * 3 >= words.Count * 2);
    }
    static IEnumerable<string> Open(IEnumerable<MeetingNote> meetings, IReadOnlyList<Done> done) =>
        meetings.OrderByDescending(m => m.When).SelectMany(m => m.Actions.Where(a => !IsDone(a, done)).Select(a => $"{a}, from the {m.When.ToString("d MMM", CultureInfo.InvariantCulture)} meeting"));
    static void Section(StringBuilder sb, string title, IEnumerable<string> lines, string none)
    {
        var list = lines.Distinct().Take(15).ToList();
        sb.Append(sb.Length > 0 ? "\n\n" : "").Append(title);
        foreach (var l in list) sb.Append("\n• ").Append(l);
        if (list.Count == 0) sb.Append('\n').Append(none);
    }
    static string Clock(DateTimeOffset t) => t.LocalDateTime.ToString("h:mm tt", CultureInfo.InvariantCulture);
    static string Count(int n, string one) => n == 1 ? $"1 {one}" : $"{n} {one}s";

    // The full text, and the short sentence Yug says aloud.
    public static (string Text, string Spoken, bool Empty) WrapUp(DateTimeOffset now, IReadOnlyList<Done> done, IReadOnlyList<Reminder> reminders, IReadOnlyList<MeetingNote> meetings, IReadOnlyList<Mail> waiting, IReadOnlyList<CalendarEvent> events)
    {
        var today = now.LocalDateTime.Date;
        var finished = done.Where(d => d.At.LocalDateTime.Date == today).Select(d => d.Text)
            .Concat(meetings.Where(m => m.When.Date == today).Select(m => "Meeting" + (m.Summary.Length > 0 ? ": " + Cut(m.Summary, 140) : ""))).ToList();
        var open = Open(meetings.Where(m => m.When >= today.AddDays(-7)), done)
            .Concat(waiting.Select(m => $"Reply to {m.Sender}: “{m.Subject}”"))
            .Concat(reminders.Where(r => r.At > now && r.At.LocalDateTime.Date == today).Select(r => $"{r.Text} at {Clock(r.At)}")).Distinct().ToList();
        var next = reminders.Select(r => (r.At, r.Text)).Concat(events.Select(e => (At: e.Start, Text: e.Title))).Where(x => x.At.LocalDateTime.Date == today.AddDays(1)).OrderBy(x => x.At).ToList();
        var sb = new StringBuilder();
        Section(sb, "Finished today", finished, "Nothing logged. Say “I finished …” and Yug keeps track.");
        Section(sb, "Still open", open, "Nothing that Yug knows of.");
        Section(sb, "First tomorrow", next.Select(x => $"{Clock(x.At)}  {x.Text}"), "Nothing planned in Yug.");
        var spoken = $"You finished {Count(finished.Count, "thing")} today, and {(open.Count == 0 ? "nothing is" : open.Count == 1 ? "1 is" : open.Count + " are")} still open. " +
            (next.Count > 0 ? $"First tomorrow: {next[0].Text} at {Clock(next[0].At)}." : "Nothing is planned for tomorrow yet.");
        return (sb.ToString(), spoken, finished.Count + open.Count + next.Count == 0);
    }

    // Monday to now. "missing" names sources that aren't connected, so the report never looks complete when it isn't.
    public static string Report(DateTimeOffset now, IReadOnlyList<Done> done, IReadOnlyList<Reminder> reminders, IReadOnlyList<MeetingNote> meetings, IReadOnlyList<CalendarEvent> events, IReadOnlyList<string> missing)
    {
        var today = now.LocalDateTime.Date;
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        string Date(DateTime d) => d.ToString("d MMM", CultureInfo.InvariantCulture);
        var held = meetings.Where(m => m.When >= monday).OrderBy(m => m.When).ToList();
        var sb = new StringBuilder($"Weekly report, {Date(monday)} to {Date(today)} {today:yyyy}");
        Section(sb, "Finished", done.Where(d => d.At.LocalDateTime >= monday).OrderBy(d => d.At).Select(d => $"{d.At.LocalDateTime.ToString("ddd", CultureInfo.InvariantCulture)}: {d.Text}"), "Nothing logged this week.");
        Section(sb, "Meetings", held.Select(m => $"{m.When.ToString("ddd d MMM", CultureInfo.InvariantCulture)}: {(m.Summary.Length > 0 ? Cut(m.Summary, 220) : "no summary")}"), "None recorded in Yug.");
        if (held.Any(m => m.Decisions.Count > 0)) Section(sb, "Decisions", held.SelectMany(m => m.Decisions), "");
        Section(sb, "Still open", Open(held, done), "Nothing that Yug knows of.");
        Section(sb, "Coming up", reminders.Select(r => (r.At, r.Text)).Concat(events.Select(e => (At: e.Start, Text: e.Title))).Where(x => x.At > now && x.At < now.AddDays(8)).OrderBy(x => x.At)
            .Select(x => $"{x.At.LocalDateTime.ToString("ddd d MMM, h:mm tt", CultureInfo.InvariantCulture)}: {x.Text}"), "Nothing planned in Yug.");
        if (missing.Count > 0) sb.Append("\n\nNot included: ").Append(string.Join(", ", missing)).Append(" (not connected to Yug).");
        return sb.ToString();
    }

    static readonly Regex Calls = new(@"\b(?:meeting|call|sync|stand-?up|interview|demo|1:1|one on one)\b|मीटिंग|बैठक|कॉल|इंटरव्यू|મીટિંગ|બેઠક|કૉલ|કોલ|ઇન્ટરવ્યૂ", Opt);
    public static bool IsCall(string text) => Calls.IsMatch(text);

    // Who it is with, what was agreed last time and what is open. Null when Yug knows nothing useful.
    public static string? PrepNote(string title, IReadOnlyList<string> people, IReadOnlyList<Memory> memories, IReadOnlyList<MeetingNote> meetings, IReadOnlyList<Done> done)
    {
        var words = Memories.Keys(Calls.Replace(title, " ") + " " + string.Join(" ", people)).Where(w => w is not ("weekly" or "daily" or "monthly" or "team" or "last" or "time" or "next")).ToList();
        var known = memories.Where(m => Memories.Matches(m.Text, words) > 0).OrderByDescending(m => Memories.Matches(m.Text, words)).Take(4).ToList();
        var last = meetings.OrderByDescending(m => m.When).FirstOrDefault(m => Memories.Matches(m.All, words) > 0);
        if (known.Count == 0 && last == null && people.Count == 0) return null;
        var sb = new StringBuilder(title);
        if (people.Count > 0) sb.Append("\nWith ").Append(string.Join(", ", people.Take(8)));
        if (last != null)
        {
            sb.Append($"\n\nLast time, {last.When.ToString("d MMM", CultureInfo.InvariantCulture)}").Append(last.Summary.Length > 0 ? "\n" + Cut(last.Summary, 300) : "");
            if (last.Decisions.Count > 0) Section(sb, "Agreed", last.Decisions, "");
            var open = last.Actions.Where(a => !IsDone(a, done)).ToList();
            if (open.Count > 0) Section(sb, "Still open", open, "");
        }
        else sb.Append("\n\nNo earlier meeting notes about this.");
        if (known.Count > 0) Section(sb, "You told me", known.Select(m => m.Text), "");
        return sb.ToString();
    }
    static string Cut(string s, int n) => s.Length <= n ? s : s[..n].TrimEnd() + "…";
}

// Google Calendar, read only, with the same Google sign-in as Gmail.
public static class GoogleCalendar
{
    public static async Task<List<CalendarEvent>> Events(HttpClient http, string access, DateTimeOffset from, DateTimeOffset to, CancellationToken token)
    {
        static string Time(DateTimeOffset t) => Uri.EscapeDataString(t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        using var ask = new HttpRequestMessage(HttpMethod.Get, $"https://www.googleapis.com/calendar/v3/calendars/primary/events?singleEvents=true&orderBy=startTime&maxResults=50&timeMin={Time(from)}&timeMax={Time(to)}");
        ask.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var answer = await http.SendAsync(ask, token);
        // Gmail was connected before calendar access existed, or the calendar box was left unticked.
        if (answer.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized) throw new UnauthorizedAccessException("Google Calendar isn’t connected.");
        answer.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync(token));
        var found = new List<CalendarEvent>();
        if (!json.RootElement.TryGetProperty("items", out var items)) return found;
        foreach (var e in items.EnumerateArray())
        {
            // All-day entries have only a date and aren't calls.
            if (!e.TryGetProperty("start", out var start) || !start.TryGetProperty("dateTime", out var at) || !DateTimeOffset.TryParse(at.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)) continue;
            var people = new List<string>(); bool declined = false;
            if (e.TryGetProperty("attendees", out var attendees))
                foreach (var a in attendees.EnumerateArray())
                {
                    if (a.TryGetProperty("self", out var me) && me.GetBoolean()) { declined = a.TryGetProperty("responseStatus", out var r) && r.GetString() == "declined"; continue; }
                    if (a.TryGetProperty("resource", out var room) && room.GetBoolean()) continue;
                    var name = a.TryGetProperty("displayName", out var d) ? d.GetString() : a.TryGetProperty("email", out var m) ? m.GetString()?.Split('@')[0].Replace('.', ' ') : null;
                    if (!string.IsNullOrWhiteSpace(name)) people.Add(name);
                }
            if (!declined) found.Add(new(e.GetProperty("id").GetString() ?? "", e.TryGetProperty("summary", out var s) ? s.GetString() ?? "Meeting" : "Meeting", when, people));
        }
        return found;
    }
}
