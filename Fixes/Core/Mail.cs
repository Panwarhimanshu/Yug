using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;

namespace Yug;

public sealed record Mail(string Id, string ThreadId, string From, string To, string Subject, DateTimeOffset Date,
                          string Snippet, string Body, bool Unread, string MessageId = "")
{
    public string Sender => From.Contains('<') ? From[..From.IndexOf('<')].Trim().Trim('"') : From;
    public string SenderAddress => From.Contains('<') ? From[(From.IndexOf('<') + 1)..].TrimEnd('>') : From;
}

public sealed record Draft(string To, string Subject, string Body, string ThreadId = "", string InReplyTo = "");

// A mail provider. Gmail is the real one; Demo is clearly labeled sample data.
public interface IMailbox
{
    string Name { get; }
    bool IsDemo { get; }
    Task<IReadOnlyList<Mail>> List(string query, int max, CancellationToken token);
    Task<Mail> Get(string id, CancellationToken token);
    // Returns the provider's id for the sent message. Only call through Outbox.
    Task<string> Send(Draft draft, CancellationToken token);
}

public sealed class DemoMailbox : IMailbox
{
    public string Name => "Demo inbox — sample messages";
    public bool IsDemo => true;
    public int SendCalls { get; private set; }
    static readonly DateTimeOffset Today = DateTimeOffset.Now.Date;
    readonly List<Mail> mails =
    [
        new("demo-1", "t1", "Priya Shah (sample) <priya@example.com>", "you@example.com", "Q4 budget numbers needed by Friday",
            Today.AddHours(9), "Hi, could you please send the final Q4 budget numbers by Friday? Finance needs them for the review.",
            "Hi,\n\nCould you please send the final Q4 budget numbers by Friday? Finance needs them for the review on Monday.\n\nThanks,\nPriya", true),
        new("demo-2", "t2", "Rahul Mehta (sample) <rahul@example.com>", "you@example.com", "मीटिंग का समय",
            Today.AddHours(8), "क्या हम कल की मीटिंग 3 बजे कर सकते हैं? कृपया पुष्टि करें।",
            "नमस्ते,\n\nक्या हम कल की मीटिंग 3 बजे कर सकते हैं? कृपया पुष्टि करें।\n\nराहुल", true),
        new("demo-3", "t3", "Nisha Patel (sample) <nisha@example.com>", "you@example.com", "પ્રોજેક્ટ અપડેટ",
            Today.AddDays(-1).AddHours(17), "પ્રોજેક્ટનો પહેલો તબક્કો પૂરો થયો છે. આવતા અઠવાડિયે ક્લાયન્ટ સાથે ડેમો છે.",
            "નમસ્તે,\n\nપ્રોજેક્ટનો પહેલો તબક્કો પૂરો થયો છે. આવતા અઠવાડિયે ક્લાયન્ટ સાથે ડેમો છે. કૃપા કરીને સ્લાઇડ્સ સોમવાર સુધીમાં મોકલો.\n\nનિશા", false),
        new("demo-4", "t4", "Example Store (sample) <offers@example.com>", "you@example.com", "Weekend sale: 20% off",
            Today.AddDays(-1).AddHours(10), "Our weekend sale starts now. Use code WEEKEND20.", "Our weekend sale starts now. Use code WEEKEND20 at checkout.", false),
        new("demo-5", "t5", "IT Helpdesk (sample) <it@example.com>", "you@example.com", "URGENT: password expires today",
            Today.AddHours(7), "Your account password expires today. Please update it before 6 PM.",
            "Your account password expires today. Please update it before 6 PM to avoid losing access.", true),
    ];

    public Task<IReadOnlyList<Mail>> List(string query, int max, CancellationToken token)
    {
        // Understands the Gmail-style "from:" filter; other operators such as in:inbox are ignored.
        IEnumerable<Mail> found = mails;
        foreach (var term in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (term.StartsWith("from:", StringComparison.OrdinalIgnoreCase))
                found = found.Where(m => m.From.Contains(term[5..], StringComparison.OrdinalIgnoreCase));
            else if (!term.Contains(':'))
                found = found.Where(m => (m.Subject + " " + m.Body + " " + m.From).Contains(term, StringComparison.OrdinalIgnoreCase));
        }
        return Task.FromResult<IReadOnlyList<Mail>>(found.OrderByDescending(m => m.Date).Take(max).ToList());
    }
    public Task<Mail> Get(string id, CancellationToken token) => Task.FromResult(mails.First(m => m.Id == id));
    public Task<string> Send(Draft draft, CancellationToken token) { SendCalls++; return Task.FromResult("demo-not-sent"); }
}

