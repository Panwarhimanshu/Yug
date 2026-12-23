using System.IO;
using System.Windows;

namespace Yug;

// Memory, focus mode, the 6 PM wrap-up, the weekly report and notes just before a call.
public partial class MainWindow
{
    DateTimeOffset focusUntil;              // focus mode is on until then
    readonly List<Alert> held = [];         // email alerts kept back during focus mode
    readonly List<string> later = [];       // told while Yug was locked; shown in the window once it is unlocked
    readonly HashSet<string> prepped = [];
    List<CalendarEvent> soon = [];
    long nextCalendar;
    bool calendarOff, telling;
    bool Focusing => focusUntil > DateTimeOffset.Now;

    // Fills in what only this PC knows: exact memories to delete, who "my manager" is, and phone numbers.
    static Plan Complete(Plan plan)
    {
        var memories = Yug.Owner.LoadMemories();
        var people = Yug.Owner.LoadContacts();
        return Contacts.Resolve(Memories.Person(Memories.Resolve(plan, memories, Yug.Owner.LoadDone().Count), memories, people), people);
    }

    static string Known(string text) { try { return Memories.Context(Yug.Owner.LoadMemories(), text); } catch (Exception) { return ""; } }

    static void AddDone(string text)
    {
        if (!Directory.Exists(Yug.Owner.Root)) return;
        var now = DateTimeOffset.Now;
        Yug.Owner.SaveDone([.. Yug.Owner.LoadDone().Where(d => d.At > now.AddDays(-60)).TakeLast(1999), new Done(now, text)]);
    }

