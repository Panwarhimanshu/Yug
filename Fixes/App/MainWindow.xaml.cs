using Microsoft.Win32;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Yug;
public partial class MainWindow : Window
{
    enum Page { Locked, Installed, Write, Key, Review, Result, Running, Phone, Unsupported, Voice, Enroll }
    enum Mode { PC, AI, Command }
    Page page;
    Mode mode;
    bool unlocked, busy, listening;
    string draft="", keyToSave="";
    readonly Dictionary<Mode,string> unsent=new();
    Plan? proposal;
    readonly Gate gate=new();
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(5)};
    long lastTouch;
    CancellationTokenSource session=new();
    CancellationTokenSource? voice;
    static readonly HttpClient ApiClient=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(55)};

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized+=(_,_)=>{int dark=1;_=DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(this).Handle,20,ref dark,4);};   // dark title bar
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);
    void Start(object sender,RoutedEventArgs e)
    {
        if(started) return;
        started=true;
        SystemEvents.SessionSwitch+=SessionChange;
        SystemEvents.PowerModeChanged+=PowerChange;
        timer.Tick+=(_,_)=>{if(unlocked && Environment.TickCount64-lastTouch>=120000) LockNow();KeepListening();};
        phoneTimer.Tick+=CheckPhone;
        waitTimer.Tick+=WaitTimedOut;
        deskTimer.Tick+=CheckDesk;
        deskTimer.Start();
        InitAssistant();
        timer.Start();
        LockNow();
        StartEars();
        if(HasReminders) ShowTray();
    }
    void SessionChange(object s,SessionSwitchEventArgs e)
    {
        // Voice stays deaf while Windows itself is locked or signed out.
        if(ears!=null && e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
            ears.Deaf=e.Reason==SessionSwitchReason.SessionLock;
        Dispatcher.BeginInvoke(()=>{if(e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock) windowsLocked=e.Reason==SessionSwitchReason.SessionLock;LockNow();KeepListening();});
    }
    void PowerChange(object s,PowerModeChangedEventArgs e) {if(e.Mode==PowerModes.Suspend) Dispatcher.BeginInvoke(LockNow);}
    void OnClosed(object? s,EventArgs e)
    {
        _=StopPhone();
        timer.Stop();
        deskTimer.Stop();
        SystemEvents.SessionSwitch-=SessionChange;
        SystemEvents.PowerModeChanged-=PowerChange;
        session.Cancel();
        gate.Set(null);
        StopEars();
        Application.Current.Shutdown();
    }
    void TouchSession(object s,InputEventArgs e)=>lastTouch=Environment.TickCount64;
    void KeyDownHandler(object sender,KeyEventArgs e)
    {
        TouchSession(sender,e);
        if(!unlocked) return;
        if(e.Key==Key.Escape && (Mouth.Speaking || hearing!=null))
        {
            e.Handled=true;
            StopTalking();
        }
        else if(e.Key==Key.Escape)
        {
            e.Handled=true;
            if(listening) voice?.Cancel();
            else if(page==Page.Write || busy) LockNow();
            else GoBack(sender,e);
        }
        else if(e.Key==Key.Enter && Keyboard.Modifiers==ModifierKeys.Control && page==Page.Write && !listening && !busy)
        {e.Handled=true; ReviewClick(sender,e);}
    }
    static Visibility ShowIf(bool yes)=>yes?Visibility.Visible:Visibility.Collapsed;
    void Warning(string msg)
    {
        Notice.Text=msg;
        Notice.Visibility=ShowIf(msg.Length>0);
        if(InHud && msg.Length>0) hud!.Note(msg);
        if(msg.Length>0) Scroll.ScrollToBottom();
    }
    void Layout(Page state,string flag,string title,string description,string next="",string details="")
    {
        page=state;
        PairImage.Visibility=Visibility.Collapsed; PairImage.Source=null;
        PhoneButton.Content=phone==null?"Phone & devices":"Phone & devices • On";
        Remove.Content="Remove key";
        Body.VerticalAlignment=state==Page.Write?VerticalAlignment.Top:VerticalAlignment.Center;
        Flag.Visibility=ShowIf(state==Page.Review && flag=="Suggested by OpenAI");
        Heading.Visibility=ShowIf(state!=Page.Write);
        Hint.Visibility=ShowIf(description.Length>0);
        Flag.Text=flag; Heading.Text=title; Hint.Text=description;
        Composer.Visibility=ShowIf(state==Page.Write);
        SecretPanel.Visibility=ShowIf(state==Page.Key);
        VoiceButton.Content=ears==null?"Voice":"Voice • On";
        Report.Visibility=ShowIf(details.Length!=0);
        Details.Text=details;
        Details.ScrollToHome();
        Buttons.Visibility=ShowIf(next.Length!=0);
        Next.Content=next;
        Back.Visibility=ShowIf(state is Page.Review or Page.Key or Page.Unsupported or Page.Voice);
        Back.Content=state==Page.Unsupported?"Edit request":"Cancel";
        Remove.Visibility=ShowIf(state==Page.Key && Yug.Owner.HasKey);
        Account.Visibility=ShowIf(unlocked);
        Nav.Visibility=ShowIf(unlocked);
        if(tab!=Tab.Home || PanelScroll.Visibility==Visibility.Visible) ShowTab(Tab.Home);
        Api.IsEnabled=state==Page.Write && !busy && !listening;
        Foot.Text=unlocked?"Yug locks after two minutes of inactivity.":"Only your Windows account can open Yug.";
        if(phone!=null) Foot.Text="Phone access stays on when Yug locks.";
        if(ears!=null) Foot.Text+=" Say “Hey Yug” to use your voice.";
        Warning("");
        Scroll.ScrollToTop();
        if(!InHud) return;
        if(state==Page.Review && gate.Pending is Plan asked) hud!.Ask(title,details,Talk.NeedsHello(asked));
        else if(state==Page.Result) hud!.Result(title,details);
        else if(state==Page.Running) hud!.State("Working…",Mood.Thinking);
    }
    void LockClick(object s,RoutedEventArgs e)=>LockNow();
    void LockNow()
    {
        if(phone!=null && !phone.Portal.Paired) _=StopPhone();
        else phone?.Portal.EndInvite();
        unlocked=false;
        LeaveHud();
        gate.Set(null);
        session.Cancel();
        session.Dispose();
        session=new();
        voice?.Cancel();
        StopWaiting();
        ClearConversation();
        ClearMail();
        ClearMeetingView();
        proposal=null;
        draft=keyToSave=Entry.Text="";
        Secret.Clear();
        unsent.Clear();
        mode=Mode.PC;
        var install=!Yug.Owner.Installed;
        var update=install && Yug.Owner.Existing;
        Layout(Page.Locked,"",update?"Update Yug?":install?"Install Yug?":"Unlock Yug",
            update?"Close the previous copy of Yug first. This update keeps your desktop shortcut, saved key and paired devices.":
            install?$"Yug will create a desktop shortcut for this account and install in {Yug.Owner.Root}.":
            "Use Windows Hello to start a private session.",
            update?"Verify and update":install?"Verify and install":"Unlock with Windows Hello");
    }
    void Write(string value="")
    {
        if(!unlocked) return;
        gate.Set(null);
        proposal=null;keyToSave="";Secret.Clear();
        Layout(Page.Write,"","",mode switch{
            Mode.PC=>"",
            Mode.AI=>"Review your message before sending it to OpenAI. API charges may apply.",
            _=>"PowerShell runs as you. Only enter commands you understand. They can permanently change your PC."
        });
        foreach(var b in new[]{Local,AI,Terminal})
        {
            bool on=b==(mode==Mode.PC?Local:mode==Mode.AI?AI:Terminal);
            b.Background=on?(Brush)FindResource("Raised"):Brushes.Transparent;
            b.Foreground=on?Brushes.White:(Brush)FindResource("Muted");
            b.FontWeight=on?FontWeights.SemiBold:FontWeights.Normal;
        }
        Entry.Text=value;
        Entry.CaretIndex=Entry.Text.Length;
        Placeholder.Text=mode switch {Mode.PC=>"What would you like to do?",Mode.AI=>"What would you like to ask?",_=>"Example: Get-Date"};
        Placeholder.Visibility=ShowIf(value.Length==0);
        Mic.Visibility=ShowIf(mode!=Mode.Command);
        Review.Content=mode switch {Mode.AI=>"Review message",Mode.Command=>"Review command",_=>"Review request"};
        expanded=false;
        ShowShortcuts();
        Entry.Focus();
    }
    void TextChanged(object s,TextChangedEventArgs e)
    {
        if(Entry!=null) Placeholder.Visibility=ShowIf(Entry.Text.Length==0);
    }
    void ModeClick(object sender,RoutedEventArgs e)
    {
        if(listening || busy || !unlocked) return;
        var selected=sender==AI?Mode.AI:sender==Terminal?Mode.Command:Mode.PC;
        if(selected==mode) return;
        unsent[mode]=Entry.Text;
        mode=selected;
        Write(unsent.GetValueOrDefault(mode,""));
    }
    async void Speak(object s,RoutedEventArgs e)
    {
        if(listening) {voice?.Cancel();return;}
        if(!unlocked || busy || mode==Mode.Command || page!=Page.Write) return;
        // Speech in Hindi, Gujarati or English, understood on this PC.
        if(CanTranscribe)
        {
            if(hearing!=null) {StopTalking();return;}
            var spoken=await HearRequest();
            if(spoken is {Length:>0} && unlocked && page==Page.Write) {Entry.Text=spoken; await Handle(spoken,true,mode==Mode.AI);}
            return;
        }
        if(ears!=null) {Wait(Expect.Command,12);Warning("Listening for your request…");return;}
        listening=true;
        using var mic=CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        voice=mic;
        MicText.Text="Stop";
        Local.IsEnabled=AI.IsEnabled=Terminal.IsEnabled=Review.IsEnabled=Api.IsEnabled=Examples.IsEnabled=false;
        Warning("Listening for one request…");
        try
        {
            var text=await Voice.Listen(mic.Token);
            if(!mic.IsCancellationRequested && unlocked)
            {
                Entry.Text=(Entry.Text+" "+text).Trim();
                Entry.Focus(); Entry.CaretIndex=Entry.Text.Length;
                Warning(text==""?"I didn’t catch that. Try again or type.":"Check the transcript before you review it.");
            }
        }
        catch(OperationCanceledException) {if(unlocked) Warning("");}
        catch(Exception) {if(unlocked) Warning("Check your speech language and microphone permissions. You can also click the text field and press Win + H for Windows voice typing, which may send audio to Microsoft.");}
        finally
        {
            voice=null; listening=false;MicText.Text="Speak";
            Local.IsEnabled=AI.IsEnabled=Terminal.IsEnabled=Review.IsEnabled=Examples.IsEnabled=true;
            Api.IsEnabled=unlocked && page==Page.Write;
        }
    }
    void ReviewClick(object s,RoutedEventArgs e)
    {
        if(!unlocked || busy || listening || page!=Page.Write) return;
        // My PC and OpenAI requests go through the assistant router; PowerShell keeps its own review.
        if(mode!=Mode.Command) {draft=Entry.Text; _=Handle(Entry.Text,false,mode==Mode.AI); return;}
        try
        {
            draft=Entry.Text;
            var plan=mode switch { Mode.PC=>Actions.Planner.Local(draft), Mode.AI=>Assistant.Review(draft), _=>Planner.Command(draft) };
            if(plan==null)
            {
                Layout(Page.Unsupported,"ON THIS PC","No matching shortcut","Edit your request or prepare a message to OpenAI. Nothing has been sent.","Review with OpenAI",draft);
                return;
            }
            if(plan.Kind==Job.Ask && !Yug.Owner.HasKey) {Keys(s,e);return;}
            Confirm(plan);
        }
        catch(Exception err){Warning(err.Message);}
    }
    void Keys(object s,RoutedEventArgs e)
    {
        if(!unlocked || busy || listening || page!=Page.Write) return;
        draft=Entry.Text;
        Secret.Clear();
        Layout(Page.Key,"OPENAI","OpenAI API key","Enter your own OpenAI key here. Windows encrypts it for this account. Apps running as you may also decrypt it. OpenAI API usage is billed separately.","Review key storage");
        KeyState.Text=Yug.Owner.HasKey?"A key is saved. Enter a new one to replace it.":"No key saved. Local features work without one.";
        Secret.Focus();
    }
    async void RemoveKey(object s,RoutedEventArgs e)
    {
        if(unlocked && !busy && page==Page.Phone) {await ForgetPhone();return;}
        if(unlocked && !busy && page==Page.Voice) {TurnOffVoice();return;}
        if(!unlocked || busy || page!=Page.Key) return;
        Secret.Clear();
        Confirm(new(Job.ClearKey,"","Delete the encrypted key from this PC. This won’t revoke it at OpenAI."));
    }
    void Confirm(Plan plan,bool ai=false)
    {
        gate.Set(plan);
        Layout(Page.Review,ai?"Suggested by OpenAI":"REVIEW REQUEST",plan.Title,
          ai?"Check the actual action below. OpenAI suggestions can be wrong.":
          ears!=null && !Talk.NeedsHello(plan)?"Say “do it”, “go ahead” or “karo”, or approve once with Windows Hello.":"Use Windows Hello to approve this action once.",
          "Approve once",plan.Description);
        Back.Focus();
        AskAloud(plan);
    }
    void GoBack(object s,RoutedEventArgs e)
    {
        if(unlocked && !busy) Write(draft);
    }
    void SetBusy(bool active)
    {
        busy=active;
        Next.IsEnabled=Back.IsEnabled=Remove.IsEnabled=!active;
        Api.IsEnabled=!active && page==Page.Write && !listening;
    }
    async void ContinueClick(object s,RoutedEventArgs e)
    {
        if(busy) return;
        var token=session.Token;
        SetBusy(true);
        try
        {
            Warning("");
            if(page==Page.Installed) {Close();return;}
            if(page==Page.Locked)
            {
                bool installed=Yug.Owner.Installed;
                bool update=!installed && Yug.Owner.Existing;
                bool ok=await Yug.Owner.Verify(this,installed?"Unlock Yug":update?"Update Yug for this Windows account":"Install for this Windows account and create a desktop shortcut");
                if(token.IsCancellationRequested) return;
                if(!ok) {Warning("Verification cancelled or unsuccessful. Try again.");return;}
                if(!installed)
                {
                    Yug.Owner.Install(update);
                    Layout(Page.Installed,"SETUP COMPLETE",update?"Yug is up to date.":"Yug is installed.","Open Yug from your desktop and unlock with Windows Hello.","Close installer");
                }
                else {unlocked=true; lastTouch=Environment.TickCount64; Write(); CheckReminders();}
                return;
            }
            if(!unlocked) return;
            switch(page)
            {
                case Page.Phone:
                    await TogglePhone(token);break;
                case Page.Voice:
                    if(!Yug.Owner.Installed) Write(draft);
                    else await SetUpVoice(token);
                    break;
                case Page.Key:
                    string key=Secret.Password.Trim();
                    if(!key.StartsWith("sk-",StringComparison.Ordinal) || key.Length<20 || key.Any(c=>c<33 || c>126))
                        throw new ArgumentException("Enter a valid OpenAI API key beginning with sk-.");
                    keyToSave=key; Secret.Clear();
                    Confirm(new(Job.SaveKey,"","Store the key ending in "+key[^4..]+" using Windows account encryption. This replaces any previous key. No API request will be made."));
                    break;
                case Page.Result:
                    if(proposal is Plan proposed) { proposal=null; Confirm(proposed,proposed.Kind!=Job.MailSend); }
                    else Write();
                    break;
                case Page.Unsupported:
                    mode=Mode.AI; Write(draft); ReviewClickAfterBusy();
                    break;
                case Page.Review:
                    if(!await gate.Approve(p=>Yug.Owner.Verify(this,p.Title),p=>Execute(p,token)) && !token.IsCancellationRequested)
                        Warning("Verification cancelled or unsuccessful. No action was started.");
                    break;
            }
        }
        catch(Exception err)
        {
            if(token.IsCancellationRequested) return;
            if(page==Page.Running) Layout(Page.Result,"REQUEST STOPPED","Request stopped","Check the details before trying again.","New request",err is OperationCanceledException?"The request timed out.":err.Message);
            else Warning(err.Message);
        }
        finally {SetBusy(false);}
    }
    void ReviewClickAfterBusy()
    {
        if(!Yug.Owner.HasKey) { SetBusy(false); Keys(this,new RoutedEventArgs()); }
        else Confirm(Assistant.Review(draft));
    }
    async Task Execute(Plan plan,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!unlocked) return;
        unsent.Remove(mode);
        Layout(Page.Running,"VERIFIED","Working…","Locking Yug clears the screen. Work already started may still take effect.");
        if(plan.Kind==Job.Lookup)
        {
            var found=Actions.Lookup(plan.Target);
            if(found!=null) Confirm(found);
            else Layout(Page.Result,"ON THIS PC","No registered path found","Some apps don’t register with Windows App Paths.","New request","Couldn’t locate "+plan.Target+". No program was launched.");
            return;
        }
        if(plan.Kind is Job.SaveKey or Job.ClearKey)
        {
            try {if(plan.Kind==Job.SaveKey) Yug.Owner.Save(keyToSave);else Yug.Owner.Clear();}
            finally {keyToSave="";}
            Write(draft);
            Warning(plan.Kind==Job.SaveKey?"Key encrypted and saved. Review your message when ready.":"Saved key removed.");
            return;
        }
        if(plan.Kind==Job.Ask)
        {
            var answer=await Assistant.Ask(ApiClient,Yug.Owner.Read(),plan.Target,ct);
            if(ct.IsCancellationRequested) return;
            proposal=Suggested(answer.Proposal);
            Layout(Page.Result,"OPENAI RESPONSE","OpenAI reply","AI output can be inaccurate. No proposed action has run.",proposal==null?"New request":"Review suggestion",answer.Answer);
            if(proposal!=null){ Back.Visibility=Visibility.Visible;Back.Content="Dismiss"; }
            return;
        }
        var result=await Perform(plan,ct);
        if(ct.IsCancellationRequested) return;
        if(plan.Kind==Job.Lock || plan.Steps?[^1].Kind==Job.Lock) {LockNow();return;}
        proposal=result.Next;
        Layout(Page.Result,"ON THIS PC","Request complete","",proposal==null?"New request":"Review next step",result.Text);
        if(proposal!=null){ Back.Visibility=Visibility.Visible;Back.Content="Dismiss"; }
    }
}
