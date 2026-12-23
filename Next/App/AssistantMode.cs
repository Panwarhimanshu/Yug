using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Yug;

// The assistant conversation: one place where typed or spoken requests are routed to
// PC actions, email, meetings or a chat answer, in English, Hindi or Gujarati.
public partial class MainWindow
{
    enum Tab { Home, Mail, Meet, Settings }
    Tab tab;
    Lang lang = Lang.En;
    bool thinking;
    readonly List<Turn> history = new();
    CancellationTokenSource? hearing;
    static readonly HttpClient Net = new() { Timeout = TimeSpan.FromMinutes(5) };

    static bool AiAllowed => Config.HasOpenAi && Prefs.Current.AllowOpenAi;
    static OpenAi? Ai => Config.OpenAiKey is string key ? new OpenAi(Net, key) : null;

    void InitAssistant()
    {
        Mouth.SpeakingChanged += on => Dispatcher.BeginInvoke(() =>
        {
            if (on) SetStatus("Speaking…", "#0069DD", true);
            else if (StatusText.Text == "Speaking…") SetStatus(null);
        });
    }

    // ---- Navigation ----
    void NavClick(object sender, RoutedEventArgs e) =>
        ShowTab(sender == NavMail ? Tab.Mail : sender == NavMeet ? Tab.Meet : sender == NavSettings ? Tab.Settings : Tab.Home);

    void ShowTab(Tab next)
    {
        if (!unlocked) next = Tab.Home;
        tab = next;
        Scroll.Visibility = ShowIf(next == Tab.Home);
        PanelScroll.Visibility = ShowIf(next != Tab.Home);
        MailPanel.Visibility = ShowIf(next == Tab.Mail);
        MeetingPanel.Visibility = ShowIf(next == Tab.Meet);
        SettingsPanel.Visibility = ShowIf(next == Tab.Settings);
        PanelNote("");
        foreach (var (b, t) in new[] { (NavHome, Tab.Home), (NavMail, Tab.Mail), (NavMeet, Tab.Meet), (NavSettings, Tab.Settings) })
        {
            bool on = t == next;
            b.Background = on ? (Brush)FindResource("Raised") : Brushes.Transparent;
            b.Foreground = on ? Brushes.White : (Brush)FindResource("Muted");
            b.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }
        if (next == Tab.Mail) RefreshMail();
        else if (next == Tab.Meet) RefreshMeetings();
        else if (next == Tab.Settings) RefreshSettings();
        PanelScroll.ScrollToTop();
    }

    void PanelNote(string message)
    {
        PanelNotice.Text = message;
        if (InHud && message.Length > 0) hud!.Note(message);
        PanelNotice.Visibility = ShowIf(message.Length > 0);
        if (message.Length > 0) PanelScroll.ScrollToTop();
    }

    // ---- Status: listening, thinking, speaking, sending… ----
    void SetStatus(string? text, string color = "#0BA88E", bool canStop = false)
    {
        StatusPill.Visibility = ShowIf(text != null);
        StatusText.Text = text ?? "";
        StatusDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        StopButton.Visibility = ShowIf(canStop);
        if (InHud) hud!.State(text ?? "", text == null ? Mood.Idle : text.StartsWith("Listening") ? Mood.Listening : text == "Speaking…" ? Mood.Speaking : text.EndsWith('…') ? Mood.Thinking : Mood.Idle);
    }

    void StopClick(object s, RoutedEventArgs e) => StopTalking();
    void StopTalking()
    {
        Mouth.Stop();
        hearing?.Cancel();
        if (ears != null) StopWaiting();
        SetStatus(null);
    }

    // ---- Language ----
    // Yug understands Hindi, Gujarati and English, and answers in the language chosen in Settings: English
    // unless that is changed. "Reply in Hindi" lasts until Yug locks.
    Lang? asked;
    Lang ReplyLang => asked ?? Prefs.Current.Reply;

    async Task Say(string text, Lang? language = null)
    {
        if (InHud && page != Page.Result) hud!.Reply(text);   // a result stays readable while Yug says "Done"
        if (!Prefs.Current.SpeakReplies || text.Trim().Length == 0) return;
        var l = language ?? lang;
        try
        {
            if (!await Speak(text, l) && unlocked)
                SetStatus($"No {Langs.English(l)} voice. Showing text only. See Settings.", "#B26A00");
        }
        catch (Exception err) { if (unlocked) SetStatus("Couldn't speak: " + Short(err.Message), "#B26A00"); }
    }
    // False when no voice for that language is available.
    Task<bool> Speak(string text, Lang l)
    {
        Func<string, Task<byte[]>>? online = Prefs.Current.OnlineVoice && Config.HasOpenAi && Ai is OpenAi ai
            ? t => ai.Speak(t, Prefs.Current.Voice.StartsWith("online:") ? Prefs.Current.Voice[7..] : "coral", CancellationToken.None)
            : null;
        return Mouth.Say(text, l, ears, Prefs.Current.Voice, online);
    }
    static string Short(string s) => s.Length > 90 ? s[..90] + "…" : s;

