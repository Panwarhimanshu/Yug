using System.Windows.Threading;

namespace Yug;

// Work shared by the PC window and the phone app: runs approved plans, keeps reminders
// and tells the phone when something needs the owner.
public partial class MainWindow
{
    readonly DispatcherTimer deskTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    HashSet<string>? mailSeen;   // null until the first look, so old mail never raises alerts
    long nextMailCheck;
    bool checkingMail;

    MailDesk Desk() => CurrentMailbox() is IMailbox box
        ? new MailDesk(box, AiAllowed ? Ai : null, Yug.Owner.LoadMemories())
        : throw new InvalidOperationException("Email isn’t connected. Open the Email tab in Yug on the PC to connect Gmail.");

    // Runs one approved plan. The outcome may carry a next step, which needs its own approval.
    async Task<Outcome> Perform(Plan plan, CancellationToken ct)
    {
        var done = await PerformOne(plan, ct);
        if (Day.Entry(plan) is string entry && !(plan.Kind == Job.MailSend && CurrentMailbox()?.IsDemo == true)) AddDone(entry);
        return done;
    }
    async Task<Outcome> PerformOne(Plan plan, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        switch (plan.Kind)
        {
            case Job.Batch:
                var log = new System.Text.StringBuilder();
                for (int i = 0; i < plan.Steps!.Count; i++)
                {
                    var step = plan.Steps[i];
                    try { log.Append(i + 1).Append(". ").AppendLine(step.Title.TrimEnd('?')).AppendLine((await Perform(step, ct)).Text).AppendLine(); }
                    catch (Exception err) when (!ct.IsCancellationRequested)
                    {
                        int left = plan.Steps.Count - i - 1;
                        return new(log.Append(i + 1).Append(". ").Append(step.Title.TrimEnd('?')).Append(" — not done: ").Append(err.Message)
                            .Append(left > 0 ? $"\n\nI stopped here. {left} later step(s) were not started." : "").ToString());
                    }
                }
                return new(log.ToString().TrimEnd());
            case Job.Remind:
                var reminder = plan.Reminder!;
                if (reminder.At <= DateTimeOffset.Now) throw new InvalidOperationException("That time has already passed. Set a later one.");
                Yug.Owner.SaveReminders([.. Yug.Owner.LoadReminders(), reminder]);
                return new($"Reminder set for {reminder.At:dddd d MMMM, h:mm tt}.\n\n{reminder.Text}");
            case Job.Reminders:
                var list = Yug.Owner.LoadReminders().OrderBy(r => r.At).ToList();
                return new(list.Count == 0 ? "You have no reminders." : string.Join("\n", list.Select(r => $"{r.At:ddd d MMM, h:mm tt}  {r.Text}")));
            case Job.ClearReminders:
                Yug.Owner.SaveReminders([]);
                return new("All reminders deleted.");
            case Job.MailRead:
                return new(await Desk().Read(plan.Target, lang, ct));
            case Job.MailDraft:
                var desk = Desk();
                if (MailDesk.IsNew(plan.Target))
                {
                    var letter = await desk.Write(plan.Target, ct);
                    return new($"An email to {letter.To} is ready. Nothing has been sent.\n\n{letter.Body}", desk.SendPlan(letter));
                }
                var (mail, reply) = await desk.Reply(plan.Target, ct);
                return new($"Reply to {mail.Sender} about “{mail.Subject}” is ready. Nothing has been sent.\n\n{reply.Body}", desk.SendPlan(reply));
            case Job.MailSend:
                var box = CurrentMailbox();
                if (box == null || box.Name != plan.Data) throw new InvalidOperationException("The email account changed since you reviewed this. Prepare the reply again.");
                await box.Send(plan.Draft!, ct);
                return new(box.IsDemo ? "Demo inbox: nothing was really sent." : "Sent to " + plan.Draft!.To + ".");
            case Job.Call:
                if (phone?.Portal.Notifies != true) throw new InvalidOperationException("Yug calls through your phone. Turn on Phone & devices, pair the phone and turn on notifications there first.");
                await phone.Portal.Alert(new Alert("Call " + plan.Target, plan.Data) { Tel = plan.Data });
                return new($"Sent to your phone. Open the notification and tap Call.\n\n{plan.Target}\n{plan.Data}");
            case Job.SaveContact:
                Yug.Owner.SaveContacts([.. Yug.Owner.LoadContacts().Where(c => !c.Name.Equals(plan.Target, StringComparison.OrdinalIgnoreCase)), new Contact(plan.Target, plan.Data)]);
                return new($"Saved. You can now say “Yug, call {plan.Target}”.");
            case Job.DeleteContact:
                var people = Yug.Owner.LoadContacts();
                if (people.RemoveAll(c => c.Name.Equals(plan.Target, StringComparison.OrdinalIgnoreCase)) == 0) throw new InvalidOperationException("No contact has that name.");
                Yug.Owner.SaveContacts(people);
                return new("Contact deleted.");
            case Job.Remember or Job.Recall or Job.Forget or Job.Focus or Job.EndFocus or Job.Log or Job.Wrap or Job.Weekly or Job.Prep or Job.Clip:
                return await PerformDay(plan, ct);
            case Job.Find when plan.Files is FileQuery files:
                var (hits, note) = await Task.Run(() => Actions.FindFiles(files, ct), ct);
                return new(note + (hits.Count > 0 ? "\n\n" + string.Join("\n\n", hits.Select(f => $"{System.IO.Path.GetFileName(f.Path)}\n{f.Modified:d MMM yyyy, h:mm tt}  •  {System.IO.Path.GetDirectoryName(f.Path)}")) : ""),
                    hits.Count > 0 ? new Plan(Job.ShowFile, hits[0].Path, "Open its folder in File Explorer with the file selected. The file itself isn’t opened.\n\n" + hits[0].Path) : null)
                    { Spoken = hits.Count > 0 ? $"{note} The newest is {System.IO.Path.GetFileNameWithoutExtension(hits[0].Path)}." : note };
            default:
                return new(await Actions.Run(plan, ct));
        }
    }