    static List<MeetingNote> MeetingNotes()
    {
        var root = Path.Combine(Yug.Owner.Root, "meetings");
        var notes = new List<MeetingNote>();
        if (!Directory.Exists(root)) return notes;
        foreach (var dir in Directory.GetDirectories(root).OrderDescending().Take(60))
        {
            var minutes = Path.Combine(dir, "minutes.md"); var transcript = Path.Combine(dir, "transcript.txt");
            if (!File.Exists(minutes) || !DateTime.TryParseExact(Path.GetFileName(dir), "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.None, out var when)) continue;
            notes.Add(Day.Read(when, File.ReadAllText(minutes), File.Exists(transcript) ? File.ReadAllText(transcript) : ""));
        }
        return notes;
    }

    // Null when Google Calendar isn't connected.
    async Task<List<CalendarEvent>?> CalendarEvents(DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        if (calendarOff || !Yug.Owner.HasGmail || !Config.GmailConfigured) return null;
        try { return await GoogleCalendar.Events(Net, await GmailAccess(ct), from, to, ct); }
        catch (UnauthorizedAccessException) { calendarOff = true; return null; }
    }
    async Task<IReadOnlyList<Mail>> MailWaiting(CancellationToken ct)
    {
        try { return CurrentMailbox() is IMailbox { IsDemo: false } box ? Inbox.NeedsYou(await box.List("in:inbox is:unread newer_than:3d", 20, ct)) : []; }
        catch (Exception) when (!ct.IsCancellationRequested) { return []; }
    }
    async Task<(string Text, string Spoken, bool Empty)> WrapUp(CancellationToken ct)
    {
        var now = DateTimeOffset.Now;
        var tomorrow = new DateTimeOffset(now.Date.AddDays(1));
        List<CalendarEvent>? events = null;
        try { events = await CalendarEvents(tomorrow, tomorrow.AddDays(1), ct); } catch (Exception) when (!ct.IsCancellationRequested) { /* offline */ }
        return Day.WrapUp(now, Yug.Owner.LoadDone(), Yug.Owner.LoadReminders(), MeetingNotes(), await MailWaiting(ct), events ?? []);
    }

    async Task<Outcome> PerformDay(Plan plan, CancellationToken ct)
    {
        var now = DateTimeOffset.Now;
        switch (plan.Kind)
        {
            case Job.Remember:
                Yug.Owner.SaveMemories(Memories.Add(Yug.Owner.LoadMemories(), plan.Target, now));
                return new("I’ll remember: " + plan.Target) { Spoken = Words.Get("remembered", lang) };
            case Job.Recall:
                var found = Memories.Find(Yug.Owner.LoadMemories(), plan.Target);
                if (found.Count == 0) return new(plan.Target.Length > 0 ? $"You haven’t told me anything about {plan.Target} yet." : "You haven’t asked me to remember anything yet. Say “remember that …”.");
                return new(Memories.List(found)) { Spoken = string.Join(". ", found.Take(3).Select(m => m.Text)) + (found.Count > 3 ? $". And {found.Count - 3} more on the screen." : ".") };
            case Job.Forget:
                var ids = plan.Data.Split(',').ToHashSet();
                Yug.Owner.SaveMemories(Yug.Owner.LoadMemories().Where(m => !ids.Contains(m.Id)).ToList());
                if (plan.Target.Length == 0) Yug.Owner.SaveDone([]);
                return new("Forgotten.");
            case Job.Focus:
                focusUntil = now.AddMinutes(int.Parse(plan.Target));
                ShowTray();
                return new($"Focus mode is on until {focusUntil:h:mm tt}. I’ll hold email alerts and early reminder warnings.");
            case Job.EndFocus:
                if (!Focusing) return new("Focus mode isn’t on.");
                return new(EndFocus());
            case Job.Log:
                return new("Logged as finished: " + plan.Target) { Spoken = Words.Get("logged", lang) };   // saved by Perform
            case Job.Wrap:
                var (text, spoken, _) = await WrapUp(ct);
                return new(text) { Spoken = spoken };
            case Job.Weekly:
                var monday = now.Date.AddDays(-(((int)now.DayOfWeek + 6) % 7));
                var missing = new List<string>();
                var done = Yug.Owner.LoadDone();
                try
                {
                    if (CurrentMailbox() is IMailbox { IsDemo: false } box)
                        done = [.. done.Where(d => !d.Text.StartsWith("Sent “")), .. (await box.List($"in:sent after:{monday:yyyy/MM/dd}", 40, ct)).Select(m => new Done(m.Date, $"Sent “{m.Subject}” to {m.To}"))];
                    else missing.Add("Gmail");
                }
                catch (Exception) when (!ct.IsCancellationRequested) { missing.Add("Gmail (couldn’t be read)"); }
                List<CalendarEvent>? events = null;
                try { events = await CalendarEvents(now, now.AddDays(8), ct); } catch (Exception) when (!ct.IsCancellationRequested) { }
                if (events == null) missing.Add("Google Calendar");
                missing.AddRange(["CRM", "K Apply"]);
                var report = Day.Report(now, done, Yug.Owner.LoadReminders(), MeetingNotes(), events ?? [], missing);
                return new(report, Actions.Planner.NewNote(report, "Weekly-report")) { Spoken = "Your weekly report draft is ready. Check it before you use it." };
            case Job.Prep:
                CalendarEvent? next = null;
                try { next = (await CalendarEvents(now, now.AddDays(2), ct))?.FirstOrDefault(e => plan.Target.Length == 0 || Memories.Matches(e.Title + " " + string.Join(" ", e.People), Memories.Keys(plan.Target)) > 0); } catch (Exception) when (!ct.IsCancellationRequested) { }
                var about = Yug.Owner.LoadReminders().Where(r => r.At > now && Day.IsCall(r.Text)).MinBy(r => r.At);
                var title = next?.Title ?? (plan.Target.Length > 0 ? "Call with " + plan.Target : about?.Text) ?? throw new InvalidOperationException("I don’t know which call you mean. Say who it is with, for example “prep me for my call with Rahul”.");
                return new(Day.PrepNote(title, next?.People ?? [], Yug.Owner.LoadMemories(), MeetingNotes(), done: Yug.Owner.LoadDone()) ?? $"I have no notes about {title} yet.");
            case Job.Clip:
                if (!AiAllowed || Ai is not OpenAi ai) throw new InvalidOperationException(Words.Get("need_ai", lang));
                var made = await ai.Rewrite(plan.Target, plan.Data, ct);
                if (made.Trim().Length == 0) throw new InvalidOperationException("OpenAI returned no text. Try again.");
                bool copied = true;
                try { Clipboard.SetDataObject(made, true); } catch (System.Runtime.InteropServices.COMException) { copied = false; }
                return new(made + (copied ? "\n\n(Copied. Paste it with Ctrl + V.)" : "\n\n(Couldn’t copy it. Select the text above instead.)"));
            default: throw new InvalidOperationException("Unsupported action.");
        }
    }

    static Plan Copied(Plan plan)
    {
        if (plan.Kind != Job.Clip) return plan;
        string text;
        try { text = Clipboard.GetText(); }
        catch (System.Runtime.InteropServices.COMException) { throw new ArgumentException("Another app is using the clipboard. Try again."); }
        return Yug.Clip.WithText(plan, text);
    }

    // A request that needs no approval: the answer appears in the conversation and is read aloud.
    async Task RunNow(Plan plan, string text)
    {
        AddTurn(true, text); Entry.Text = "";
        thinking = true;
        var token = session.Token;
        SetStatus("Working…", "#8264E7");
        try
        {
            var result = await Perform(plan, token);
            if (token.IsCancellationRequested) return;
            SetStatus(null);
            AddTurn(false, result.Text, result.Next);
            await Say(result.Spoken ?? result.Text);
        }
        catch (Exception err) when (!token.IsCancellationRequested) { SetStatus(null); AddTurn(false, err.Message); await Say(err.Message, Lang.En); }
        finally { thinking = false; }
    }

    // ---- On its own: end of focus, 6 PM and two minutes before a call ----
    string EndFocus()
    {
        focusUntil = default;
        var mails = held.ToList();
        held.Clear();
        foreach (var a in mails) _ = phone?.Portal.Alert(a);
        return mails.Count == 0 ? "Focus mode is off. Nothing came in." : $"Focus mode is off. {mails.Count} email{(mails.Count == 1 ? " needs" : "s need")} you:\n" + string.Join("\n", mails.Select(a => $"• {a.Title}: {a.Body}"));
    }

    async Task CheckDay()
    {
        if (!Yug.Owner.Installed || telling) return;
        telling = true;
        try
        {
            if (unlocked && later.Count > 0) { foreach (var text in later) AddTurn(false, text); later.Clear(); }
            if (focusUntil != default && !Focusing)
            {
                var ended = EndFocus();
                await Tell("Focus mode", ended, ended.Split('\n')[0].TrimEnd(':') + (ended.Contains('\n') ? "." : ""), toPhone: false);
            }
            await CheckCalls();
            var now = DateTimeOffset.Now;
            var today = now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            if (Prefs.Current.WrapUp && now.Hour is 18 or 19 && Prefs.Current.LastWrap != today && !Focusing)
            {
                Prefs.Current.LastWrap = today;
                Prefs.Current.Save();
                var (text, spoken, empty) = await WrapUp(CancellationToken.None);
                if (!empty) await Tell("Your day", text, spoken);
            }
        }
        catch (Exception err) { if (unlocked) Warning("Yug couldn’t prepare your day: " + err.Message); }
        finally { telling = false; }
    }

    async Task CheckCalls()
    {
        var now = DateTimeOffset.Now;
        if (Environment.TickCount64 >= nextCalendar)
        {
            nextCalendar = Environment.TickCount64 + 300000;
            try { soon = await CalendarEvents(now, now.AddMinutes(20), CancellationToken.None) ?? []; } catch (Exception) { /* offline; keep the last list */ }
        }
        var due = soon.Select(e => (e.Id, e.Title, At: e.Start, e.People, Event: true))
            .Concat(Yug.Owner.LoadReminders().Where(r => Day.IsCall(r.Text)).Select(r => (r.Id, Title: r.Text, r.At, People: (IReadOnlyList<string>)[], Event: false)))
            .Where(c => c.At > now && c.At - now <= TimeSpan.FromSeconds(135) && !prepped.Contains(c.Id)).ToList();
        foreach (var c in due)
        {
            prepped.Add(c.Id);
            if (Day.PrepNote(c.Title, c.People, Yug.Owner.LoadMemories(), MeetingNotes(), Yug.Owner.LoadDone()) is not string note) continue;
            await Tell("In 2 minutes: " + c.Title, note, $"{c.Title} in two minutes. Your notes are ready.");
        }
    }

    // Notifies the phones and the PC, shows it in the window and says it aloud.
    async Task Tell(string title, string text, string spoken, bool toPhone = true)
    {
        if (toPhone) _ = phone?.Portal.Alert(new Alert(title, text));
        if (unlocked) AddTurn(false, text); else later.Add(text);
        System.Media.SystemSounds.Exclamation.Play();
        // With Windows locked someone else may be near the PC, so the details stay private.
        var shown = windowsLocked ? "Yug has something for you. Unlock your PC to see it." : spoken;
        tray?.ShowBalloonTip(10000, "Yug", shown, System.Windows.Forms.ToolTipIcon.Info);
        await Task.Delay(700);
        await Speak(shown, windowsLocked ? Lang.En : ReplyLang);
    }

    void WrapChoiceClick(object s, RoutedEventArgs e)
    {
        Prefs.Current.WrapUp = WrapChoice.IsChecked == true;
        Prefs.Current.Save();
    }
    void ShowMemoriesClick(object s, RoutedEventArgs e) { if (FromSettings()) _ = Handle("What do you remember?", false); }
    void ForgetAllClick(object s, RoutedEventArgs e)
    {
        try { var plan = Complete(new(Job.Forget, "", "")); if (FromSettings()) Confirm(plan); }
        catch (ArgumentException err) { PanelNote(err.Message); }
    }
}
