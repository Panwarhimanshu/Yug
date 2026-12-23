using System.Text.RegularExpressions;

namespace Yug;

// Email work from one command, shared by the PC window and the phone: read the inbox,
// or find the right message and draft the reply the user asked for. It never sends.
public sealed class MailDesk(IMailbox box, OpenAi? ai, IReadOnlyList<Memory>? memories = null)
{
    static readonly Regex Says = new(
        @"\b(?:saying|say|telling (?:him|her|them)|that|ki|ke)\b[\s,:]*(?<x>.+)$|(?:\sकि|\sકે)[\s,:]+(?<x>.+)$|:\s*(?<x>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    readonly IReadOnlyList<Memory> memories = memories ?? [];
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline;
    // "Mail Dhrumil the K Apply update", "send an email to Priya about the budget".
    static readonly Regex New = new(@"^(?:(?:please|can you|could you|yug)[,\s]+)*(?:e-?mail|mail|(?:send|write|draft)\s+(?:an?\s+)?(?:new\s+)?(?:e-?mail|mail)\s+to)\s+(?!from\b|about\b|search\b|check\b|inbox\b|overview\b|summary\b|me\b|to\b|draft\b)(?<x>[\p{L}\p{M}].+)$", Opt);
    static readonly Regex Topic = new(@"^(?:about|regarding|saying|that|to say|and say|telling (?:him|her|them)(?: that)?)\s+", Opt);
    public static bool IsNew(string request) => New.IsMatch(request.Trim());

    // Someone the user told Yug the address of, or who wrote to them. Never a guessed address.
    public async Task<Draft> Write(string request, CancellationToken token)
    {
        var words = New.Match(request.Trim()).Groups["x"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        IReadOnlyList<Mail>? recent = null;
        for (int n = Math.Min(3, words.Length); n > 0; n--)
        {
            var who = string.Join(' ', words[..n]).TrimEnd(',', ':', '.', '?', '!');
            if (Memories.Keys(who).Count != n) continue;   // "Dhrumil the K" isn't a name
            var to = Memories.Email(memories, who);
            if (to == null)
            {
                recent ??= await box.List("in:inbox newer_than:90d", 50, token);
                var senders = recent.Where(m => who.Split(' ').All(w => m.Sender.Split(' ').Contains(w, StringComparer.OrdinalIgnoreCase))).DistinctBy(m => m.SenderAddress.ToLowerInvariant()).ToList();
                if (senders.Count > 1) throw new InvalidOperationException($"More than one person matches {who}: {string.Join(", ", senders.Select(m => m.From))}. Say the full name, or tell me “remember that {who}’s email is …”.");
                to = senders.FirstOrDefault()?.SenderAddress;
            }
            if (to == null) continue;
            var text = Topic.Replace(string.Join(' ', words[n..]).Trim().TrimEnd('.', '।'), "");
            if (text.Length == 0) throw new InvalidOperationException($"What should I write to {who}? For example “email {who} about the budget”.");
            var language = Langs.Detect(text);
            if (ai != null) return await ai.NewMail(to, who, text, language, token, Memories.Context(memories, request));
            text = char.ToUpper(text[0]) + text[1..];
            return new(to, text.Length > 70 ? text[..70] + "…" : text, string.Format(Words.Get("hi_name", language), who.Split(' ')[0]) + "\n\n" + text + "\n\n" + Words.Get("regards", language) + ",\n");
        }
        var first = words[0].TrimEnd(',', ':', '.', '?', '!');
        throw new InvalidOperationException($"I don’t know {first}’s email address. Type “remember that {first}’s email is name@example.com” once, then ask again.");
    }

    public async Task<string> Read(string query, Lang lang, CancellationToken token)
    {
        var mails = await box.List(query.Length > 0 ? query : "in:inbox newer_than:14d", 15, token);
        if (mails.Count == 0) return Words.Get("mail_empty", lang);
        var overview = ai != null ? await ai.Overview(mails, lang, token) : Inbox.Rules(mails, lang);
        return (box.IsDemo ? box.Name + "\n\n" : "") + Inbox.Render(overview, mails, lang);
    }

    public async Task<(Mail Mail, Draft Draft)> Reply(string request, CancellationToken token)
    {
        var mails = await box.List("in:inbox newer_than:30d", 25, token);
        Mail? target;
        if (ai != null)
        {
            var id = await ai.PickMail(mails, request, token);
            target = mails.FirstOrDefault(m => m.Id == id);
        }
        else
        {
            // Without AI, the sender's name has to be in the request.
            target = mails.FirstOrDefault(m => m.Sender.Split(' ').FirstOrDefault() is { Length: > 2 } first &&
                Regex.IsMatch(request, @"\b" + Regex.Escape(first) + @"\b", RegexOptions.IgnoreCase));
        }
        if (target == null) throw new InvalidOperationException("I couldn’t tell which message to answer. Say the sender’s name as it appears in your inbox.");
        var mail = await box.Get(target.Id, token);
        var language = Langs.Detect(mail.Subject + " " + (mail.Body.Length > 0 ? mail.Body : mail.Snippet));
        if (ai != null) return (mail, await ai.DraftReply(mail, request, "Professional", language, token, Memories.Context(memories, request + " " + mail.Sender + " " + mail.Subject)));
        var draft = Inbox.TemplateReply(mail, language);
        var says = Says.Match(request);
        if (!says.Success) return (mail, draft);
        var name = mail.Sender.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        return (mail, draft with { Body = string.Format(Words.Get("hi_name", language), name) + "\n\n" + says.Groups["x"].Value.Trim() + "\n\n" + Words.Get("regards", language) + ",\n" });
    }

    // An AI proposal such as "Reply to Rahul saying 5 pm works".
    public static Plan? Suggestion(string proposal) => !proposal.Trim().Contains('\n') && Regex.IsMatch(proposal.Trim(), @"^reply to \S", RegexOptions.IgnoreCase) ? ReplyPlan(Planner.Clean(proposal)) : null;

    public static Plan ReadPlan(string query) => new(Job.MailRead, query, query.Length > 0 ? "Search your email and show an overview.\n\n" + query : "Read your recent inbox and show what needs attention. Nothing is changed or sent.");
    public static Plan ReplyPlan(string request) => IsNew(request)
        ? new(Job.MailDraft, request, "Prepare a new email. You’ll see the exact address and text and approve them separately before anything is sent.\n\n" + request)
        : new(Job.MailDraft, request, "Find the message and prepare a reply. You’ll see the exact email and approve it separately before anything is sent.\n\n" + request);
    public Plan SendPlan(Draft draft)
    {
        Outbox.Validate(draft);
        return new(Job.MailSend, draft.To, (box.IsDemo ? "Demo inbox: nothing will really be sent.\n\n" : "This is exactly what will be sent from your Gmail account.\n\n") +
            $"To: {string.Join(", ", Outbox.Recipients(draft.To))}\nSubject: {draft.Subject}\n\n{draft.Body}", box.Name) { Draft = draft };
    }
}