public enum Basis { Fact, Inference, Suggestion }
public enum Finding { Important, Request, Deadline, FollowUp }
public sealed record Insight(Finding Kind, string MailId, string Text, Basis Basis);
public sealed record Overview(int Unread, int Total, IReadOnlyList<Insight> Items, string Summary, string Source);

public static class Inbox
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly Regex Deadline = new(
        @"\b(?:by|before|until|due|deadline)\b[^.!?\n]{0,30}?\b(?:today|tonight|tomorrow|eod|end of (?:day|week|month)|monday|tuesday|wednesday|thursday|friday|saturday|sunday|next week|\d{1,2}(?::\d{2})?\s?(?:am|pm)|\d{1,2}(?:st|nd|rd|th)?\s+\w+|\d{1,2}/\d{1,2})\b|\bexpires? (?:today|tomorrow)\b" +
        @"|(?:आज|कल|परसों|सोमवार|मंगलवार|बुधवार|गुरुवार|शुक्रवार|शनिवार|रविवार)\s*(?:तक|से पहले)|(?:આજે|કાલે|સોમવાર|મંગળવાર|બુધવાર|ગુરુવાર|શુક્રવાર|શનિવાર|રવિવાર)\s*(?:સુધીમાં|સુધી|પહેલાં)", Opt);
    static readonly Regex Ask = new(@"\?|\b(?:please|could you|can you|kindly|need you to|let me know|confirm)\b|कृपया|प्लीज़|पुष्टि करें|भेजें|બતાવજો|કૃપા કરીને|મોકલો|જણાવો", Opt);
    static readonly Regex Urgent = new(@"\b(?:urgent|asap|important|immediately|action required)\b|ज़रूरी|जरूरी|तुरंत|તાત્કાલિક|જરૂરી|મહત્વનું", Opt);
    static readonly Regex Bulk = new(@"\b(?:sale|offer|% off|unsubscribe|newsletter|promo|deal)\b", Opt);

    // Rule-based overview, used without AI. Quoted text is observed; "likely" and suggestions are inferences.
    public static Overview Rules(IReadOnlyList<Mail> mails, Lang lang)
    {
        var items = new List<Insight>();
        foreach (var m in mails)
        {
            var text = m.Subject + "\n" + (m.Body.Length > 0 ? m.Body : m.Snippet);
            if (Bulk.IsMatch(text) && !Urgent.IsMatch(text)) continue;
            string who = $"{m.Sender}: “{m.Subject}”";
            var due = Deadline.Match(text);
            if (due.Success) items.Add(new(Finding.Deadline, m.Id, string.Format(Words.Get("says_deadline", lang), who, due.Value.Trim()), Basis.Fact));
            if (Urgent.IsMatch(text)) items.Add(new(Finding.Important, m.Id, string.Format(Words.Get("is_urgent", lang), who), Basis.Fact));
            if (Ask.IsMatch(text))
            {
                items.Add(new(Finding.Request, m.Id, string.Format(Words.Get("asks", lang), who), Basis.Inference));
                items.Add(new(Finding.FollowUp, m.Id, string.Format(Words.Get("reply_to", lang), m.Sender, m.Subject), Basis.Suggestion));
            }
        }
        int unread = mails.Count(m => m.Unread);
        return new(unread, mails.Count, items, $"{mails.Count} messages, {unread} {Words.Get("unread", lang)}.", "Rules (no AI)");
    }

    // New messages worth a phone notification: urgent, with a deadline or asking for something.
    public static IReadOnlyList<Mail> NeedsYou(IReadOnlyList<Mail> mails)
    {
        var ids = Rules(mails, Lang.En).Items.Select(i => i.MailId).ToHashSet();
        return mails.Where(m => ids.Contains(m.Id)).ToList();
    }

    public static string Render(Overview o, IReadOnlyList<Mail> mails, Lang lang)
    {
        var sb = new StringBuilder();
        sb.AppendLine(Words.Get("mail_overview", lang)).AppendLine(o.Summary).AppendLine();
        foreach (var (kind, key) in new[] { (Finding.Important, "important"), (Finding.Request, "requests"), (Finding.Deadline, "deadlines"), (Finding.FollowUp, "followups") })
        {
            var list = o.Items.Where(i => i.Kind == kind).ToList();
            if (list.Count == 0) continue;
            sb.AppendLine(Words.Get(key, lang));
            foreach (var i in list)
                sb.AppendLine($"  • {i.Text}  [{Words.Get(i.Basis switch { Basis.Fact => "fact", Basis.Inference => "inference", _ => "suggestion" }, lang)}]");
            sb.AppendLine();
        }
        sb.Append("Source: ").Append(o.Source);
        return sb.ToString().TrimEnd();
    }

    // A plain reply in the chosen language, used when AI drafting is not available.
    public static Draft TemplateReply(Mail m, Lang lang)
    {
        var first = m.Sender.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var body = string.Format(Words.Get("hi_name", lang), first) + "\n\n" + Words.Get("thanks_reply", lang) + "\n\n" + Words.Get("regards", lang) + ",\n";
        return new(m.SenderAddress, Reply(m.Subject), body, m.ThreadId, m.MessageId);
    }

    public static string Reply(string subject) => subject.StartsWith("Re:", StringComparison.OrdinalIgnoreCase) ? subject : "Re: " + subject;
}