    // ---- Phone app ----
    // Turns what was typed or dictated on the phone into a plan, like Handle does on the PC.
    Plan? PrepareMobile(string mode, string text) => Dispatcher.Invoke(() =>
    {
        if (mode == "ai") return Yug.Owner.HasKey ? Assistant.Review(text) : null;
        lang = ReplyLang;
        var intent = Intents.Route(text, Actions.Planner.Local);
        return intent.Kind switch
        {
            Want.Local => Actions.Planner.Local(text) is Plan found ? found.Kind == Job.Clip ? throw new ArgumentException("The clipboard helper works on the PC, with text copied there.") : Complete(found) : null,
            Want.MailOverview => MailDesk.ReadPlan(""),
            Want.MailSearch => MailDesk.ReadPlan(intent.Detail),
            Want.MailDraft => MailDesk.ReplyPlan(text),
            Want.MeetingStart or Want.MeetingStop => throw new ArgumentException("Meetings are recorded on the PC. Open the Meetings tab there."),
            Want.SwitchLanguage => throw new ArgumentException("Yug answers in the language you use. You can fix one language in Settings on the PC."),
            _ when !AiAllowed && Memories.Answer(text, Yug.Owner.LoadMemories()) is Plan known => known,
            _ => Yug.Owner.HasKey ? Assistant.Review(text) : null
        };
    });

    async Task<Outcome> RunMobile(Plan plan, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Yug.Owner.Check();
        return await Dispatcher.InvokeAsync(async () =>
        {
            if (plan.Kind != Job.Ask) return await Perform(plan, ct) is var made && made.Next?.Kind == Job.ShowFile ? made with { Next = null } : made;   // the folder would open on the PC
            if (AiAllowed && Ai is OpenAi ai)
            {
                var reply = await ai.Chat([], plan.Target, lang, ct, Known(plan.Target));
                return new Outcome(reply.Answer, Suggested(reply.Proposal));
            }
            var answer = await Assistant.Ask(ApiClient, Yug.Owner.Read(), plan.Target, ct);
            return new Outcome(answer.Answer, Suggested(answer.Proposal));
        }, DispatcherPriority.Normal, ct).Task.Unwrap();
    }
    // Questions skip the approval only if the owner allowed OpenAI in Settings, as on the PC.
    bool AnswersAtOnce(Plan plan) => plan.Kind == Job.Ask && AiAllowed;