    // ---- Conversation ----
    void AddTurn(bool user, string text, Plan? suggestion = null)
    {
        history.Add(new Turn(user, text));
        if (InHud) { if (user) hud!.Heard(text); else hud!.Reply(text); }
        ChatBox.Visibility = Visibility.Visible;
        var bubble = new Border
        {
            Background = new SolidColorBrush(user ? Color.FromRgb(0x17, 0x3B, 0x4C) : Color.FromRgb(0x14, 0x29, 0x36)),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(11, 7, 11, 8), Margin = new Thickness(user ? 60 : 0, 4, user ? 0 : 60, 4),
            HorizontalAlignment = user ? HorizontalAlignment.Right : HorizontalAlignment.Left
        };
        var stack = new StackPanel();
        stack.Children.Add(new TextBox { Text = text, IsReadOnly = true, FontSize = 15, Padding = new Thickness(0), TextWrapping = TextWrapping.Wrap });
        if (suggestion != null)
        {
            var review = new Button { Content = "Review: " + suggestion.Title, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(10, 6, 10, 6) };
            review.Click += (_, _) => { if (unlocked && !busy) Confirm(suggestion, true); };
            stack.Children.Add(review);
        }
        bubble.Child = stack;
        ChatLog.Children.Add(bubble);
        while (ChatLog.Children.Count > 30) ChatLog.Children.RemoveAt(0);
        ChatScroll.ScrollToEnd();
    }

    void ClearConversation()
    {
        history.Clear();
        asked = null;
        lang = ReplyLang;
        ChatLog.Children.Clear();
        ChatBox.Visibility = Visibility.Collapsed;
        StopTalking();
    }

    // Routes one request. Reading and chatting need no approval; anything that changes
    // the PC or reaches other people goes through a review first.
    async Task Handle(string text, bool spoken, bool chatOnly = false)
    {
        text = text.Trim();
        if (text.Length == 0 || thinking || !unlocked) return;
        lastTouch = Environment.TickCount64;   // spoken requests count as activity too
        lang = ReplyLang;
        if (InHud) hud!.Heard(text);
        var intent = chatOnly ? new Intent(Want.Chat) : Intents.Route(text, Actions.Planner.Local);
        switch (intent.Kind)
        {
            case Want.SwitchLanguage:
                var to = intent.Language!.Value;
                asked = lang = to;
                AddTurn(true, text); Entry.Text = "";
                AddTurn(false, Words.Get("switched", to));
                await Say(Words.Get("switched", to), to);
                return;

            case Want.Local:
                draft = text;
                try
                {
                    if (Actions.Planner.Local(text) is Plan plan)
                    {
                        // "What do you know about solar panels?" is a general question unless something was saved about it.
                        if (plan.Kind == Job.Recall && plan.Target.Length > 0 && AiAllowed && Memories.Find(Yug.Owner.LoadMemories(), plan.Target).Count == 0) break;
                        if (plan.Kind == Job.Clip && !AiAllowed) throw new ArgumentException(Words.Get("need_ai", lang));
                        plan = Actions.Resolve(Copied(Complete(plan)));
                        if (Talk.RunsAtOnce(plan)) await RunNow(plan, text); else Confirm(plan);
                    }
                }
                catch (ArgumentException err) { Warning(err.Message); if (spoken) await Say(err.Message, Lang.En); }
                return;

            case Want.MailOverview or Want.MailSearch:
                AddTurn(true, text); Entry.Text = "";
                ShowTab(Tab.Mail);
                await MailOverview(intent.Detail, true);
                return;

            case Want.MailDraft:
                if (InHud) BringUp();   // the draft is read and edited in the Email tab
                AddTurn(true, text); Entry.Text = "";
                ShowTab(Tab.Mail);
                if (CurrentMailbox() == null) { PanelNote(Words.Get("mail_setup", lang)); await Say(Words.Get("mail_setup", lang)); return; }
                await DraftByCommand(intent.Detail);
                return;

            case Want.MeetingStart:
                if (InHud) BringUp();   // recording needs the consent box there
                Entry.Text = "";
                ShowTab(Tab.Meet);
                PanelNote(Words.Get("meeting_consent", lang));
                Consent.Focus();
                await Say(Words.Get("meeting_consent", lang));
                return;

            case Want.MeetingStop:
                Entry.Text = "";
                if (recorder != null) await StopRecording();
                else { AddTurn(true, text); AddTurn(false, Words.Get("not_recording", lang)); await Say(Words.Get("not_recording", lang)); }
                return;
        }

        // A conversation turn, answered by the language model.
        if (!AiAllowed && !chatOnly && Memories.Answer(text, Yug.Owner.LoadMemories()) is Plan known) { await RunNow(known, text); return; }
        var before = history.ToList();
        AddTurn(true, text);
        Entry.Text = "";
        if (!AiAllowed || Ai is not OpenAi ai)
        {
            AddTurn(false, Words.Get("need_ai", lang));
            await Say(Words.Get("need_ai", lang));
            return;
        }
        thinking = true;
        var token = session.Token;
        SetStatus("Thinking…", "#8264E7");
        try
        {
            var reply = await ai.Chat(before, text, lang, token, Known(text));
            if (token.IsCancellationRequested) return;
            var suggestion = Suggested(reply.Proposal);
            SetStatus(null);
            AddTurn(false, reply.Answer, suggestion);
            await Say(reply.Answer);
        }
        catch (Exception err) when (!token.IsCancellationRequested)
        {
            SetStatus(null);
            AddTurn(false, (err is TaskCanceledException ? "The request timed out." : err.Message) + " " + Words.Get("failed", lang));
        }
        finally { thinking = false; }
    }

