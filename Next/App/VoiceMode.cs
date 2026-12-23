using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Yug;

// Voice control: "Hey Yug", or "Yug, check my email" in one go, opens Yug. A spoken request is reviewed like a typed one,
// and Yug asks aloud before doing anything. Only the enrolled owner's voice counts.
public partial class MainWindow
{
    const string Reading =
        "Yug works for me on this computer. When I say hey Yug, it opens and waits for my request. " +
        "It always asks before it does anything, and it only listens to my voice. " +
        "I can ask it to open an app, find a file, take a note or search the web. " +
        "Today I am reading this so it can learn how I sound in a normal, everyday voice. " +
        "I will keep reading until the progress reaches one hundred percent.\n\n" +
        "युग, क्या आप मेरा ईमेल चेक कर सकते हैं? आज की मीटिंग कितने बजे है? मुझे हिंदी में जवाब दीजिए।\n\n" +
        "યુગ, તું મારો ઈમેલ ચેક કરી શકે છે? આજે મારે શું કામ છે? મને ગુજરાતીમાં જવાબ આપો.";
    const string NotYou = "That didn’t sound like your voice, so I ignored it.";

    Listener? ears;
    Forms.NotifyIcon? tray;
    bool started, quitting, checkingCall;
    readonly DispatcherTimer waitTimer = new();

    internal void Boot(bool background)
    {
        if (background)
        {
            new System.Windows.Interop.WindowInteropHelper(this).EnsureHandle();
            Start(this, new RoutedEventArgs());
        }
        else Show();
    }

    internal void BringUp()
    {
        LeaveHud();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true; Topmost = false;
    }

    void StartEars()
    {
        StopEars();
        if (!Yug.Owner.VoiceReady) return;
        if (OpenEars() is string problem) Warning("Voice control could not start; Yug keeps trying. " + problem);
        Yug.Owner.StartWithWindows(true);
        ShowTray();
        KeepListening();
    }

    // Null when listening, otherwise what went wrong.
    string? OpenEars()
    {
        try
        {
            var speaker = new SpeakerId(Yug.Owner.LoadVoice());
            // Saved in the window's turn, so turning voice off can't be undone by a late save.
            speaker.Learned += profile => Dispatcher.BeginInvoke(() => { if (ears != null && Yug.Owner.HasVoice) try { Yug.Owner.SaveVoice(profile); } catch (Exception) { } });
            ears = new Listener(speaker) { Transcripts = () => CanTranscribe, Paused = pausedByUser, Deaf = windowsLocked };
            ears.Recognized += (kind, text, owner, said) => Dispatcher.BeginInvoke(() => OnHeard(kind, text, owner, said));
            if (hud != null) ears.Samples += hud.Orb.Hear;
            ears.Start();
            return null;
        }
        catch (Exception err)
        {
            ears?.Dispose();
            ears = null;
            return err.Message;
        }
    }

    // Runs every few seconds and after Windows is unlocked. It repairs a listener that stopped (sleep, a
    // headset switched off, no microphone yet at sign-in) and keeps the PC awake while it should hear "Hey Yug".
    bool pausedByUser;
    long nextRepair;
    static bool WantsEars => Yug.Owner.Installed && Yug.Owner.VoiceReady;
    void KeepListening()
    {
        if (Awake.Locked() is bool locked && locked != windowsLocked) windowsLocked = locked;   // in case Windows' own message was missed
        if (ears != null) ears.Deaf = windowsLocked;
        if (WantsEars && page != Page.Enroll && !busy && hearing == null && ears is not { Alive: true } && Environment.TickCount64 >= nextRepair)
        {
            nextRepair = Environment.TickCount64 + 10000;
            StopWaiting();
            ears?.Dispose();
            ears = null;
            OpenEars();
            ShowTray();
            TrayText();
        }
        Awake.Keep(ears != null && !pausedByUser && !windowsLocked && Prefs.Current.StayAwake && Awake.EnoughPower);
    }
    void TrayText()
    {
        if (tray != null) tray.Text = pausedByUser ? "Yug • listening paused" : ears != null ? "Yug • say “Hey Yug”" : WantsEars ? "Yug • waiting for a microphone" : "Yug is running";
    }

    void StopEars()
    {
        waitTimer.Stop();
        ears?.Dispose();
        ears = null;
        if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
        if (HasReminders) ShowTray();
        Awake.Keep(false);
    }