    static Plan? Suggested(string proposal)
    {
        try { return Actions.Planner.Suggestion(proposal) ?? MailDesk.Suggestion(proposal); }
        catch (ArgumentException) { return null; }
    }

    // ---- Reminders and email alerts ----
    void CheckDesk(object? s, EventArgs e)
    {
        CheckReminders();
        _ = CheckDay();
        if (phone?.Portal.Notifies == true && Environment.TickCount64 >= nextMailCheck && !checkingMail) _ = WatchMail(phone.Portal);
    }

    // Each reminder is announced aloud here and sent to the phones 10 minutes before, 5 minutes
    // before and at its time. It stays saved until it has also been shown in the window.
    void CheckReminders()
    {
        if (!Yug.Owner.Installed) return;
        try
        {
            var now = DateTimeOffset.Now;
            var all = Yug.Owner.LoadReminders();
            // In focus mode the early warnings are skipped; a reminder at its exact time still comes.
            var fresh = all.Where(r => r.Stage(now) > r.Told && (!Focusing || r.Stage(now) == 3)).ToList();
            var over = unlocked ? all.Where(r => r.At <= now).ToList() : [];
            if (fresh.Count == 0 && over.Count == 0) return;
            Yug.Owner.SaveReminders(all.Except(over).Select(r => r with { Told = Math.Max(r.Told, r.Stage(now)) }).ToList());
            foreach (var r in over.Except(fresh)) AddTurn(false, $"{Words.Get("reminder", ReplyLang)} ({r.At:h:mm tt}): {r.Text}");
            foreach (var r in fresh)
            {
                var text = r.Announce(now, ReplyLang);
                _ = phone?.Portal.Alert(new Alert(Words.Get("reminder", ReplyLang), text) { Id = r.Id, Speak = true });
                if (unlocked) AddTurn(false, text);
            }
            _ = Announce(fresh, now);
        }
        catch (Exception err) { if (unlocked) Warning("Reminders can’t be read: " + err.Message); }
    }

    async Task Announce(List<Reminder> due, DateTimeOffset now)
    {
        foreach (var r in due)
        {
            System.Media.SystemSounds.Exclamation.Play();
            var l = ReplyLang;
            // With Windows locked someone else may be near the PC, so the details stay private.
            var text = windowsLocked ? "You have a reminder. Unlock your PC to see it." : r.Announce(now, l);
            tray?.ShowBalloonTip(10000, "Yug", text, System.Windows.Forms.ToolTipIcon.Info);
            await Task.Delay(700);
            if (await Speak(text, windowsLocked ? Lang.En : l)) continue;
            int minutes = (int)Math.Ceiling((r.At - now).TotalMinutes);
            await Speak(minutes > 0 ? $"You have a reminder in {minutes} minutes." : "You have a reminder now.", Lang.En);
        }
    }
    bool windowsLocked;

    // Yug has to stay open for voice, phones and reminders, so closing the window only hides it.
    bool StaysOpen => ears != null || WantsEars || phone != null || HasReminders || Focusing;
    static bool HasReminders { get { try { return Yug.Owner.Installed && Yug.Owner.LoadReminders().Count > 0; } catch (Exception) { return false; } } }

    async Task WatchMail(Portal portal)
    {
        checkingMail = true;
        nextMailCheck = Environment.TickCount64 + 180000;
        try
        {
            if (CurrentMailbox() is not IMailbox { IsDemo: false } box) return;
            var mails = await box.List("in:inbox is:unread newer_than:1d", 20, CancellationToken.None);
            var before = mailSeen;
            mailSeen = [.. before ?? [], .. mails.Select(m => m.Id)];
            if (before == null) return;
            foreach (var m in Inbox.NeedsYou(mails.Where(m => !before.Contains(m.Id)).ToList()).Take(5))
            {
                var alert = new Alert(m.Sender, m.Subject, $"Reply to {m.Sender} about “{m.Subject}” saying ");
                if (Focusing) held.Add(alert); else await portal.Alert(alert);
            }
        }
        catch (Exception) { /* Offline or signed out: try again at the next check. */ }
        finally { checkingMail = false; }
    }
}
