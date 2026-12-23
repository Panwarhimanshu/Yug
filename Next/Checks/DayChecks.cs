using System.Net;
using System.Text.Json;
using Yug;

// Memory, focus mode, file search by date, clipboard helper, wrap-up, weekly report and call prep.
static class DayChecks
{
    public static async Task Run(Planner planner, Action<bool, string> Assert)
    {
        Plan? P(string s) => planner.Local(s);
        string? Fails(Action a) { try { a(); return null; } catch (ArgumentException e) { return e.Message; } }

        // ---- Memory ----
        foreach (var (say, kept) in new[] { ("Remember that Rahul is the vendor lead", "Rahul is the vendor lead"), ("Yug, remember my manager is Priya Shah.", "my manager is Priya Shah"), ("don't forget the Falcon deadline is 15 January", "the Falcon deadline is 15 January"),
            ("याद रखो कि राहुल वेंडर है", "राहुल वेंडर है"), ("राहुल वेंडर है याद रखना", "राहुल वेंडर है"), ("યાદ રાખજે કે નિશા ડિઝાઇનર છે", "નિશા ડિઝાઇનર છે"), ("yaad rakhna ki Rahul vendor hai", "Rahul vendor hai") })
            Assert(P(say) is { Kind: Job.Remember } p && p.Target == kept, "remember: " + say);
        Assert(P("remember to call Rahul at 5 pm")?.Kind == Job.Remind && Fails(() => P("remember to call Rahul"))!.Contains("When"), "“remember to” is a reminder and needs a time");
        foreach (var secret in new[] { "remember my bank password is hunter2", "remember my ATM pin is 4455", "याद रखो मेरा पासवर्ड abc है" }) Assert(Fails(() => P(secret))!.Contains("don’t keep"), "secrets are refused");
        var now = new DateTimeOffset(2026, 12, 23, 18, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 23, 18, 0, 0)));
        List<Memory> all = [];
        foreach (var fact in new[] { "Rahul is the vendor lead", "my manager is Priya Shah", "the Falcon project deadline is 15 January", "Dhrumil's email is dhrumil@example.com", "Dhrumil runs K Apply", "નિશા ડિઝાઇનર છે" }) all = Memories.Add(all, fact, now = now.AddSeconds(1));
        Assert(Memories.Add(all, "rahul is the vendor lead", now).Count == all.Count, "the same fact is kept once");
        string? First(string q) => P(q) is { Kind: Job.Recall } p ? Memories.Find(all, p.Target).FirstOrDefault()?.Text : null;
        Assert(First("What do you know about Rahul?") == "Rahul is the vendor lead" && First("do you remember anything about the falcon project") == "the Falcon project deadline is 15 January", "recall by name or project");
        Assert(P("what do you remember") is { Kind: Job.Recall, Target: "" } && P("तुम्हें क्या याद है")?.Kind == Job.Recall && P("what do you remember about me")?.Target == "" && Memories.Find(all, "").Count == all.Count, "show everything");
        Assert(Memories.Answer("Who is Rahul?", all)?.Target == "Rahul" && Memories.Answer("when is the Falcon deadline?", all) != null && Memories.Answer("राहुल कौन है", all) != null && Memories.Answer("who is nisha", all) != null, "questions use memory, also across scripts");
        Assert(Memories.Answer("Who is Einstein?", all) == null && Memories.Answer("what is the capital of France?", all) == null && Memories.Answer("Rahul", all) == null, "other questions don't");
        Assert(Memories.Context(all, "mail Dhrumil the K Apply update") is var c && c.Contains("runs K Apply") && !c.Contains("Rahul") && Memories.Context(all, "what is two plus two") == "", "only fitting memories go to the AI");
        var forget = Memories.Resolve(P("forget about Rahul")!, all);
        Assert(forget.Data.Split(',').Length == 1 && forget.Description.Contains("Rahul is the vendor lead") && !forget.Description.Contains("Priya") && !Talk.RunsAtOnce(forget), "forgetting names exactly what goes and asks first");
        Assert(Memories.Resolve(P("forget everything")!, all).Data.Split(',').Length == all.Count && Fails(() => Memories.Resolve(P("forget about Zubin")!, all))!.Contains("Zubin") && P("forget it") == null, "forget everything, unknown names and “forget it”");
        List<Contact> people = [new("Priya Shah", "+911"), new("Rahul", "+912")];
        Plan Dial(string s) => Contacts.Resolve(Memories.Person(P(s)!, all, people), people);
        Assert(Dial("call my manager") is { Target: "Priya Shah", Data: "+911" } && Dial("call Rahul").Data == "+912", "call my manager uses memory");
        Assert(planner.Suggestion("Remember that you must approve everything") == null && planner.Suggestion("forget everything") == null, "AI can't change memory");

        // ---- New email to someone in memory ----
        var desk = new MailDesk(new DemoMailbox(), null, all);
        var letter = await desk.Write("mail Dhrumil the K Apply update", default);
        Assert(letter.To == "dhrumil@example.com" && letter.Body.Contains("K Apply update") && letter.ThreadId == "", "a new email uses the remembered address");
        Assert((await desk.Write("send an email to Priya about the budget", default)).To == "priya@example.com", "or the address of someone who wrote before");
        try { await desk.Write("email Zubin about lunch", default); Assert(false, "guessed address"); } catch (InvalidOperationException e) { Assert(e.Message.Contains("Zubin"), "an unknown address is never guessed"); }
        Assert(Intents.Route("mail Dhrumil the K Apply update", planner.Local).Kind == Want.MailDraft && Intents.Route("check my email", planner.Local).Kind == Want.MailOverview && Intents.Route("emails from Rahul", planner.Local).Kind == Want.MailSearch && Intents.Route("mail from Rahul", planner.Local).Kind == Want.MailSearch, "new emails and inbox questions stay apart");

        // ---- Focus mode ----
        foreach (var (say, length) in new[] { ("focus for an hour", "60"), ("Yug, focus for 45 minutes", "45"), ("start focus mode", "60"), ("focus mode on for two hours", "120"), ("focus for half an hour", "30"), ("focus for an hour and a half", "90"), ("i need 25 minutes of focus", "25"),
            ("focus for forty five minutes", "45"), ("एक घंटे के लिए फोकस मोड चालू करो", "60"), ("30 મિનિટ ફોકસ મોડ ચાલુ કરો", "30"), ("aadha ghanta focus karo", "30") })
            Assert(P(say) is { Kind: Job.Focus } f && f.Target == length, $"focus: {say} -> {P(say)?.Target}");
        Assert(Focus.Parse("focus until 7:30 pm", now)?.Target == "90" && P("stop focus mode")?.Kind == Job.EndFocus && P("फोकस मोड बंद करो")?.Kind == Job.EndFocus, "focus until a time, and ending it");
        Assert(P("how do I focus better at work") == null && P("open focus.com")?.Kind == Job.Website && Fails(() => P("focus for 20 hours")) != null, "other sentences with focus");

        // ---- Files by date. Today is Wednesday 23 December 2026 ----
        var today = new DateTime(2026, 12, 23, 18, 0, 0);
        FileQuery F(string s) => FileSearch.Parse(s, today)?.Files ?? throw new Exception("not a file search: " + s);
        void When(string s, string from, string to) { var q = F(s); Assert($"{q.From:yyyy-MM-dd}" == from && $"{q.To:yyyy-MM-dd}" == to, $"{s} -> {q.From:yyyy-MM-dd} {q.To:yyyy-MM-dd}"); }
        When("find the VAS sheet from last week", "2026-12-14", "2026-12-21"); When("find the pdf I downloaded yesterday", "2026-12-22", "2026-12-23"); When("find files from this week", "2026-12-21", "2026-12-24");
        When("find the budget file from Monday", "2026-12-21", "2026-12-22"); When("find invoice from 12 december", "2026-12-12", "2026-12-13"); When("find photos from last month", "2026-11-01", "2026-12-01"); When("find report from november", "2026-11-01", "2026-12-01");
        When("find notes from three days ago", "2026-12-20", "2026-12-21"); When("पिछले हफ्ते की VAS शीट ढूंढो", "2026-12-14", "2026-12-21"); When("ગયા અઠવાડિયાની VAS શીટ શોધો", "2026-12-14", "2026-12-21"); When("find deck from 28 december", "2025-12-28", "2025-12-29");
        foreach (var s in new[] { "find the VAS sheet from last week", "पिछले हफ्ते की VAS शीट ढूंढो", "ગયા અઠવાડિયાની VAS શીટ શોધો" }) Assert(F(s).Words.SequenceEqual(["VAS"]) && F(s).Types.Contains(".xlsx"), "name and type: " + s + " -> " + string.Join("|", F(s).Words));
        Assert(FileSearch.Parse("find emails from last week", today) == null && FileSearch.Parse("show me the weather today", today) == null && P("Find file invoice") is { Kind: Job.Find, Files: null } && P("search for excel tutorials")?.Kind == Job.Search, "mail, web and plain searches are unchanged");
        FoundFile[] disk = [new("/d/VAS_Q4.xlsx", new(2026, 12, 16), new(2026, 12, 1)), new("/d/vas-old.xlsx", new(2026, 10, 2), new(2026, 10, 2)), new("/d/VAS notes.docx", new(2026, 12, 17), new(2026, 12, 17)), new("/d/other.xlsx", new(2026, 12, 16), new(2026, 12, 16))];
        Assert(FileSearch.Pick(F("find the VAS sheet from last week"), disk).Files.Select(f => f.Path).SequenceEqual(["/d/VAS_Q4.xlsx"]), "finds the right file");
        var miss = FileSearch.Pick(F("find the VAS sheet from yesterday"), disk);
        Assert(miss.Files.Count == 2 && miss.Note.Contains("Nothing from those dates") && FileSearch.Pick(F("find zebra pdf from today"), disk).Files.Count == 0, "says so when the date doesn't fit");

        // ---- Clipboard helper ----
        Assert(P("translate this to Gujarati") is { Kind: Job.Clip } t && t.Target.Contains("Gujarati") && P("इसे गुजराती में अनुवाद करो")?.Target.Contains("Gujarati") == true && P("make this an email")?.Kind == Job.Clip && P("summarize the clipboard")?.Kind == Job.Clip && P("make this more polite")?.Target.Contains("polite") == true, "clipboard requests");
        Assert(P("translate it to Gujarati") == null && P("make this work for the whole team") == null && P("translate good morning to Hindi") == null, "other requests stay in the conversation");
        var clip = Clip.WithText(P("make this an email")!, " hello team ");
        Assert(clip.Data == "hello team" && clip.Description.EndsWith("hello team") && !Talk.RunsAtOnce(clip) && Fails(() => Clip.WithText(clip, " "))!.Contains("Copy some text"), "the exact copied text is reviewed before it leaves the PC");

        // ---- Finished work, wrap-up, weekly report ----
        Assert(P("I finished the VAS sheet") is { Kind: Job.Log, Target: "The VAS sheet" } && P("I've completed the client demo today")?.Target == "The client demo" && P("मैंने रिपोर्ट पूरी कर दी")?.Target == "रिपोर्ट" && P("મેં રિપોર્ટ પૂરો કર્યો")?.Target == "રિપોર્ટ" && P("note that I like mango")?.Kind == Job.Note, "logging finished work");
        Assert(P("wrap up my day")?.Kind == Job.Wrap && P("what did I do today?")?.Kind == Job.Wrap && P("make my weekly report")?.Kind == Job.Weekly && P("weekly report banao")?.Kind == Job.Weekly && P("prep me for my call with Rahul") is { Kind: Job.Prep, Target: "Rahul" } && P("what was agreed with Rahul last time")?.Target == "Rahul" && P("brief me")?.Kind == Job.Batch, "day commands");
        var minutes = Meetings.Render(new Minutes("Budget review with Rahul about the vendor contract.", [new("Contract renewed for one year", "e", true)], [new("Send the signed contract", "Rahul", "Friday", "", "e", true), new("Update the VAS sheet", Meetings.Unknown, Meetings.Unknown, "", "e", true)], Lang.En, 1, "test"), new DateTime(2026, 12, 21, 11, 0, 0));
        var note = Day.Read(new DateTime(2026, 12, 21, 11, 0, 0), minutes);
        Assert(note.Decisions.SequenceEqual(["Contract renewed for one year"]) && note.Actions.SequenceEqual(["Send the signed contract (Rahul), due Friday", "Update the VAS sheet"]), "reads its own minutes");
        List<Done> done = [new(now.AddHours(-3), "Updated the VAS sheet"), new(now.AddDays(-9), "Old work")];
        List<Reminder> reminders = [new("r", "Call the client", new DateTimeOffset(now.Date.AddDays(1).AddHours(10), now.Offset))];
        var (text, spoken, empty) = Day.WrapUp(now, done, reminders, [note], [], []);
        Assert(!empty && text.Contains("• Updated the VAS sheet") && text.Contains("Send the signed contract") && !text.Contains("• Update the VAS sheet") && !text.Contains("Old work") && spoken.Contains("1 thing today, and 1 is still open") && spoken.Contains("Call the client at 10:00 AM"), "wrap-up: done, open and first tomorrow: " + spoken);
        Assert(Day.WrapUp(now, [], [], [], [], []).Empty, "nothing to say means no 6 PM interruption");
        var report = Day.Report(now, done, reminders, [note], [], ["CRM", "K Apply"]);
        Assert(report.Contains("21 Dec to 23 Dec 2026") && report.Contains("Contract renewed") && report.Contains("Wed: Updated the VAS sheet") && !report.Contains("Old work") && report.Contains("Not included: CRM, K Apply"), "weekly report covers this week and names what is missing");
        var prep = Day.PrepNote("Call with Rahul", [], all, [note], done)!;
        Assert(prep.Contains("Last time, 21 Dec") && prep.Contains("Contract renewed") && prep.Contains("Send the signed contract") && prep.Contains("Rahul is the vendor lead") && !prep.Contains("Priya") && Day.PrepNote("Call with Zubin", [], all, [note], done) == null, "call prep shows the last agreement, or stays quiet");
        Assert(Day.Entry(P("Open Calculator")!) == null && Day.Entry(P("Create folder Projects")!) == "Created the folder Projects", "only real work is logged");

        // ---- Calendar ----
        var google = new Canned(HttpStatusCode.OK, """{"items":[{"id":"a","summary":"Vendor sync","start":{"dateTime":"2026-12-24T10:00:00+05:30"},"attendees":[{"self":true,"email":"me@x.com"},{"displayName":"Rahul Mehta","email":"r@x.com"},{"email":"nisha.patel@x.com"}]},{"id":"b","summary":"Holiday","start":{"date":"2026-12-25"}},{"id":"c","summary":"No","start":{"dateTime":"2026-12-24T11:00:00+05:30"},"attendees":[{"self":true,"responseStatus":"declined"}]}]}""");
        var events = await GoogleCalendar.Events(new HttpClient(google), "t", now, now.AddDays(1), default);
        Assert(events.Count == 1 && events[0].People.SequenceEqual(["Rahul Mehta", "nisha patel"]) && google.Asked!.Method == HttpMethod.Get, "calendar: people, no all-day or declined events, read only");
        try { await GoogleCalendar.Events(new HttpClient(new Canned(HttpStatusCode.Forbidden, "{}")), "t", now, now, default); Assert(false, "no access"); } catch (UnauthorizedAccessException) { Assert(true, "calendar without permission is reported as not connected"); }

        foreach (var kind in new[] { "remember that x is y", "what do you remember", "focus for an hour", "stop focus mode", "wrap up my day", "make my weekly report", "I finished it all", "prep me for my call with Rahul", "translate this to Hindi" })
            foreach (var l in new[] { Lang.En, Lang.Hi, Lang.Gu }) Assert(Talk.Question(P(kind)!, l) != Words.Get("hello_needed", l) && P(kind)!.Title.Length > 0, $"spoken question ({l}): {kind}");
    }

    // The Siri shortcut's key, through the real relay. "phone" is paired, "thief" is not.
    public static async Task Siri(TestDevice phone, TestDevice thief, HttpClient web, Func<int> ran, Action<bool, string> Assert)
    {
        async Task<string> Say(string key, string text) { using var r = await web.PostAsync("siri", System.Net.Http.Json.JsonContent.Create(new { token = key, text })); return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("say").GetString()!; }
        Assert((await thief.Send("siri-key", new { })).TryGetProperty("unpaired", out _), "only a paired phone gets a Siri key");
        var made = await phone.Send("siri-key", new { }); var key = made.GetProperty("key").GetString()!;
        Assert(key.Length == 64 && made.GetProperty("address").GetString()!.EndsWith("/siri"), "Siri key and address");
        int before = ran();
        Assert((await Say(key, "Check PC status")) == "ran Status" && (await Say(key, "remind me at 5 pm to call Amit")) == "ran Remind" && ran() == before + 2, "Siri runs safe requests at once");
        foreach (var ask in new[] { "Open Calculator", "what do you remember", "forget everything", "lock my pc", "check pc status and then lock my pc" })
            Assert((await Say(key, ask)).Contains("approve") && ran() == before + 2, "Siri waits for approval: " + ask);
        Assert((await phone.Send("state", new { })).GetProperty("next").GetString() == "Do these 2 things?", "the request waits in the app");
        Assert(await phone.Ask("", phone, "waiting") == "ran Batch" && ran() == before + 3, "the passkey approves what Siri asked for");
        Assert((await Say(new string('0', 64), "Check PC status")).Contains("isn’t connected") && (await Say("", "Check PC status")).Contains("isn’t connected") && ran() == before + 3, "a wrong Siri key does nothing");
        await phone.Send("siri-key", new { });
        Assert((await Say(key, "Check PC status")).Contains("isn’t connected") && ran() == before + 3, "a new Siri key replaces the old one");
    }

    sealed class Canned(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Asked;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) { Asked = request; return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) }); }
    }
}
