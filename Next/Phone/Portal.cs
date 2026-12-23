using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Fido2NetLib;
using Fido2NetLib.Objects;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Yug;

public record Pairing(string Origin,string Login,byte[] Id,byte[] User,byte[] Key,uint Counter,string Browser,string Name="Device",PushTarget? Push=null,string? Siri=null);   // Siri: hash of this phone's shortcut key
public record MobileRequest(string? Token=null,string? Mode=null,string? Text=null,JsonElement Proof=default);
public sealed class Portal : IAsyncDisposable
{
    readonly Uri origin;
    readonly string login;
    readonly Fido2 fido;
    readonly Func<string,string,Plan?> plan;
    readonly Func<Plan,CancellationToken,Task<Outcome>> execute;
    readonly Func<Plan,bool> instant;
    readonly Push? push;
    readonly Action<IReadOnlyList<Pairing>> save;
    readonly WebApplication server;
    readonly CancellationTokenSource stopping=new();
    readonly SemaphoreSlim gate=new(1);
    // A short code, typed or scanned, that lets one new device pair. It ends after one use,
    // five minutes or five wrong tries.
    (string Code,long Expires,int Tries)? invite;
    readonly string markup;
    const string Cookie="__Host-Yug";
    public const int MaxDevices=8;
    volatile Pairing[] devices;
    CredentialCreateOptions? registration;
    (Plan Action,AssertionOptions Options,long Expires,byte[] Device)? pending;
    // Per device: a next step waiting for approval, and a finished result it may not have seen yet
    // because the phone was locked or the app closed. Both are kept in memory only.
    readonly Dictionary<string,(Plan Next,long Expires)> waiting=new();
    readonly Dictionary<string,(string Title,Outcome Result,long Expires)> finished=new();
    readonly List<Alert> alerts=new();
    readonly Lock memory=new();
    public bool Notifies=>push!=null && devices.Any(d=>d.Push!=null);
    public string? Code=>invite is {} open && Environment.TickCount64<=open.Expires?open.Code:null;
    public string PairLink=>origin.AbsoluteUri+"#"+Code;
    public bool Paired=>devices.Length>0;
    public IReadOnlyList<string> Devices=>devices.Select(d=>d.Name).ToList();
    public bool Expired=>!Paired && Code==null;
    public void Invite()
    {
        if(devices.Length>=MaxDevices) throw new InvalidOperationException($"Yug can pair {MaxDevices} devices. Forget them and pair the ones you use.");
        registration=null;
        invite=(RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZ23456789",8),Environment.TickCount64+300000,0);
    }
    public void EndInvite(){invite=null;registration=null;}
    bool Invited(string? code)
    {
        if(Code is not string expected || invite is not {} open) return false;
        var typed=(code??"").Replace("-","").Replace(" ","").ToUpperInvariant();
        if(CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(typed),Encoding.UTF8.GetBytes(expected))) return true;
        if(open.Tries>=4) EndInvite(); else invite=open with{Tries=open.Tries+1};
        return false;
    }
    // Only a label for the owner's device list.
    static string DeviceName(string agent)=>agent.Contains("iPhone")?"iPhone":agent.Contains("iPad")?"iPad":agent.Contains("Android")?"Android":
        agent.Contains("Macintosh")?"Mac":agent.Contains("Windows")?"Windows PC":"Device";
    public string Endpoint=>server.Urls.Single();
    static string Secret()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public Portal(Uri origin,string login,IReadOnlyList<Pairing> saved,Action<IReadOnlyList<Pairing>> save,Func<string,string,Plan?> plan,Func<Plan,CancellationToken,Task<Outcome>> execute,Push? push=null,Func<Plan,bool>? instant=null)
    {
        if(origin.Scheme!="https" || string.IsNullOrWhiteSpace(login)) throw new ArgumentException("A private HTTPS address is required.");
        this.origin=origin;
        this.login=login;
        this.plan=plan;
        this.execute=execute;
        this.push=push;
        this.instant=instant??(_=>false);
        this.save=save;
        if(saved.Any(d=>d.Origin!=origin.AbsoluteUri || d.Login!=login))
            throw new InvalidOperationException("Your phone link’s address changed. Forget your paired devices before pairing again.");
        devices=[..saved];
        if(!Paired) Invite();
        fido=new Fido2(new Fido2Configuration {RPID=origin.Host,RPName="Yug",Origins=new HashSet<string>{origin.GetLeftPart(UriPartial.Authority)}, Timeout=60000 });
        using var reader=new StreamReader(typeof(Portal).Assembly.GetManifestResourceStream("Phone.Mobile.html")!);
        markup=reader.ReadToEnd();
        var builder=WebApplication.CreateSlimBuilder(new WebApplicationOptions{Args=[],ContentRootPath=AppContext.BaseDirectory});
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>{
            k.AddServerHeader=false;
            k.Listen(IPAddress.Loopback,0);
            k.Limits.MaxRequestBodySize=65536;
            k.Limits.MaxConcurrentConnections=16;
        });
        server=builder.Build();
        server.Run(Handle);
    }
    public Task Start()=>server.StartAsync(stopping.Token);

    async Task Handle(HttpContext ctx)
    {
        var req=ctx.Request;
        var res=ctx.Response;
        var nonce=Secret();
        res.Headers.CacheControl="no-store";
        res.Headers["Referrer-Policy"]="no-referrer";
        res.Headers["X-Content-Type-Options"]="nosniff";
        res.Headers["Content-Security-Policy"]=$"default-src 'none'; style-src 'nonce-{nonce}'; script-src 'nonce-{nonce}'; connect-src 'self'; img-src 'self'; manifest-src 'self'; worker-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        if(stopping.IsCancellationRequested || !string.Equals(req.Headers["Tailscale-User-Login"].ToString(),login,StringComparison.OrdinalIgnoreCase))
        {res.StatusCode=403;return;}
        if(req.Method=="GET" && req.Path=="/")
        {
            res.ContentType="text/html; charset=utf-8";
            await res.WriteAsync(markup.Replace("YUG_NONCE",nonce));
            return;
        }
        if(req.Method=="GET" && Asset(req.Path.Value!) is var (type,bytes))
        {
            res.ContentType=type;
            await res.Body.WriteAsync(bytes);
            return;
        }
        if(req.Method!="POST" || !req.HasJsonContentType() || req.Path!="/siri" && req.Headers.Origin.ToString()!=origin.GetLeftPart(UriPartial.Authority))   // Siri uses its own key, not the browser's cookie
        {res.StatusCode=403;return;}
        if(req.Path=="/state" && Device(ctx) is Pairing viewer) {await res.WriteAsJsonAsync(State(viewer));return;}   // readable while other work runs
        if(!await gate.WaitAsync(0)){res.StatusCode=409;return;}
        try
        {
            var body=await req.ReadFromJsonAsync<MobileRequest>() ?? throw new InvalidDataException();
            var result=await Process(req.Path.Value!,body,ctx);
            await res.WriteAsJsonAsync(result);
        }
        catch(Exception)
        {
            if(!res.HasStarted) {res.StatusCode=400;await res.WriteAsJsonAsync(new{error="Couldn’t verify or complete the request. Review again, or reconnect from the PC."});}
        }
        finally {gate.Release();}
    }
    const string Manifest="""{"id":"/","name":"Yug","short_name":"Yug","start_url":"/","scope":"/","display":"standalone","background_color":"#08141c","theme_color":"#08141c","icons":[{"src":"/icon-192.png","sizes":"192x192","type":"image/png"},{"src":"/icon-512.png","sizes":"512x512","type":"image/png"},{"src":"/icon-512.png","sizes":"512x512","type":"image/png","purpose":"maskable"}]}""";
    static (string Type,byte[] Bytes)? Asset(string path)
    {
        if(path=="/app.webmanifest") return ("application/manifest+json",Encoding.UTF8.GetBytes(Manifest));
        if(path is not ("/sw.js" or "/icon-180.png" or "/icon-192.png" or "/icon-512.png")) return null;
        using var stream=typeof(Portal).Assembly.GetManifestResourceStream("Phone."+path[1..])!;
        using var copy=new MemoryStream();
        stream.CopyTo(copy);
        return (path=="/sw.js"?"text/javascript; charset=utf-8":"image/png",copy.ToArray());
    }

    Pairing? Device(HttpContext ctx)=>ctx.Request.Cookies[Cookie] is {Length:>0} cookie?devices.FirstOrDefault(d=>d.Browser==cookie):null;
    object State(Pairing user)
    {
        lock(memory)
        {
            var now=Environment.TickCount64;
            object? result=finished.TryGetValue(user.Browser,out var f) && f.Expires>now?new{title=f.Title,output=f.Result.Text}:null;
            return new {ok=true,push=push?.PublicKey,notified=user.Push!=null,result,next=Next(user),
                alerts=alerts.Select(a=>new{id=a.Id,title=a.Title,body=a.Body,request=a.Request,tel=a.Tel,at=a.At}).Reverse().ToArray()};
        }
    }
    string? Next(Pairing user){lock(memory) return waiting.TryGetValue(user.Browser,out var w) && w.Expires>Environment.TickCount64?w.Next.Title:null;}
    void Update(Pairing changed)
    {
        var all=devices.Select(d=>d.Id.SequenceEqual(changed.Id)?changed:d).ToArray();
        save(all);
        devices=all;
    }

    // Adds the alert to the app and notifies every paired device that turned notifications on.
    public async Task Alert(Alert alert)
    {
        lock(memory) {alerts.RemoveAll(a=>a.Id==alert.Id);alerts.Add(alert);if(alerts.Count>20) alerts.RemoveAt(0);}
        await Task.WhenAll(devices.Select(d=>Notify(d,alert)));
    }
    async Task Notify(Pairing device,Alert alert)
    {
        if(push==null || device.Push is not PushTarget target) return;
        try
        {
            if(await push.Send(target,alert,stopping.Token)) return;
            // The phone removed the app or its permission; it can turn notifications on again.
            await gate.WaitAsync(stopping.Token);
            try {if(devices.FirstOrDefault(d=>d.Id.SequenceEqual(device.Id)) is Pairing now && now.Push==target) Update(now with{Push=null});}
            finally {gate.Release();}
        }
        catch(Exception ex) when(ex is HttpRequestException or OperationCanceledException or IOException or CryptographicException) { }   // offline; the alert still shows in the app
    }

    // Runs approved work even if the phone locks meanwhile, keeps the result for it and,
    // when it probably isn't looking any more, tells it with a notification.
    async Task<object> Finish(Plan action,Pairing user,HttpContext ctx,CancellationToken ct)
    {
        var started=Environment.TickCount64;
        lock(memory) {waiting.Remove(user.Browser);finished.Remove(user.Browser);}
        var title=action.Kind==Job.Ask?"Yug’s reply":action.Kind==Job.MailSend?"Email":"Request complete";
        Outcome done;
        try {done=await execute(action,ct);}
        catch(Exception ex) when(!ct.IsCancellationRequested)
        {title="Not finished";done=new(ex is TaskCanceledException?"The request timed out. Check before trying again.":ex.Message);}
        var expires=Environment.TickCount64+1800000;
        lock(memory)
        {
            finished[user.Browser]=(title,done,expires);
            if(done.Next!=null) waiting[user.Browser]=(done.Next,expires);
        }
        if(ctx.RequestAborted.IsCancellationRequested || Environment.TickCount64-started>8000)
            _=Notify(user,done.Next!=null?new Alert("Yug needs your approval",done.Next.Title):new Alert(title=="Not finished"?title:"Yug has finished","Open Yug to see the result."));
        return new {title,output=done.Text,next=done.Next?.Title};
    }
    static bool Allowed(Plan p)=>p.Kind is Job.App or Job.Folder or Job.Website or Job.Search or Job.Find or Job.Note or Job.CreateFolder or Job.Status or Job.Lock or Job.Ask
        or Job.Remind or Job.Reminders or Job.ClearReminders or Job.MailRead or Job.MailDraft or Job.MailSend or Job.SaveContact or Job.DeleteContact
        or Job.Remember or Job.Recall or Job.Forget or Job.Focus or Job.EndFocus or Job.Log or Job.Wrap or Job.Weekly or Job.Prep || p.Kind==Job.Batch && p.Steps!.All(s=>s.Kind!=Job.Batch && Allowed(s));

    // "Hey Siri, Yug": the shortcut's key can only start things that reveal nothing private. Everything
    // else waits in the app for this phone's passkey, so a leaked key can't read or approve anything.
    static bool SiriRuns(Plan p)=>p.Kind is Job.Status or Job.Remind or Job.Focus or Job.EndFocus;
    async Task<object> Siri(string? key,string? text,CancellationToken ct)
    {
        var hash=Hash(key??"");
        var user=devices.FirstOrDefault(d=>d.Siri is string saved && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(saved),Encoding.ASCII.GetBytes(hash)));
        if(user==null) return new {say="This shortcut isn’t connected any more. Open Yug on your phone and set up Siri again."};
        if(string.IsNullOrWhiteSpace(text)) return new {say="I didn’t hear a request. Try again."};
        Plan? asked;
        try {asked=plan("local",Planner.Clean(text));} catch(ArgumentException ex) {return new {say=ex.Message};}
        if(asked==null || asked.Kind==Job.MailSend || asked.Kind!=Job.Call && !Allowed(asked)) return new {say="I can’t do that from the phone. Try “remind me at 5 to call Amit” or “check my email”."};
        if(asked.Kind==Job.Call)
        {
            if(user.Push==null) return new {say="Turn on notifications in the Yug app first, so I can show the call button."};
            _=Alert(new Alert("Call "+asked.Target,asked.Data){Tel=asked.Data});
            return new {say=$"Tap the notification to call {asked.Target}."};
        }
        if(SiriRuns(asked))
        {
            try {var done=await execute(asked,ct);return new {say=done.Spoken??done.Text};}
            catch(Exception ex) when(!ct.IsCancellationRequested) {return new {say=ex.Message};}
        }
        lock(memory) {waiting[user.Browser]=(asked,Environment.TickCount64+600000);finished.Remove(user.Browser);}
        _=Notify(user,new Alert("Yug needs your approval",asked.Title));
        return new {say=user.Push!=null?"Tap the notification to approve it.":"Open Yug on your phone to approve it."};
    }
    static string Hash(string s)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));

    async Task<object> Process(string route,MobileRequest body,HttpContext ctx)
    {
        var ct=stopping.Token;
        ct.ThrowIfCancellationRequested();
        if(route=="/siri") return await Siri(body.Token,body.Text,ct);
        if(route is "/register" or "/pair")
        {
            if(!Invited(body.Token)) return new {error="That code isn’t valid. In Yug on your PC, open Phone & devices and get a fresh code."};
            if(route=="/register")
            {
                registration=fido.RequestNewCredential(new RequestNewCredentialParams {
                    User=new Fido2User{Name="Yug",DisplayName="Yug on my PC",Id=RandomNumberGenerator.GetBytes(32)},
                    AuthenticatorSelection=new AuthenticatorSelection{AuthenticatorAttachment=AuthenticatorAttachment.Platform,
                       UserVerification=UserVerificationRequirement.Required,ResidentKey=ResidentKeyRequirement.Required},
                    AttestationPreference=AttestationConveyancePreference.None
                });
                return new {options=registration};
            }
            if(registration==null) throw new InvalidOperationException();
            var options=registration;
            registration=null;
            var credential=await fido.MakeNewCredentialAsync(new MakeNewCredentialParams{
                OriginalOptions=options,AttestationResponse=body.Proof.Deserialize<AuthenticatorAttestationRawResponse>()!,
                IsCredentialIdUniqueToUserCallback=(_,_)=>Task.FromResult(true)
            },ct);
            ct.ThrowIfCancellationRequested();
            if(Code==null) throw new InvalidOperationException();
            var item=new Pairing(origin.AbsoluteUri,login,credential.Id,options.User.Id,credential.PublicKey,credential.SignCount,Secret(),DeviceName(ctx.Request.Headers.UserAgent.ToString()));
            Pairing[] all=[..devices,item];
            save(all);
            devices=all;
            EndInvite();
            ctx.Response.Cookies.Append(Cookie,item.Browser,new CookieOptions{Path="/",Secure=true,HttpOnly=true,SameSite=SameSiteMode.Strict,MaxAge=TimeSpan.FromDays(180)});
            return new {ok=true};
        }
        if(Device(ctx) is not Pairing user)
            return new {error="This browser isn’t paired with Yug yet.",unpaired=true};
        switch(route)
        {
            case "/subscribe":
                if(push==null) throw new InvalidOperationException();
                var keys=body.Proof.GetProperty("keys");
                var target=new PushTarget(body.Proof.GetProperty("endpoint").GetString()!,keys.GetProperty("p256dh").GetString()!,keys.GetProperty("auth").GetString()!);
                if(!Push.Valid(target)) return new {error="This browser’s notification service isn’t supported. Use Safari, Chrome, Edge or Firefox."};
                if(!await push.Send(target,new Alert("Yug notifications are on","Reminders, email that needs you and approvals will appear here."),ct))
                    return new {error="The notification service refused this device. Try again."};
                Update(user with{Push=target});
                return new {ok=true};
            case "/unsubscribe":
                Update(user with{Push=null});
                return new {ok=true};
            case "/siri-key":   // a new key replaces the old one; only its hash is kept
                var secret=Secret();
                Update(user with{Siri=Hash(secret)});
                return new {ok=true,key=secret,address=new Uri(origin,"siri").AbsoluteUri};
            case "/seen":
                lock(memory) finished.Remove(user.Browser);
                return new {ok=true};
            case "/dismiss":
                lock(memory) {if(string.IsNullOrEmpty(body.Token)) waiting.Remove(user.Browser); else alerts.RemoveAll(a=>a.Id==body.Token);}
                return new {ok=true};
            case "/cancel":
                if(pending is {} mine && mine.Device.SequenceEqual(user.Id)) pending=null;
                return new {ok=true};
            case "/review":
                pending=null;
                if(body.Mode is not ("local" or "ai" or "waiting")) throw new ArgumentException();
                Plan? candidate;
                if(body.Mode=="waiting")
                {
                    lock(memory) candidate=waiting.TryGetValue(user.Browser,out var w) && w.Expires>Environment.TickCount64?w.Next:null;
                    if(candidate==null) return new {error="That approval has expired. Ask Yug again."};
                }
                else try {candidate=plan(body.Mode,Planner.Clean(body.Text??""));} catch(ArgumentException ex) {return new {error=ex.Message};}
                // The phone itself asks before it dials, so a call needs no passkey.
                if(candidate is {Kind:Job.Call,Data.Length:>0}) return new {title="Call "+candidate.Target,output=candidate.Data,tel=candidate.Data};
                // Sending an email is only ever the follow-up to a draft shown on this device.
                if(candidate==null || !Allowed(candidate) || candidate.Kind==Job.MailSend && body.Mode!="waiting")
                    return new {error=body.Mode=="ai"?"Add an OpenAI API key in Yug on the PC first.":"Try “Check my email”, “Remind me at 5 to call Amit”, “What do you remember?” or “Check PC status”. Allow OpenAI in Yug’s Settings on the PC to ask anything. Advanced actions are PC-only."};
                if(instant(candidate)) return await Finish(candidate,user,ctx,ct);
                var challenge=fido.GetAssertionOptions(new GetAssertionOptionsParams{
                    AllowedCredentials=[new PublicKeyCredentialDescriptor(user.Id)],UserVerification=UserVerificationRequirement.Required});
                pending=(candidate,challenge,Environment.TickCount64+90000,user.Id);
                return new {title=candidate.Title,details=candidate.Description,options=challenge};
            case "/approve":
                var task=pending??throw new InvalidOperationException();
                if(!task.Device.SequenceEqual(user.Id)) throw new InvalidOperationException();   // another device's review
                pending=null;
                if(task.Expires<Environment.TickCount64) throw new InvalidOperationException();
                var proof=body.Proof.Deserialize<AuthenticatorAssertionRawResponse>()!;
                if(!proof.RawId.SequenceEqual(user.Id)) throw new InvalidOperationException();
                var result=await fido.MakeAssertionAsync(new MakeAssertionParams{
                    OriginalOptions=task.Options, AssertionResponse=proof,StoredPublicKey=user.Key,
                    StoredSignatureCounter=user.Counter,
                    IsUserHandleOwnerOfCredentialIdCallback=(p,_)=>Task.FromResult(p.UserHandle.SequenceEqual(user.User) && p.CredentialId.SequenceEqual(user.Id))
                },ct);
                ct.ThrowIfCancellationRequested();
                if(task.Expires<Environment.TickCount64 || !result.CredentialId.SequenceEqual(user.Id)) throw new InvalidOperationException();
                if(result.SignCount!=user.Counter)
                {
                    user=user with{Counter=result.SignCount};
                    Update(user);
                }
                ct.ThrowIfCancellationRequested();
                return await Finish(task.Action,user,ctx,ct);
            default: throw new InvalidOperationException();
        }
    }
    public async ValueTask DisposeAsync()
    {
        stopping.Cancel();
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try {await server.StopAsync(deadline.Token).ConfigureAwait(false);} finally {await server.DisposeAsync().ConfigureAwait(false);}
    }
}
