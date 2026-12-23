using System.Windows;

namespace Yug;

// Connects the full-screen assistant to the conversation. The main window keeps every decision;
// the assistant only mirrors it, so approvals work the same in both.
public partial class MainWindow
{
    Hud? hud;
    bool hudUnlocked;   // the session was opened by voice for the assistant, so it ends with it
    bool InHud => hud?.IsVisible == true;

    void OpenHud()
    {
        Awake.ScreenOn();
        if (hud == null)
        {
            hud = new Hud { SideText = SideText };
            hud.Speak += async () => { if (InHud && ears != null && !Mouth.Speaking && hearing == null) await AskForRequest(); else StopTalking(); };
            hud.Cancel += () => { if (page == Page.Review && !busy) { StopWaiting(); Mouth.Stop(); GoBack(this, new RoutedEventArgs()); hud.Result("", Words.Get("cancelled", lang)); hud.CloseSoon(4); } };
            hud.Approve += () => { if (page != Page.Review || busy) return; StopWaiting(); Mouth.Stop(); BringUp(); ContinueClick(this, new RoutedEventArgs()); };
            hud.OpenWindow += BringUp;
            hud.Dismissed += () =>
            {
                if (handingOver) return;
                StopTalking();
                if (hudUnlocked) LockNow();
                hudUnlocked = false;
            };
        }
        if (ears != null) { ears.Samples -= hud.Orb.Hear; ears.Samples += hud.Orb.Hear; }
        hud.Open();
    }

    // Moves the conversation to the normal window without ending the session.
    bool handingOver;
    void LeaveHud()
    {
        if (!InHud) return;
        handingOver = true;
        try { hud!.Dismiss(); } finally { handingOver = false; }
        hudUnlocked = false;
    }

    // An approved app or website opens in front, so the assistant hides first. Afterwards the voice
    // session ends, unless a found app still needs its own yes.
    bool endAfter;
    void StepAside()
    {
        endAfter = hudUnlocked;
        LeaveHud();
    }
    void ComeBack(CancellationToken token)
    {
        if (!endAfter) return;
        endAfter = false;
        if (token.IsCancellationRequested || IsVisible && IsActive) return;
        if (page == Page.Review && gate.Pending is Plan) { hudUnlocked = true; OpenHud(); hud!.Ask(Heading.Text, Details.Text, false); }
        else LockNow();
    }

    string SideText()
    {
        var lines = new List<string>();
        try
        {
            var next = unlocked && HasReminders ? Yug.Owner.LoadReminders().Where(r => r.At > DateTimeOffset.Now).MinBy(r => r.At) : null;
            if (next != null) lines.Add($"Next reminder, {next.At:h:mm tt}\n{Short(next.Text)}");
        }
        catch (Exception) { }
        var power = System.Windows.Forms.SystemInformation.PowerStatus;
        if (power.BatteryLifePercent is >= 0 and <= 1) lines.Add($"Battery {power.BatteryLifePercent:P0}");
        return string.Join("\n", lines);
    }

    static bool Launches(Plan plan) => plan.Kind is Job.App or Job.RegisteredApp or Job.Folder or Job.Website or Job.Search or Job.ShowFile || plan.Steps?.Any(Launches) == true;
}
