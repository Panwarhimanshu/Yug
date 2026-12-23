using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;

namespace Yug;

sealed class PrivateLink : IAsyncDisposable
{
    static readonly string Exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"Tailscale","tailscale.exe");
    static readonly string Record=Path.Combine(Owner.Root,"phone.bin");
    public static bool Remembered=>File.Exists(Record);
    public static void Forget(){File.Delete(Record);File.Delete(PushKey);}
    static readonly string PushKey=Path.Combine(Owner.Root,"push.bin");
    static readonly HttpClient PushClient=new(new HttpClientHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(20)};
    // One notification identity for this PC; phones subscribe to it.
    static byte[] LoadPushKey()
    {
        if(File.Exists(PushKey)) return ProtectedData.Unprotect(File.ReadAllBytes(PushKey),null,DataProtectionScope.CurrentUser);
        var key=Push.NewKey();
        File.WriteAllBytes(PushKey,ProtectedData.Protect(key,null,DataProtectionScope.CurrentUser));
        return key;
    }
    static IReadOnlyList<Pairing> Load()
    {
        if(!Remembered) return [];
        using var json=JsonDocument.Parse(ProtectedData.Unprotect(File.ReadAllBytes(Record),null,DataProtectionScope.CurrentUser));
        // Earlier versions saved a single iPhone.
        return (json.RootElement.ValueKind==JsonValueKind.Array?json.RootElement.Deserialize<List<Pairing>>():
            json.RootElement.Deserialize<Pairing>() is Pairing one?[one with{Name="iPhone"}]:null)
            ?? throw new InvalidDataException("Unable to restore the pairing. Forget your devices and try again.");
    }
    static void Store(IReadOnlyList<Pairing> saved)
    {
        var bytes=ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(saved),null,DataProtectionScope.CurrentUser);
        File.WriteAllBytes(Record+".tmp",bytes);
        File.Move(Record+".tmp",Record,true);
    }

    static Process StartCli(params string[] args)
    {
        if(!File.Exists(Exe)) throw new InvalidOperationException("Install Tailscale from tailscale.com/download on both devices. Sign in with the same private account.");
        var opts=new ProcessStartInfo(Exe){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,RedirectStandardInput=true,CreateNoWindow=true};
        foreach(var arg in args) opts.ArgumentList.Add(arg);
        return Process.Start(opts)??throw new InvalidOperationException("Could not start Tailscale.");
    }
    static async Task<JsonDocument> Query(params string[] args)
    {
        using var p=StartCli(args);
        var output=p.StandardOutput.ReadToEndAsync();
        var error=p.StandardError.ReadToEndAsync();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try {await p.WaitForExitAsync(deadline.Token);}
        catch {if(!p.HasExited)p.Kill();throw new InvalidOperationException("Tailscale is not responding.");}
        await error;
        if(p.ExitCode!=0) throw new InvalidOperationException("Check that the current Tailscale client is running and signed in on your PC.");
        var data=(await output).Trim();
        return JsonDocument.Parse(data==""?"{}":data);
    }

    public required Portal Portal {get;init;}
    public required Uri Address {get;init;}
    Process? cli;
    Relay? relay;
    public bool Running=>relay!=null || cli is {HasExited:false};
    // The online link through the owner's own relay: a fixed address and nothing to install on the phone.
    static async Task<PrivateLink> OpenRelay(Func<string,string,Plan?> plan,Func<Plan,CancellationToken,Task<Outcome>> execute,Func<Plan,bool> instant,CancellationToken session)
    {
        var (uri,key)=RelaySetup.Load();
        try {await Relay.Check(uri,key,session);}
        catch(HttpRequestException) {throw new InvalidOperationException("Yug couldn’t reach your online link. Check the PC’s internet connection.");}
        var link=new PrivateLink{Portal=new Portal(uri,Relay.Login,Load(),Store,plan,execute,new Push(PushClient,LoadPushKey(),uri.GetLeftPart(UriPartial.Authority)),instant),Address=uri};
        try
        {
            await link.Portal.Start();
            session.ThrowIfCancellationRequested();
            link.relay=new Relay(uri,key,link.Portal.Endpoint);
            return link;
        }
        catch {await link.DisposeAsync();throw;}
    }
    public static async Task<PrivateLink> Open(Func<string,string,Plan?> plan,Func<Plan,CancellationToken,Task<Outcome>> execute,Func<Plan,bool> instant,CancellationToken session)
    {
        if(RelaySetup.Configured) return await OpenRelay(plan,execute,instant,session);
        using var status=await Query("status","--json");
        var root=status.RootElement;
        if(root.GetProperty("BackendState").GetString()!="Running") throw new InvalidOperationException("Sign in and connect Tailscale on both devices first.");
        var self=root.GetProperty("Self");
        string host=self.GetProperty("DNSName").GetString()!.TrimEnd('.');
        if(!host.EndsWith(".ts.net",StringComparison.OrdinalIgnoreCase) || Uri.CheckHostName(host)!=UriHostNameType.Dns)
            throw new InvalidOperationException("Enable MagicDNS and HTTPS certificates in your Tailscale DNS settings.");
        string login=root.GetProperty("User").GetProperty(self.GetProperty("UserID").ToString()).GetProperty("LoginName").GetString()!;
        if(!root.TryGetProperty("CertDomains",out var certs) || certs.ValueKind!=JsonValueKind.Array ||
           !certs.EnumerateArray().Any(x=>string.Equals(x.GetString(),host,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Enable HTTPS certificates under DNS at login.tailscale.com/admin/dns, then reconnect Tailscale.");
        using var existing=await Query("serve","status","--json");
        if(existing.RootElement.GetRawText().Contains("8443",StringComparison.Ordinal))
            throw new InvalidOperationException("Tailscale port 8443 already has a route. No routes were changed. Check for another open Yug window.");
        session.ThrowIfCancellationRequested();
        var uri=new Uri("https://"+host+":8443/");
        var link=new PrivateLink{Portal=new Portal(uri,login,Load(),Store,plan,execute,new Push(PushClient,LoadPushKey(),uri.GetLeftPart(UriPartial.Authority)),instant),Address=uri};
        try
        {
            await link.Portal.Start();
            session.ThrowIfCancellationRequested();
            var p=link.cli=StartCli("serve","--https=8443",link.Portal.Endpoint);
            var ready=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Line(object _,DataReceivedEventArgs e)
            {
                if(e.Data?.Contains(host+":8443",StringComparison.OrdinalIgnoreCase)==true)ready.TrySetResult(true);
            }
            p.OutputDataReceived+=Line;
            p.ErrorDataReceived+=Line;
            p.EnableRaisingEvents=true;
            p.Exited+=(_,_)=>ready.TrySetResult(false);
            p.BeginOutputReadLine();p.BeginErrorReadLine();
            if(!await ready.Task.WaitAsync(TimeSpan.FromSeconds(20),session) || p.HasExited)
                throw new InvalidOperationException("Tailscale Serve could not start. Check HTTPS settings and that private port 8443 is free.");
            return link;
        }
        catch {await link.DisposeAsync();throw;}
    }
    public async ValueTask DisposeAsync()
    {
        if(relay!=null) await relay.DisposeAsync();
        var close=Portal.DisposeAsync();
        try {if(Running) cli!.Kill();} catch(InvalidOperationException) {}
        finally {cli?.Dispose();await close;}
    }
}

public partial class MainWindow
{
    PrivateLink? phone;
    readonly DispatcherTimer phoneTimer=new(){Interval=TimeSpan.FromSeconds(1)};
    void PhoneClick(object sender,RoutedEventArgs e)
    {
        if(!unlocked || busy || listening || page!=Page.Write) return;
        draft=Entry.Text;
        PhoneScreen();
    }
    void PhoneScreen()
    {
        bool on=phone!=null, adding=phone?.Portal.Code!=null;
        Layout(Page.Phone,"PRIVATE CONNECTION",!on?"Use Yug from your phone or another computer":adding?"Pair a device":"Paired: "+string.Join(", ",phone!.Portal.Devices),
           on?(!adding?"Open this address in the paired browser. Keep Yug running and the PC awake. Access stays on when the desktop locks.":
           "iPhone or Android: scan this private code with the camera, then install the Yug app when asked. Mac or Windows: open the address below and type the code. Use your normal browser and finish within five minutes. Keep the code private."):
           RelaySetup.Configured?"Install Yug as an app on iPhone or Android, with notifications, or use it in the browser on Mac and Windows. It uses your own online link, so the phone needs nothing else installed. Turn on phone access with Windows Hello.":
           "Install Yug as an app on iPhone or Android, with notifications, or use it in the browser on Mac and Windows. Connect this PC and each device to your private Tailscale account. Enable MagicDNS and HTTPS certificates in its DNS settings. Turn on private phone access with Windows Hello.",
           !on?"Enable with Windows Hello":adding?"Stop access":"Add another device",
           on?phone!.Address.AbsoluteUri+(adding?"\n\nCode: "+phone.Portal.Code![..4]+"-"+phone.Portal.Code[4..]:""):
           RelaySetup.Configured?"Requests, replies and pairing pass through your online link at "+RelaySetup.Load().Address.Host+", so its hosting and database services could read them. This PC still checks every pairing code and passkey. PowerShell and key management stay on this PC.":
           "Yug uses Tailscale Serve on private port 8443 until you stop access or close Yug. Your PC’s DNS name will appear in public certificate logs. Each action requires that device’s passkey (Face ID, fingerprint, Windows Hello or screen lock). PowerShell and key management stay on this PC.");
        Back.Visibility=Visibility.Visible;Back.Content="Done";
        Remove.Visibility=ShowIf(on?!adding:PrivateLink.Remembered);Remove.Content=on?"Stop access":"Forget all devices";
        if(adding)
        {
            using var code=QRCodeGenerator.GenerateQrCode(phone!.Portal.PairLink,QRCodeGenerator.ECCLevel.M);
            using var png=new PngByteQRCode(code);
            using var stream=new MemoryStream(png.GetGraphic(6));
            var image=new BitmapImage();
            image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.EndInit();
            PairImage.Source=image;PairImage.Visibility=Visibility.Visible;
        }
    }
    async Task TogglePhone(CancellationToken token)
    {
        if(phone!=null)
        {
            if(phone.Portal.Code!=null) await StopPhone();
            else if(await Yug.Owner.Verify(this,"Pair another device with Yug") && !token.IsCancellationRequested) phone?.Portal.Invite();
            if(unlocked)PhoneScreen();
            return;
        }
        if(!await Yug.Owner.Verify(this,RelaySetup.Configured?"Enable phone approvals through your online link until stopped or closed":"Enable private phone and browser approvals through Tailscale until stopped or closed"))
        {Warning("Phone access wasn’t enabled.");return;}
        token.ThrowIfCancellationRequested();
        Warning(RelaySetup.Configured?"Connecting your online link…":"Connecting privately through Tailscale…");
        var link=await PrivateLink.Open(PrepareMobile,RunMobile,AnswersAtOnce,token);
        if(token.IsCancellationRequested){await link.DisposeAsync();return;}
        phone=link;
        phoneTimer.Start();
        PhoneScreen();
    }
    async Task StopPhone()
    {
        phoneTimer.Stop();
        var old=phone;phone=null;
        PairImage.Source=null;PairImage.Visibility=Visibility.Collapsed;
        PhoneButton.Content="Phone & devices";
        if(old!=null) await old.DisposeAsync();
    }
    async void CheckPhone(object? s,EventArgs e)
    {
        if(phone==null)return;
        if(!phone.Running || phone.Portal.Expired)
        {
            await StopPhone();
            if(page==Page.Phone)PhoneScreen();
            Warning("Phone access stopped. Unlock Yug and enable it again to reconnect.");
            return;
        }
        if(phone.Portal.Code==null && page==Page.Phone && PairImage.Source!=null) PhoneScreen();
    }
    async Task ForgetPhone()
    {
        SetBusy(true);
        try
        {
            if(phone!=null){await StopPhone(); if(unlocked)PhoneScreen();return;}
            var ct=session.Token;
            if(!await Yug.Owner.Verify(this,"Stop phone access and remove every paired device")||ct.IsCancellationRequested)return;
            await StopPhone();
            PrivateLink.Forget();
            if(unlocked)PhoneScreen();
        }
        catch(Exception err){Warning(err.Message);}
        finally{SetBusy(false);}
    }
}