    void ShowTray()
    {
        if (tray != null) return;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Yug", null, (_, _) => BringUp());
        var pause = new Forms.ToolStripMenuItem("Pause listening") { CheckOnClick = true, Checked = pausedByUser };
        pause.CheckedChanged += (_, _) =>
        {
            pausedByUser = pause.Checked;
            if (ears != null) ears.Paused = pausedByUser;
            TrayText();
            KeepListening();
        };
        menu.Items.Add(pause);
        menu.Items.Add("Quit Yug", null, (_, _) => { quitting = true; Close(); });
        tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
            Text = ears != null ? "Yug • say “Hey Yug”" : "Yug is running",
            ContextMenuStrip = menu,
            Visible = true
        };
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) BringUp(); };
    }

    // With voice, phones or reminders on, closing the window keeps Yug next to the clock. Quit is in its menu.
    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!StaysOpen || quitting) return;
        ShowTray();
        e.Cancel = true;
        LockNow();
        Hide();
    }

    void Wait(Expect what, int seconds)
    {
        if (ears == null) return;
        ears.Listen(what);
        waitTimer.Stop();
        waitTimer.Interval = TimeSpan.FromSeconds(seconds);
        waitTimer.Start();
        if (InHud) hud!.State("Listening…", Mood.Listening);
    }

    void StopWaiting()
    {
        if (InHud && waitTimer.IsEnabled) hud!.State("", Mood.Idle);
        waitTimer.Stop();
        ears?.Listen(Expect.Wake);
    }

    void WaitTimedOut(object? s, EventArgs e)
    {
        StopWaiting();
        if (unlocked && page is Page.Review or Page.Write)
            Warning(page == Page.Review ? "I stopped listening. Click Approve once, or say “Hey Yug” and I’ll ask again." : "I stopped listening. Type your request or say “Hey Yug”.");
    }

    async void AskAloud(Plan plan)
    {
        if (ears == null || !unlocked) return;
        await Say(Talk.Question(plan, lang));
        if (Talk.NeedsHello(plan) || page != Page.Review || gate.Pending != plan) return;
        Wait(Expect.Answer, 20);
        Warning("Listening… say “do it”, “go ahead” or “karo” to approve, or “cancel”.");
    }

    // Opens the full-screen assistant ready for a request. False when it is busy or a review is waiting for an answer.
    bool Ready()
    {
        OpenHud();
        if (busy || thinking || hearing != null || page is Page.Installed or Page.Enroll) return false;
        if (!unlocked && Yug.Owner.Installed) { unlocked = hudUnlocked = true; Write(); }
        if (page == Page.Review && gate.Pending is Plan pending) { AskAloud(pending); return false; }
        if (page != Page.Write) Write();
        if (mode == Mode.Command) { mode = Mode.PC; Write(); }
        return unlocked;
    }

    async Task AskForRequest()
    {
        if (!Ready()) return;
        await Say(Words.Get("yes_prompt", lang));
        if (CanTranscribe)
        {
            // Hindi, Gujarati or English.
            var spoken = await HearRequest();
            if (spoken is { Length: > 0 } && unlocked && page == Page.Write) { Entry.Text = spoken; await Handle(spoken, true); }
            return;
        }
        Wait(Expect.Command, 12);
        Warning("Listening for your request…");
    }

    // "Yug, can you check my email?" said in one go. The window only opens once the name is confirmed.
    async Task AnswerCall(Heard kind, string hint, short[] said)
    {
        if (checkingCall || busy || thinking || hearing != null) return;
        checkingCall = true;
        string? request;
        try
        {
            if (kind == Heard.Transcribe)
            {
                if (!CanTranscribe) return;
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var words = await Words_(said, limit.Token);
                request = Offline.HasSpeech ? Talk.AfterLooseName(words) : Talk.AfterName(words);
                if (request == null && hint.Contains("yug") && !hint.Contains("...")) request = "";   // "hey yug open", heard clearly on this PC
                if (request == null) return;   // it was ordinary speech, not a call
                if (Talk.OnlyOpen(request)) request = "";
                if (request.Length > 0) request = await Command(request, said, limit.Token);
                // "Look ..." may be the name misheard or just "look": without a clear "Yug" it has to be a command.
                if (Talk.AfterName(words) == null && !hint.Contains("yug") && Intents.Route(request, Actions.Planner.Local).Kind == Want.Chat) return;
            }
            else
            {
                // On this PC the words are English and the name is often written "you" or "youth".
                var heard = await Task.Run(() => Voice.Dictate(said));
                request = string.Join(' ', heard.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(2));
                if (request.Length > 0 && Intents.Route(request, Actions.Planner.Local).Kind == Want.Chat) request = "";   // unclear: ask instead
            }
        }
        catch (Exception err)
        {
            // Stay quiet unless Yug was clearly called.
            if (!hint.Contains(" yug")) return;
            OpenHud();
            Warning("I heard you, but couldn’t understand the request. " + (err is OperationCanceledException ? "OpenAI took too long." : err.Message));
            return;
        }
        finally { checkingCall = false; }
        if (ears == null || ears.Paused || ears.Deaf) return;
        if (request.Any(char.IsLetter)) { if (Ready()) { Entry.Text = request; await Handle(request, true); } }
        else await AskForRequest();
    }

    async void OnHeard(Heard kind, string text, bool owner, short[] said)
    {
        if (ears == null) return;
        if (!owner)
        {
            if (kind is Heard.Command or Heard.Yes or Heard.No && unlocked) Warning(NotYou);
            return;
        }
        if (kind is Heard.Transcribe or Heard.Dictate) { await AnswerCall(kind, text, said); return; }
        lastTouch = Environment.TickCount64;
        switch (kind)
        {
            case Heard.Wake:
                await AskForRequest();
                break;

            case Heard.Command:
                StopWaiting();
                if (!unlocked || page != Page.Write || busy) return;
                Entry.Text = text;
                await Handle(text, true);
                break;

            case Heard.No:
                StopWaiting();
                if (page != Page.Review || busy) return;
                GoBack(this, new RoutedEventArgs());
                Warning("Cancelled. Nothing was done.");
                if (InHud) hud!.Result("", Words.Get("cancelled", lang));
                await Say(Words.Get("cancelled", lang));
                if (InHud) hud!.CloseSoon(3);
                break;

            case Heard.Yes:
                StopWaiting();
                if (page != Page.Review || busy || gate.Pending is not Plan plan || Talk.NeedsHello(plan)) return;
                // Step aside for what was asked to open, but keep talking.
                bool away = InHud && Launches(plan);
                if (away) StepAside();
                var token = session.Token;
                SetBusy(true);
                try
                {
                    // Your verified voice is the approval here, in place of Windows Hello.
                    await gate.Approve(_ => Task.FromResult(true), p => Execute(p, token));
                    // A found app opens a second review, which asks its own question.
                    if (!token.IsCancellationRequested && page != Page.Review) await Say(Words.Get("done", lang));
                }
                catch (Exception err)
                {
                    if (token.IsCancellationRequested) return;
                    Layout(Page.Result, "REQUEST STOPPED", "Request stopped", "Check the details before trying again.", "New request", err.Message);
                    await Say(Words.Get("failed", lang));
                }
                finally { SetBusy(false); if (away) ComeBack(token); }
                break;
        }
    }

    void VoiceClick(object s, RoutedEventArgs e)
    {
        if (!unlocked || busy || listening || page != Page.Write) return;
        draft = Entry.Text;
        Secret.Clear();
        if (!Yug.Owner.Installed)
        {
            Layout(Page.Voice, "VOICE", "Install Yug first", "Voice control works in the installed copy. Install Yug, open it from your desktop and set up voice there.", "Back to requests");
            Back.Visibility = Visibility.Collapsed;
            return;
        }
        Layout(Page.Voice, "VOICE", "Voice control",
            "Say “Yug, can you check my email?” in one go, or “Hey Yug” and then your request. Yug asks before doing anything; answer “do it”, “go ahead” or “karo”. " +
            "It only answers the voice you enroll, starts with Windows and stays next to the clock. Everything is free and stays on this PC: no account, key or internet. " +
            (Offline.HasSpeaker && Offline.HasSpeech ? "It understands Hindi, Gujarati and English."
                : "The free voice files are missing. Close Yug and run the update again from its original folder."),
            Yug.Owner.VoiceReady ? "Enroll my voice again" : "Set up with Windows Hello",
            ears != null ? "Status: listening for “Hey Yug”." : Yug.Owner.VoiceReady ? "Status: set up, but not listening. Choose Enroll again to restart." : "Status: off.");
        Remove.Content = "Turn off voice";
        Remove.Visibility = ShowIf(Yug.Owner.HasVoice);
    }

    async Task SetUpVoice(CancellationToken token)
    {
        if (!Offline.HasSpeaker) throw new InvalidOperationException("The free voice files are missing. Close Yug and run the update again from its original folder.");
        if (!await Yug.Owner.Verify(this, "Set up voice control"))
        {
            if (!token.IsCancellationRequested) Warning("Verification cancelled or unsuccessful. Voice control was not changed.");
            return;
        }
        StopEars();
        Layout(Page.Enroll, "VOICE SETUP", "Read this aloud • 0%",
            "Use your normal voice in a quiet room, with no one else talking. Keep reading, and start again from the top if you finish early.",
            "", Reading);
        Back.Visibility = Visibility.Collapsed;
        var progress = new Progress<int>(p => { if (page == Page.Enroll) Heading.Text = $"Read this aloud • {Math.Min(p, 100)}%"; });
        byte[] profile;
        try { profile = await SpeakerId.Enroll(progress, token); }
        catch (Exception)
        {
            StartEars();
            throw;
        }
        Yug.Owner.SaveVoice(profile);
        StartEars();
        if (ears == null) return;
        Layout(Page.Result, "VOICE", "Voice control is on",
            "Say “Hey Yug” any time, then your request. Yug asks before doing anything; answer “do it”, “go ahead” or “karo”. PowerShell and key changes still need Windows Hello.",
            "New request");
        await Say("Voice control is on. Say hey Yug any time.");
    }

    void TurnOffVoice()
    {
        StopEars();
        Yug.Owner.ForgetVoice();
        Write(draft);
        Warning("Voice control is off. Your voice profile was deleted from this PC.");
    }
}