// Holds the one draft waiting to be sent. Sending needs a confirmation for that exact
// draft; editing or discarding it while confirmation is pending cancels the send.
public sealed class Outbox
{
    Draft? pending;
    int revision;
    bool confirming;
    public Draft? Pending => pending;

    public Draft Prepare(Draft draft)
    {
        Validate(draft);
        revision++;
        pending = draft;
        return draft;
    }
    public void Discard() { revision++; pending = null; }

    public async Task<string?> Send(IMailbox box, Func<Draft, Task<bool>> confirm, CancellationToken token)
    {
        if (pending is not Draft draft || confirming) return null;
        int version = revision;
        confirming = true;
        try
        {
            if (!await confirm(draft) || version != revision) return null;
            pending = null;
            revision++;
            return await box.Send(draft, token);
        }
        finally { confirming = false; }
    }

    public static void Validate(Draft d)
    {
        if (d.Subject.IndexOfAny(['\r', '\n']) >= 0 || d.To.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException("Recipients and subject must be on one line.");
        var to = Recipients(d.To);
        if (to.Count is 0 or > 20) throw new ArgumentException("Add between 1 and 20 recipients, separated by commas.");
        if (d.Subject.Length > 300) throw new ArgumentException("Keep the subject under 300 characters.");
        if (d.Body.Trim().Length == 0) throw new ArgumentException("Write a message before sending.");
    }

    public static List<string> Recipients(string to)
    {
        var list = new List<string>();
        foreach (var part in to.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!MailAddress.TryCreate(part, out var address) || !Regex.IsMatch(address.Host, @"^[A-Za-z0-9.-]+\.[A-Za-z]{2,}$"))
                throw new ArgumentException($"“{part}” is not a valid email address.");
            list.Add(address.Address);
        }
        return list;
    }
}

// RFC 5322 message with UTF-8 headers and body, base64url-encoded for Gmail.
public static class Mime
{
    public static string Build(Draft d)
    {
        Outbox.Validate(d);
        var sb = new StringBuilder();
        sb.Append("To: ").Append(string.Join(", ", Outbox.Recipients(d.To))).Append("\r\n");
        sb.Append("Subject: ").Append(Header(d.Subject)).Append("\r\n");
        if (d.InReplyTo.Length > 0 && !d.InReplyTo.Any(c => c is '\r' or '\n'))
            sb.Append("In-Reply-To: ").Append(d.InReplyTo).Append("\r\nReferences: ").Append(d.InReplyTo).Append("\r\n");
        sb.Append("MIME-Version: 1.0\r\nContent-Type: text/plain; charset=UTF-8\r\nContent-Transfer-Encoding: base64\r\n\r\n");
        var body = Convert.ToBase64String(Encoding.UTF8.GetBytes(d.Body.Replace("\r\n", "\n").Replace("\n", "\r\n")));
        for (int i = 0; i < body.Length; i += 76) sb.Append(body, i, Math.Min(76, body.Length - i)).Append("\r\n");
        return Base64Url(Encoding.UTF8.GetBytes(sb.ToString()));
    }
    static string Header(string value) => value.All(c => c is >= ' ' and <= '~') ? value : "=?UTF-8?B?" + Convert.ToBase64String(Encoding.UTF8.GetBytes(value)) + "?=";
    public static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public static byte[] FromBase64Url(string data)
    {
        var s = data.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
    }
}