    static bool CanTranscribe => Offline.HasSpeech || AiAllowed;

    // The words in recorded speech: free and offline, or OpenAI if the voice files are missing.
    static async Task<string> Words_(short[] said, CancellationToken token)
    {
        if (!Offline.HasSpeech) return Ai is OpenAi ai ? await ai.Command(Wav.FromPcm(said), token) : "";
        return await Task.Run(() => Offline.Transcribe(said), token);
    }
    // If the offline text isn't a command Yug knows, the Windows English recognizer gets a try too.
    static async Task<string> Command(string text, short[] said, CancellationToken token)
    {
        text = Talk.Repair(text);
        if (!Offline.HasSpeech || text.Any(c => c > 127) || Intents.Route(text, Actions.Planner.Local).Kind != Want.Chat) return text;
        var second = await Task.Run(() => { try { return Voice.Dictate(said); } catch (Exception) { return ""; } }, token);
        second = Talk.AfterName(second) ?? second;
        return second.Length > 0 && Intents.Route(second, Actions.Planner.Local).Kind != Want.Chat ? second : text;
    }

    // One spoken request, understood in Hindi, Gujarati or English on this PC. Without the voice
    // files it falls back to OpenAI if allowed, then to the Windows English recognizer.
    async Task<string?> HearRequest()
    {
        hearing?.Cancel();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        hearing = cts;
        try
        {
            if (CanTranscribe)
            {
                SetStatus("Listening…", "#D93025", true);
                short[] said;
                if (ears is Listener l)
                    said = await Utterance.Record(h => l.Samples += h, h => l.Samples -= h, cts.Token);
                else
                {
                    using var mic = new Yug.Mic();
                    var record = Utterance.Record(h => mic.Samples += h, h => mic.Samples -= h, cts.Token);
                    mic.Start();
                    said = await record;
                }
                if (said.Length == 0) { SetStatus(null); Warning("I didn’t hear anything. Try again, or type."); return null; }
                // With voice control on, only the enrolled voice is sent anywhere or acted on.
                if (ears != null && !ears.IsOwner(said)) { SetStatus(null); Warning(NotYou); return null; }
                SetStatus("Understanding…", "#8264E7", true);
                var text = await Words_(said, cts.Token);
                text = await Command(Talk.AfterName(text) ?? text, said, cts.Token);
                SetStatus(null);
                return text;
            }
            SetStatus("Listening (English)…", "#D93025", true);
            var heard = await Voice.Listen(cts.Token);
            SetStatus(null);
            if (heard.Length > 0 && !Prefs.Current.AllowOpenAi)
                Warning("Hindi and Gujarati speech needs OpenAI. Allow it in Settings, or type in any language.");
            return heard;
        }
        catch (OperationCanceledException) { SetStatus(null); return null; }
        catch (Exception err)
        {
            SetStatus(null);
            Warning("Voice input didn't work: " + err.Message + " You can type instead.");
            return null;
        }
        finally { if (hearing == cts) hearing = null; }
    }
}
