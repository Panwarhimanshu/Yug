using System.Security.Principal;
using System.Windows;

namespace Yug;

public partial class App : Application
{
    Mutex? single;
    EventWaitHandle? bringUp;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // The installed copy runs once per account: opening the shortcut again,
        // or starting with Windows, brings up the copy already listening.
        // The setup copy skips this so it can still install or update.
        if (Owner.Installed)
        {
            var id = WindowsIdentity.GetCurrent().User!.Value;
            single = new Mutex(true, "Local\\YugPersonal.Single." + id, out bool first);
            bringUp = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\YugPersonal.Show." + id);
            Offline.Dir = Owner.VoiceFiles;
            if (!first) { bringUp.Set(); Shutdown(); return; }
        }
        Offline.Dir = Owner.VoiceFiles;
        var window = new MainWindow();
        MainWindow = window;
        window.Boot(e.Args.Contains("--background") && (Owner.VoiceReady || Owner.LoadReminders().Count > 0));
        if (bringUp is EventWaitHandle signal)
            new Thread(() => { while (signal.WaitOne()) Dispatcher.BeginInvoke(window.BringUp); }) { IsBackground = true }.Start();
    }
}
