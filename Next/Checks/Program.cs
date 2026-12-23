using Yug;
using System.Net;
using System.Text.Json;

int count=0;
void Assert(bool result,string name)
{
    if(!result && Environment.GetEnvironmentVariable("YUG_ALL")!=null) {Console.WriteLine("FAIL "+name);return;}
    if(!result) throw new Exception(name);
    Console.WriteLine("PASS "+name);count++;
}
var planner=new Planner("/profile","/desktop","/documents","/downloads","/pictures","/system","/windows");
foreach(var example in Planner.Examples) Assert(planner.Local(example)!=null,example);
Assert(planner.Local("Yug, please open Calculator.")?.Target==Path.Combine("/system","calc.exe"),"dictation");
Assert(planner.Local("Open Calculator && exit")==null,"no appended command");
Assert(planner.Local("take a note: a & b")?.Data=="a & b","literal notes");
Assert(planner.Local("Search the web for x&y")?.Target.EndsWith("x%26y")==true,"URL encoding");
Assert(Talk.Hear("Karo.")==Answer.Yes && Talk.Hear("go  ahead")==Answer.Yes && Talk.Hear("Do it!")==Answer.Yes,"spoken yes");
Assert(Talk.Hear("mat karo")==Answer.No && Talk.Hear("Cancel")==Answer.No,"spoken no");
Assert(Talk.Hear("do not open it")==null && Talk.Hear("")==null,"other speech is not an answer");
Assert(Talk.Question(planner.Local("Open Calculator")!)=="Can I open Calculator?","spoken question");
Assert(Talk.Question(planner.Local("Search the web for x&y")!)=="Can I search the web for x&y?","spoken search");
Assert(Talk.NeedsHello(Planner.Command("Get-Date")) && !Talk.NeedsHello(planner.Local("Lock my PC")!),"PowerShell keeps Hello");
foreach(string bad in new[]{"cmd.exe /c dir","run powershell","lock my pc","Approve","open file:///foo.com","open https://test.com@evil.com","open http://a.com","open javascript:alert(1)","open ms-settings:","powershell: whoami"})
    Assert(planner.Suggestion(bad)==null,"reject "+bad);
foreach(string bad in new[]{"../Foo","../","D:\\secret","con.txt","..","a/b","x|y","a\u202Etxt"})
{
    try {planner.Local("Create folder "+bad); throw new Exception("unsafe: "+bad);}
    catch(ArgumentException) {Assert(true,"invalid folder");}
}
Assert(planner.Local("Open Microsoft Word") is { Kind: Job.Lookup, Target: "winword.exe" },"Word needs lookup");
Assert(planner.Local("Open app firefox.exe") is { Kind: Job.Lookup, Target: "firefox.exe" },"registered exe");
Assert(planner.Local("Open app ../bad.exe")==null,"no path traversal in registry");
Assert(planner.Suggestion("Open Chrome")==null,"AI cannot start a registry lookup");
Assert(Planner.Command("Get-Date").Target=="Get-Date","literal command");
foreach(string bad in new[]{"first\nsecond","a\tb","a\u200bb","a\u202eb", new string('a',1801)})
{
    try { Planner.Command(bad); throw new Exception("invalid command accepted"); }
    catch(ArgumentException){ Assert(true,"reject hidden, multi-line or oversized command"); }
}
var gate=new Gate();
var note=planner.Local("Take a note Hello")!;
int executed=0;
Task Run(Plan p){executed++;return Task.CompletedTask;}
Task<bool> Yes(Plan p)=>Task.FromResult(true);
gate.Set(note);
Assert(executed==0,"review alone");
Assert(!await gate.Approve(_=>Task.FromResult(false),Run) && executed==0,"failed owner verification");
gate.Set(null);
Assert(!await gate.Approve(Yes,Run) && executed==0,"cancel");
gate.Set(note);
var delay=new TaskCompletionSource<bool>();
var pending=gate.Approve(_=>delay.Task,Run);
Assert(!await gate.Approve(Yes,Run),"double click");
gate.Set(null);
gate.Set(note);
delay.SetResult(true);
Assert(!await pending && executed==0,"lock or re-review during verification");
Assert(await gate.Approve(Yes,Run) && executed==1,"one approved action");
Assert(!await gate.Approve(Yes,Run) && executed==1,"no replay");
gate.Set(note);
try {await gate.Approve(_=>throw new Exception("Hello unavailable"),Run);}catch(Exception e) when(e.Message=="Hello unavailable") {}
Assert(executed==1,"verification errors fail closed");
var handler=new FakeHandler();
using var http=new HttpClient(handler);
var ai=Assistant.Review("help");
gate.Set(ai);
await gate.Approve(_=>Task.FromResult(false),_=>Assistant.Ask(http,"test",ai.Target,default));
Assert(handler.Calls==0,"AI decline sends nothing");
await gate.Approve(Yes,async task=>{
    var reply=await Assistant.Ask(http,"test",task.Target,default);
    gate.Set(planner.Suggestion(reply.Proposal));
});
Assert(handler.Calls==1 && gate.Pending?.Kind==Job.App && executed==1,"mock AI needs fresh approval");
Assert(await gate.Approve(Yes,Run) && executed==2,"second approval");
gate.Set(note);
try {await gate.Approve(Yes,p=>throw new IOException("write failed"));}catch(IOException) {}
Assert(gate.Pending==null && !await gate.Approve(Yes,Run),"failed work cannot be replayed");
var mobileRuns=0;
var url=new Uri("https://pc.example.test:8443/");
var device=new Pairing(url.AbsoluteUri,"owner",[1],[2],[3],0,"example-cookie");
await using(var portal=new Portal(url,"owner",[device],_=>{},(m,t)=>t=="command"?Planner.Command("Get-Date"):planner.Local(t),
    (p,t)=>{mobileRuns++;return Task.FromResult(new Outcome("ok"));}))
{
    await portal.Start();
    using var browser=new HttpClient(new HttpClientHandler{UseCookies=false,UseProxy=false}){BaseAddress=new Uri(portal.Endpoint)};
    async Task<(int Code,string Text)> Send(string path,object body,string login="owner",string cookie="example-cookie",string origin="https://pc.example.test:8443")
    {
        using var message=new HttpRequestMessage(HttpMethod.Post,path);
        message.Headers.Add("Origin",origin);
        message.Headers.Add("Tailscale-User-Login",login);
        message.Headers.Add("Cookie","__Host-Yug="+cookie);
        message.Content=System.Net.Http.Json.JsonContent.Create(body);
        using var response=await browser.SendAsync(message);
        return ((int)response.StatusCode,await response.Content.ReadAsStringAsync());
    }
    Assert(browser.BaseAddress.IsLoopback,"phone listens only on local proxy");
    var request=new {mode="local",text="Open Calculator"};
    Assert((await Send("review",request,login:"another")).Code==403,"reject other Tailscale users");
    Assert((await Send("review",request,origin:"https://other.test")).Code==403,"require exact HTTPS origin");
    Assert((await Send("review",request,cookie:"none")).Text.Contains("error"),"paired browser required");
    Assert((await Send("review",new {mode="local",text="command"})).Text.Contains("error"),"reject a shell plan on phone");
    Assert((await Send("review",request)).Text.Contains("challenge"),"phone prepares a passkey review");
    Assert((await Send("cancel",new{})).Code==200,"phone cancels");
    Assert((await Send("approve",new{})).Code==400 && mobileRuns==0,"no work after cancelling phone review");
    await Send("review",request);
    Assert((await Send("approve",new{})).Code==400 && mobileRuns==0,"no work without passkey approval");
    Assert((await Send("register",new{token="ABCD2345"})).Text.Contains("error") && portal.Code==null,"no pairing unless the PC invites a device");
}
// Two software passkeys stand in for an Android phone and a Mac, paired and approving for real.
IReadOnlyList<Pairing> savedDevices=[]; mobileRuns=0;
await using(var portal=new Portal(url,"owner",[],d=>savedDevices=d,(m,t)=>planner.Local(t),(p,t)=>{mobileRuns++;return Task.FromResult(new Outcome("ran "+p.Kind));}))
{
    await portal.Start();
    using var android=new TestDevice(portal.Endpoint,"Mozilla/5.0 (Linux; Android 16) Chrome/140");
    using var mac=new TestDevice(portal.Endpoint,"Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) Safari/605");
    Assert((await android.Send("state",new{})).GetProperty("unpaired").GetBoolean(),"a new browser is asked for a code");
    var firstCode=portal.Code!;
    Assert(await android.Pair(firstCode) && portal.Devices.SequenceEqual(["Android"]) && portal.Code==null,"Android pairs with a code that works once");
    Assert(!await mac.Pair(firstCode) && portal.Devices.Count==1,"a used code cannot pair another device");
    portal.Invite();
    Assert(await mac.Pair(portal.Code![..4].ToLowerInvariant()+"-"+portal.Code[4..]) && portal.Devices.SequenceEqual(["Android","Mac"]) && savedDevices.Count==2,"Mac pairs with a typed code beside the phone");
    Assert(await android.Ask("Check PC status",android)=="ran Status" && await mac.Ask("पीसी लॉक करो",mac)=="ran Lock" && mobileRuns==2,"both devices approve their own requests");
    Assert(await android.Ask("Open Calculator",mac)==null && mobileRuns==2,"one device cannot approve another's request");
    portal.Invite();
    for(int i=0;i<5;i++) await mac.Send("register",new{token="WRONG"+i});
    Assert(portal.Code==null,"five wrong codes end the invitation");
}
await using(var restored=new Portal(url,"owner",savedDevices,_=>{},(m,t)=>null,(p,t)=>Task.FromResult(new Outcome(""))))
    Assert(restored.Paired && restored.Code==null && restored.Devices.Count==2,"paired devices are remembered and no code is open");
// ---- The phone app: notifications, results and follow-up approvals ----
using(var sender=System.Security.Cryptography.ECDiffieHellman.Create(new System.Security.Cryptography.ECParameters{Curve=System.Security.Cryptography.ECCurve.NamedCurves.nistP256,
    D=Mime.FromBase64Url("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"),Q=new(){X=Mime.FromBase64Url("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8")[1..33],Y=Mime.FromBase64Url("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8")[33..]}}))
{
    var sealed_=Push.Encrypt(new("","BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4","BTBZMqHH6r4Tts7J_aSIgg"),"When I grow up, I want to be a watermelon"u8.ToArray(),sender,Mime.FromBase64Url("DGv6ra1nlYgDCS1FRnbzlw"));
    Assert(Mime.Base64Url(sealed_)=="DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN","notification encryption matches the RFC 8291 example");
}
using(var theirs=System.Security.Cryptography.ECDiffieHellman.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256))
{
    var q=theirs.ExportParameters(false).Q;
    object Subscription(string endpoint)=>new{endpoint,keys=new{p256dh=Mime.Base64Url([4,..q.X!,..q.Y!]),auth=Mime.Base64Url(new byte[16])}};
    var pushFake=new PushHandler();
    IReadOnlyList<Pairing> stored=[]; var ran=new List<Job>();
    var letter=new Plan(Job.MailSend,"priya@example.com","To: priya@example.com");
    await using var portal=new Portal(url,"owner",[],d=>stored=d,(m,t)=>t=="send"?letter:t=="chat"?Assistant.Review(t):t.StartsWith("reply")?MailDesk.ReplyPlan(t):planner.Local(t),
        (p,t)=>{ran.Add(p.Kind);return p.Kind==Job.Find?throw new IOException("disk problem"):Task.FromResult(new Outcome("did "+p.Kind,p.Kind==Job.MailDraft?letter:null));},
        new Push(new HttpClient(pushFake),Push.NewKey(),"https://pc.example.test:8443"),p=>p.Kind==Job.Ask);
    await portal.Start();
    using var phone=new TestDevice(portal.Endpoint,"Mozilla/5.0 (iPhone; CPU iPhone OS 19_0 like Mac OS X)");
    using var other=new TestDevice(portal.Endpoint,"Mozilla/5.0 (Linux; Android 16) Chrome/140");
    await phone.Pair(portal.Code!); portal.Invite(); await other.Pair(portal.Code!);
    foreach(var bad in new[]{"http://web.push.apple.com/x","https://localhost/x","https://web.push.apple.com.evil.test/x","https://fcm.googleapis.com:444/x","https://192.168.1.1/x"})
        Assert((await phone.Send("subscribe",new{proof=Subscription(bad)})).TryGetProperty("error",out _) && pushFake.Seen.Count==0,"refuse notification address "+bad);
    Assert((await phone.Send("subscribe",new{proof=Subscription("https://web.push.apple.com/abc")})).TryGetProperty("ok",out _) && portal.Notifies && stored[0].Push!=null && pushFake.Seen.Count==1,"iPhone turns notifications on");
    Assert(pushFake.Seen[0].StartsWith("https://web.push.apple.com/abc vapid t=") && pushFake.Body.Length>100 && !System.Text.Encoding.UTF8.GetString(pushFake.Body).Contains("Reminders"),"notification is signed and unreadable to the push service");
    await portal.Alert(new Alert("Priya","Q4 budget","Reply to Priya saying "));
    var state=await phone.Send("state",new{});
    Assert(pushFake.Seen.Count==2 && state.GetProperty("notified").GetBoolean() && state.GetProperty("alerts")[0].GetProperty("request").GetString()=="Reply to Priya saying ","an alert notifies the phone and shows in the app");
    Assert(await phone.Ask("reply to Priya",phone)=="did MailDraft" && ran.SequenceEqual([Job.MailDraft]),"a reply is prepared but not sent");
    state=await phone.Send("state",new{});
    Assert(state.GetProperty("next").GetString()=="Send this email?" && state.GetProperty("result").GetProperty("output").GetString()=="did MailDraft","result and next approval survive closing the app");
    Assert((await other.Send("state",new{})).GetProperty("next").ValueKind==JsonValueKind.Null && (await other.Send("review",new{mode="waiting"})).TryGetProperty("error",out _),"another device can't see or use that approval");
    Assert((await phone.Send("review",new{mode="local",text="send"})).TryGetProperty("error",out _),"sending is only possible after a reviewed draft");
    Assert(await phone.Ask("",phone,"waiting")=="did MailSend" && ran.Count==2,"the email is sent after its own passkey approval");
    Assert((await phone.Send("review",new{mode="waiting"})).TryGetProperty("error",out _),"an approved email can't be sent twice");
    var chatReply=await phone.Send("review",new{mode="local",text="chat"});
    Assert(chatReply.GetProperty("output").GetString()=="did Ask" && !chatReply.TryGetProperty("options",out _),"an allowed question is answered at once");
    Assert(await phone.Ask("find file invoice",phone)=="disk problem","a failure is reported on the phone");
    Assert(await phone.Ask("Open Downloads and then lock my PC",phone)=="did Batch","several steps with one approval on the phone");
    Assert((await phone.Send("review",new{mode="local",text="remind me to call Amit"})).GetProperty("error").GetString()!.Contains("When"),"the phone is asked for a missing time");
    pushFake.Gone=true;
    await portal.Alert(new Alert("x","y"));
    Assert(!portal.Notifies && stored[0].Push==null,"a removed app stops getting notifications");
    using var get=new HttpClient(){BaseAddress=new Uri(portal.Endpoint)};
    Assert((await get.GetAsync("/app.webmanifest")).StatusCode==HttpStatusCode.Forbidden,"app files need the owner's Tailscale account too");
    get.DefaultRequestHeaders.Add("Tailscale-User-Login","owner");
    foreach(var (file,type) in new[]{("app.webmanifest","application/manifest+json"),("sw.js","text/javascript"),("icon-180.png","image/png"),("icon-512.png","image/png")})
    { using var r=await get.GetAsync("/"+file); Assert(r.IsSuccessStatusCode && r.Content.Headers.ContentType!.MediaType==type && (await r.Content.ReadAsByteArrayAsync()).Length>200,"app file "+file); }
}
// ---- Calls ----
Contact[] people=[new("Amit Shah","+919876543210"),new("Priya","0791234567"),new("Priyanka","112233")];
foreach(var ask in new[]{"call Amit","Yug, call Amit Shah","phone omit","please call amit from my phone","Amit ko call karo","अमित को कॉल करो"})
    Assert(planner.Local(ask) is {Kind:Job.Call,Data:""} found && (ask[0]>127 || Contacts.Resolve(found,people) is {Target:"Amit Shah",Data:"+919876543210"}),"call request: "+ask);
Assert(Contacts.Resolve(planner.Local("call priya")!,people).Target=="Priya" && planner.Local("call 98765 43210")?.Data=="9876543210","exact name first, or a number");
try{Contacts.Resolve(planner.Local("call Zubin")!,people);Assert(false,"unknown person");}catch(ArgumentException e){Assert(e.Message.Contains("Save contact Zubin"),"an unknown person is never guessed");}
Assert(planner.Local("Save contact Amit Shah +91 98765 43210") is {Kind:Job.SaveContact,Target:"Amit Shah",Data:"+919876543210"} && planner.Local("save Priya's number as 079-1234567") is {Kind:Job.SaveContact,Target:"Priya",Data:"0791234567"} && planner.Local("delete contact Priya")?.Kind==Job.DeleteContact,"save and delete a contact");
Assert(planner.Local("remind me at 5 pm to call Amit")?.Kind==Job.Remind && planner.Local("call me when the long quarterly report is ready please")==null,"reminders and ordinary sentences are not calls");

// ---- Online phone link: the real relay on this PC, with software passkeys standing in for phones ----
{
    var folder=AppContext.BaseDirectory; while(!Directory.Exists(Path.Combine(folder,"Relay","api"))) folder=Path.GetDirectoryName(folder)!;
    var key=Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    var start=new System.Diagnostics.ProcessStartInfo("node","server.js"){WorkingDirectory=Path.Combine(folder,"Relay"),UseShellExecute=false,CreateNoWindow=true};
    start.Environment["YUG_KEY"]=key; start.Environment["PORT"]="38474"; start.Environment.Remove("KV_REST_API_URL"); start.Environment.Remove("UPSTASH_REDIS_REST_URL"); start.Environment.Remove("MONGODB_URI");
    using var node=System.Diagnostics.Process.Start(start)!;
    try
    {
        var link=new Uri("http://127.0.0.1:38474/"); using var web=new HttpClient{BaseAddress=link};
        for(int i=0;i<50;i++) try{ (await web.GetAsync("")).Dispose(); break; }catch(HttpRequestException){ await Task.Delay(100); }
        IReadOnlyList<Pairing> kept=[]; int done=0;
        await using var portal=new Portal(url,Relay.Login,[],d=>kept=d,(m,t)=>planner.Local(t) is Plan p?Contacts.Resolve(p,people):null,(p,t)=>{done++;return Task.FromResult(new Outcome("ran "+p.Kind));});
        await portal.Start();
        using(var page=await web.GetAsync("")) { var html=await page.Content.ReadAsStringAsync(); Assert(html.Contains("<title>Yug</title>") && !html.Contains("YUG_NONCE") && page.Headers.GetValues("Content-Security-Policy").Single().Contains("frame-ancestors 'none'"),"the link serves the phone app"); }
        foreach(var name in new[]{"sw.js","app.webmanifest","icon-192.png"}) { using var f=await web.GetAsync(name); Assert(f.IsSuccessStatusCode,"link file "+name); }
        foreach(var name in new[]{"Mobile.html","sw.js","icon-180.png","icon-192.png","icon-512.png"}) Assert(File.ReadAllBytes(Path.Combine(folder,"Phone",name)).SequenceEqual(File.ReadAllBytes(Path.Combine(folder,"Relay","app",name))),"the link has the current "+name);
        using(var f=await web.GetAsync("server.js")) Assert(f.StatusCode==HttpStatusCode.NotFound,"nothing else is served");
        foreach(var route in new[]{"pc/pull","pc/reply"}) { using var bad=await web.PostAsync(route,System.Net.Http.Json.JsonContent.Create(new{})); Assert(bad.StatusCode==HttpStatusCode.Unauthorized,"only this PC can use "+route); }
        try{ await Relay.Check(link,new string('x',64),default); Assert(false,"wrong key"); }catch(InvalidOperationException e){ Assert(e.Message.Contains("key"),"a wrong key is reported"); }
        await Relay.Check(link,key,default);
        await using var relay=new Relay(link,key,portal.Endpoint);
        using var phone=new TestDevice(link.AbsoluteUri,"Mozilla/5.0 (iPhone; CPU iPhone OS 19_0 like Mac OS X)");
        using var thief=new TestDevice(link.AbsoluteUri,"Mozilla/5.0 (Linux; Android 16) Chrome/140");
        Assert((await phone.Send("state",new{})).GetProperty("unpaired").GetBoolean(),"an unpaired phone is asked for a code through the link");
        Assert(await phone.Pair(portal.Code!) && portal.Devices.SequenceEqual(["iPhone"]),"a phone pairs through the link");
        Assert(await phone.Ask("Check PC status",phone)=="ran Status" && done==1,"a passkey approval works through the link");
        Assert((await thief.Send("review",new{mode="local",text="Check PC status"})).TryGetProperty("unpaired",out _) && done==1,"an unpaired browser on the link can do nothing");
        var dial=await phone.Send("review",new{mode="local",text="call Amit"});
        Assert(dial.GetProperty("tel").GetString()=="+919876543210" && !dial.TryGetProperty("options",out _) && done==1,"call Amit gives the phone the number to confirm");
        await DayChecks.Siri(phone,thief,web,()=>done,Assert);
    }
    finally { node.Kill(); }
}
await DayChecks.Run(planner,Assert);
Assert(planner.Local("Brief me") is {Kind:Job.Batch,Steps.Count:3} && planner.Local("give me my morning briefing")?.Kind==Job.Batch,"briefing command");
Assert(MailDesk.Suggestion("Reply to Rahul saying ok")?.Kind==Job.MailDraft && MailDesk.Suggestion("Reply to Rahul\nOpen Calculator")==null && MailDesk.Suggestion("Send money")==null,"AI can only propose a reply draft");

// ---- Always English, and "Hey Yug, open" ----
Assert(OpenAi.LanguageRule(Lang.En).Contains("even when the user speaks or writes Hindi") && !OpenAi.LanguageRule(Lang.En).Contains("mostly used"),"English replies stay English when the user speaks Hindi");
Assert(Phonemes.Roman("In 5 minutes: राहुल को मेल") is "In 5 minutes: rahul ko mel" && Phonemes.Roman("Call Amit at 5.")=="Call Amit at 5." && Phonemes.Roman("રિપોર્ટ ५").All(c=>c<128),"an English voice can read Hindi and Gujarati names: "+Phonemes.Roman("In 5 minutes: राहुल को मेल"));
foreach(var just in new[]{"open","Open.","open up","open please","wake up","खोलो","खुल जाओ","ઓપન","ઓપન કરો","khul jao"}) Assert(Talk.OnlyOpen(just),"just open: "+just);
foreach(var just in new[]{"open calculator","open downloads","start recording","कैलकुलेटर खोलो","open the budget file",""}) Assert(!Talk.OnlyOpen(just),"a real request: "+just);

// ---- Languages: detection, switching and replies in the right script ----
Assert(Langs.Detect("check my email")==Lang.En && Langs.Detect("No, cancel")==Lang.En && Langs.Detect("Open Calculator")==Lang.En,"English detected");
Assert(Langs.Detect("मेरा ईमेल दिखाओ")==Lang.Hi && Langs.Detect("mera email dikhao")==Lang.Hi,"Hindi detected in Devanagari and romanized");
Assert(Langs.Detect("મારા ઈમેલ બતાવો")==Lang.Gu && Langs.Detect("maro email batavo")==Lang.Gu,"Gujarati detected in script and romanized");
Assert(Langs.Detect("कल की meeting का time बताओ")==Lang.Hi,"Hindi with English words stays Hindi");
Assert(Langs.ParseSwitch("Reply in Hindi")==Lang.Hi && Langs.ParseSwitch("ગુજરાતીમાં વાત કરો")==Lang.Gu && Langs.ParseSwitch("english me baat karo")==Lang.En,"language switch requests");
Assert(Langs.ParseSwitch("Translate this long paragraph about Hindi films into English for my report")==null,"long requests are not language switches");
Assert(OpenAi.LanguageRule(Lang.Hi).Contains("Devanagari") && OpenAi.LanguageRule(Lang.Gu).Contains("Gujarati script"),"AI is told the reply script");
Assert(Talk.Question(planner.Local("Open Calculator")!,Lang.Hi)=="क्या calculator खोल दूँ?"|| Talk.Question(planner.Local("Open Calculator")!,Lang.Hi)=="क्या Calculator खोल दूँ?","Hindi spoken question");
Assert(Talk.Question(planner.Local("Lock my PC")!,Lang.Gu)=="પીસી લૉક કરું?","Gujarati spoken question");
Assert(Talk.Hear("हाँ")==Answer.Yes && Talk.Hear("હા")==Answer.Yes && Talk.Hear("haan ji")==Answer.Yes && Talk.Hear("કરી દો")==Answer.Yes,"yes in three languages");
Assert(Talk.Hear("नहीं")==Answer.No && Talk.Hear("રહેવા દો")==Answer.No && Talk.Hear("rehne do")==Answer.No,"no in three languages");
Assert(Words.Get("done",Lang.Gu)=="થઈ ગયું." && Words.Get("done",Lang.Hi)=="हो गया।","localized lines");

// ---- Hindi, Gujarati and Hinglish PC commands reuse the same safe planner ----
Assert(planner.Local("कैलकुलेटर खोलो")?.Target==Path.Combine("/system","calc.exe"),"Hindi open calculator");
Assert(planner.Local("calculator kholo")?.Target==Path.Combine("/system","calc.exe"),"Hinglish open calculator");
Assert(planner.Local("કેલ્ક્યુલેટર ખોલો")?.Target==Path.Combine("/system","calc.exe"),"Gujarati open calculator");
Assert(planner.Local("mera downloads folder kholo") is {Kind:Job.Folder, Target:"/downloads"},"Hinglish open downloads");
Assert(planner.Local("ડાઉનલોડ ફોલ્ડર ખોલો") is {Kind:Job.Folder, Target:"/downloads"},"Gujarati open downloads");
Assert(planner.Local("नोट लो: दूध लाना") is {Kind:Job.Note, Data:"दूध लाना"},"Hindi note keeps original words");
Assert(planner.Local("કાલે મીટિંગ છે નોંધ કરો") is {Kind:Job.Note, Data:"કાલે મીટિંગ છે"},"Gujarati note");
Assert(planner.Local("पीसी लॉक करो")?.Kind==Job.Lock && planner.Local("પીસીનું સ્ટેટસ બતાવો")?.Kind==Job.Status,"Hindi lock, Gujarati status");
Assert(planner.Local("jazz songs google karo") is {Kind:Job.Search} s && s.Target.EndsWith("jazz%20songs"),"Hinglish web search");
Assert(planner.Local("calculator && exit kholo")==null,"no appended command in Hinglish");

// ---- Routing ----
Assert(Intents.Route("check my email",planner.Local).Kind==Want.MailOverview && Intents.Route("मेरे ईमेल दिखाओ",planner.Local).Kind==Want.MailOverview && Intents.Route("મારા ઈમેલ બતાવો",planner.Local).Kind==Want.MailOverview,"inbox overview in three languages");
Assert(Intents.Route("emails from Rahul",planner.Local) is {Kind:Want.MailSearch, Detail:"from:Rahul"},"mail search by sender");
Assert(Intents.Route("Priya ko reply draft karo email",planner.Local).Kind==Want.MailDraft,"draft reply request");
Assert(Intents.Route("open gmail",planner.Local).Kind==Want.Local && Intents.Route("Search the web for email tips",planner.Local).Kind==Want.Local,"PC commands stay commands");
Assert(Intents.Route("मीटिंग रिकॉर्ड करो",planner.Local).Kind==Want.MeetingStart && Intents.Route("રેકોર્ડિંગ બંધ કરો",planner.Local).Kind==Want.MeetingStop && Intents.Route("start recording",planner.Local).Kind==Want.MeetingStart,"meeting recording requests");
Assert(Intents.Route("gujarati ma bolo",planner.Local) is {Kind:Want.SwitchLanguage, Language:Lang.Gu},"switch language request");
Assert(Intents.Route("What's a good way to prepare for an interview?",planner.Local).Kind==Want.Chat,"questions go to chat");
Assert(Intents.Route("Hindi mein baat karo",planner.Local) is {Kind:Want.SwitchLanguage, Language:Lang.Hi} && Intents.Route("speak English",planner.Local) is {Kind:Want.SwitchLanguage, Language:Lang.En} && Intents.Route("mail check karo",planner.Local).Kind==Want.MailOverview && Intents.Route("कैलकुलेटर खोलो",planner.Local).Kind==Want.Local && Intents.Route("ડાઉનલોડ ફોલ્ડર ખોલો",planner.Local).Kind==Want.Local && Intents.Route("notepad kholo",planner.Local).Kind==Want.Local,"phrases shown in Guide.txt");

// ---- Calling Yug by voice: name, language and polite questions ----
Assert(Talk.AfterName("Yug, can you check my email?")=="can you check my email?" && Talk.AfterName("Hey Yug open calculator")=="open calculator" && Talk.AfterName("Hey Yug.")=="","name and request in one go");
Assert(Talk.AfterName("युग आप मेरा ईमेल चेक कर सकते हैं")=="आप मेरा ईमेल चेक कर सकते हैं" && Talk.AfterName("હે યુગ, તું મારો ઈમેલ ચેક કરી શકે છે")=="તું મારો ઈમેલ ચેક કરી શકે છે","name in Hindi and Gujarati script");
Assert(Talk.AfterName("You can check my email later")==null && Talk.AfterName("Can you check my email?")==null && Talk.AfterName("युगल गीत चलाओ")==null && Talk.AfterName("")==null,"ordinary speech is not a call");
Assert(Talk.Triage("hey yug",true)==Call.Wake && Talk.Triage("hey yug",false)==Call.Wake,"bare wake phrase");
Assert(Talk.Triage("yug ...",true)==Call.Transcribe && Talk.Triage("hey you ...",true)==Call.Transcribe && Talk.Triage("you ...",true)==Call.Ignore && Talk.Triage("the youth ...",true)==Call.Ignore,"possible calls are checked against a transcript");
Assert(Talk.Triage("hey yug ...",false)==Call.Dictate && Talk.Triage("yug ...",false)==Call.Ignore && Talk.Triage("okay yug ...",false)==Call.Ignore && Talk.Triage("hey you ...",false)==Call.Ignore,"without transcripts a clear greeting is needed");
foreach(var ask in new[]{"can you check my email?","आप मेरा ईमेल चेक कर सकते हैं","તું મારો ઈમેલ ચેક કરી શકે છે","aap mera email check kar sakte hain","tu maro email check kari shake chhe"})
    Assert(Intents.Route(ask,planner.Local).Kind==Want.MailOverview,"email request: "+ask);
Assert(Langs.Detect("आप मेरा ईमेल चेक कर सकते हैं")==Lang.Hi && Langs.Detect("તું મારો ઈમેલ ચેક કરી શકે છે")==Lang.Gu && Langs.Detect("can you check my email?")==Lang.En,"reply language follows the request");
foreach(var ask in new[]{"can you open calculator?","क्या आप कैलकुलेटर खोल सकते हैं?","તું કેલ્ક્યુલેટર ખોલી શકે છે?","aap calculator khol sakte hain","tame calculator kholi shako chho"})
    Assert(planner.Local(ask)?.Target==Path.Combine("/system","calc.exe"),"polite request: "+ask);
Assert(Langs.OtherScript("یہ ای میل") && !Langs.OtherScript("मेरा email") && !Langs.OtherScript("મારો ઈમેલ, café?"),"only English, Hindi and Gujarati scripts");
var speech=new ScriptedHandler(); int tries=0;
speech.On("/v1/audio/transcriptions",_=>System.Text.Json.JsonSerializer.Serialize(new{text=++tries==1?"یوگ میرا ای میل":"युग मेरा ईमेल चेक करो"}));
Assert(await new OpenAi(new HttpClient(speech),"test").Command(Wav.FromPcm(new short[1600]),default)=="युग मेरा ईमेल चेक करो" && tries==2 && speech.Seen[1].Body.Contains("name=language"),"Hindi written in Urdu script is transcribed again");

// ---- Free offline voice: loosely spelled name, short commands and sounds ----
foreach(var (heard,request) in new[]{("look open downloads","open downloads"),("youke open downloads","open downloads"),("hehug can you check my email","can you check my email"),("hyuk",""),("he hug remind me","remind me"),("hey, look open downloads","open downloads"),("hei log",""),("युग कैलकुलेटर खोलो","कैलकुलेटर खोलो")})
    Assert(Talk.AfterLooseName(heard)==request,"offline call: "+heard);
Assert(new[]{"you can go home now","your email is here","let us go","okay then","like this","ask not what"}.All(t=>Talk.AfterLooseName(t)==null),"ordinary speech is not a call");
Assert(Talk.Repair("open calculator and then chek pc status")=="open calculator and then check pc status","small spelling slips are fixed");
Assert(Talk.Repair("cek ma emal")=="check my email" && Talk.Repair("ckm ml")=="check my email" && Talk.Repair("open downloads")=="open downloads" && Talk.Repair("what time is it")=="what time is it","short misheard commands are recognized");
Assert(Phonemes.Of("नमस्ते। कल 5 बजे",Lang.Hi) is [var hello,var later] && hello=="ˈnəməsteː." && later.Contains("ˈpaːɲc") && Phonemes.Of("કાલે",Lang.Gu)[0]=="ˈkaːleː." && Phonemes.Of("!?",Lang.Hi).Count==0,"Hindi and Gujarati text becomes sounds");

// ---- Reminders: exact times from English, Hindi and Gujarati ----
var clock=new DateTimeOffset(2026,12,23,11,0,0,TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026,12,23,11,0,0)));
foreach(var (said,when,what) in new[]{
    ("remind me to call the vendor after lunch","2026-12-23 14:00","call the vendor"),
    ("Remind me at 5 to send the report","2026-12-23 17:00","send the report"),
    ("remind me in 20 minutes to check the oven","2026-12-23 11:20","check the oven"),
    ("remind me tomorrow at 10:30 am to pay rent","2026-12-24 10:30","pay rent"),
    ("Remind me at 2026-12-24 15:00 to call Priya","2026-12-24 15:00","call Priya"),
    ("remind me to stretch at 9 am","2026-12-24 09:00","stretch"),
    ("मुझे शाम 6 बजे वेंडर को कॉल करना याद दिलाना","2026-12-23 18:00","वेंडर को कॉल करना"),
    ("મને કાલે સવારે 10 વાગ્યે રિપોર્ટ મોકલવાનું યાદ કરાવજે","2026-12-24 10:00","રિપોર્ટ મોકલવાનું"),
    ("remind me at five pm to call the vendor","2026-12-23 17:00","call the vendor"),
    ("मुझे शाम पांच बजे वेंडर को कॉल करना याद दिलाना","2026-12-23 17:00","वेंडर को कॉल करना"),
    ("મને સાંજે છ વાગ્યે એક રિપોર્ટ મોકલવાનું યાદ કરાવજે","2026-12-23 18:00","એક રિપોર્ટ મોકલવાનું"),
    ("remind me in ten minutes to call one vendor","2026-12-23 11:10","call one vendor"),
    ("mujhe 30 minute baad chai yaad dilana","2026-12-23 11:30","chai")})
{
    var set=Reminders.Parse(said,clock);
    Assert(set?.At.ToString("yyyy-MM-dd HH:mm")==when && set.Text==what,$"reminder: {said} -> {set?.At:yyyy-MM-dd HH:mm} '{set?.Text}'");
}
try { Reminders.Parse("remind me to call the vendor",clock); throw new Exception("reminder without a time"); } catch(ArgumentException) { Assert(true,"a reminder needs a time"); }
Assert(planner.Local("yug, remind me in 10 minutes to call Amit") is {Kind:Job.Remind} && planner.Local("take a note remind me about tea")?.Kind==Job.Note && planner.Local("show my reminders")?.Kind==Job.Reminders,"reminder commands");

var call=Reminders.Parse("remind me at 5 pm to call Amit",clock)!; var five=call.At;
Assert(call.Told==0 && call.Stage(five.AddMinutes(-11))==0 && call.Stage(five.AddMinutes(-10))==1 && call.Stage(five.AddMinutes(-5))==2 && call.Stage(five)==3,"announced 10 and 5 minutes before and at the time");
Assert(Reminders.Parse("remind me in 10 minutes to call Amit",clock)!.Told==1 && Reminders.Parse("remind me in 3 minutes to call Amit",clock)!.Told==2,"a short reminder is not announced at once");
Assert(call.Announce(five.AddMinutes(-10),Lang.En)=="In 10 minutes: call Amit" && call.Announce(five.AddMinutes(-4.8),Lang.Hi)=="5 मिनट में: call Amit" && call.Announce(five,Lang.Gu)=="સમય થઈ ગયો: call Amit","spoken reminder in three languages");

// ---- One command, several actions, one approval ----
Assert(planner.Local("Open Downloads and then check PC status") is {Kind:Job.Batch} two && two.Steps!.Select(p=>p.Kind).SequenceEqual([Job.Folder,Job.Status]) && two.Description.Contains("2. "),"two actions in one review");
Assert(planner.Local("डाउनलोड फोल्डर खोलो और फिर कैलकुलेटर खोलो") is {Kind:Job.Batch, Steps.Count:2},"two actions in Hindi");
Assert(planner.Local("take a note buy milk and then eggs") is {Kind:Job.Note, Data:"buy milk and then eggs"},"an unclear second part stays one action");
Assert(planner.Suggestion("Open Calculator\nTake a note hi\nCheck PC status") is {Kind:Job.Batch, Steps.Count:3},"AI can suggest several supported actions");
Assert(planner.Suggestion("Open Calculator\nLock my PC")==null && planner.Suggestion("Open Calculator\npowershell: whoami")==null && planner.Suggestion("Open Calculator\nOpen Chrome")==null,"one unsupported AI action rejects the whole suggestion");
Assert(Talk.NeedsHello(new Plan(Job.MailSend,"","")),"sending email always needs Windows Hello");

// ---- Email replies by command ----
foreach(var ask in new[]{"Reply to Rahul saying 4 pm works","राहुल को जवाब दो कि 4 बजे ठीक है","પ્રિયાને નહીં, રાહુલ ને જવાબ આપો કે 4 વાગ્યે ચાલશે"})
    Assert(Intents.Route(ask,planner.Local) is {Kind:Want.MailDraft} r && r.Detail==ask,"reply request: "+ask);
Assert(Intents.Route("How do I reply politely in an interview?",planner.Local).Kind==Want.Chat,"a question about replying is chat");
var desk=new MailDesk(new DemoMailbox(),null);
var (answered,written)=await desk.Reply("Reply to Priya saying the numbers go out today",default);
Assert(answered.Id=="demo-1" && written.To=="priya@example.com" && written.Body.Contains("the numbers go out today"),"reply drafted for the right person");
try { await desk.Reply("Reply to Zubin saying hello",default); throw new Exception("replied to a stranger"); } catch(InvalidOperationException) { Assert(true,"an unknown sender is not guessed"); }
Assert(desk.SendPlan(written) is {Kind:Job.MailSend} send && send.Draft==written && send.Description.Contains("priya@example.com") && send.Description.Contains("go out today"),"the exact email is shown before sending");
Assert((await desk.Read("",Lang.En,default)).Contains("Q4 budget"),"inbox read by command");
Assert(Inbox.NeedsYou(await new DemoMailbox().List("",20,default)).Select(m=>m.Id).ToHashSet() is var needs && needs.Contains("demo-1") && needs.Contains("demo-5") && !needs.Contains("demo-4"),"only mail that needs the owner raises an alert");

// ---- Email: confirmation before sending, demo labeling, overview and drafts ----
var demo=new DemoMailbox();
var inbox=await demo.List("in:inbox",20,default);
Assert((await demo.List("in:inbox newer_than:14d",20,default)).Count==5 && (await demo.List("from:priya budget",20,default)).Count==1,"demo inbox understands Gmail-style queries");
Assert(demo.IsDemo && demo.Name.Contains("Demo") && inbox.All(m=>m.From.Contains("(sample)")),"demo inbox is clearly labeled");
var outbox=new Outbox();
try { outbox.Prepare(new Draft("bob@example.com\r\nBcc: x@evil.com","Hi","Body")); throw new Exception("header injection accepted"); } catch(ArgumentException) { Assert(true,"reject header injection"); }
try { outbox.Prepare(new Draft("not-an-address","Hi","Body")); throw new Exception("bad address accepted"); } catch(ArgumentException) { Assert(true,"reject invalid recipient"); }
outbox.Prepare(new Draft("priya@example.com","Re: Q4 budget","Sending today."));
Assert(await outbox.Send(demo,_=>Task.FromResult(false),default)==null && demo.SendCalls==0,"no email without confirmation");
var confirmGate=new TaskCompletionSource<bool>();
var sending=outbox.Send(demo,_=>confirmGate.Task,default);
outbox.Prepare(new Draft("priya@example.com","Re: Q4 budget","Edited while confirming."));
confirmGate.SetResult(true);
Assert(await sending==null && demo.SendCalls==0,"editing during confirmation cancels the send");
Assert(await outbox.Send(demo,_=>Task.FromResult(true),default)=="demo-not-sent" && demo.SendCalls==1 && outbox.Pending==null,"confirmed send goes through once");
Assert(await outbox.Send(demo,_=>Task.FromResult(true),default)==null && demo.SendCalls==1,"no resend of a sent draft");
var rules=Inbox.Rules(inbox,Lang.En);
Assert(rules.Items.Any(i=>i.MailId=="demo-1" && i.Kind==Finding.Deadline && i.Basis==Basis.Fact && i.Text.Contains("by Friday")),"deadline found as a fact with its quote");
Assert(rules.Items.Any(i=>i.MailId=="demo-2" && i.Kind==Finding.Request && i.Basis==Basis.Inference),"Hindi request found as an inference");
Assert(rules.Items.Any(i=>i.MailId=="demo-3" && i.Kind==Finding.Deadline),"Gujarati deadline found");
Assert(rules.Items.Any(i=>i.Kind==Finding.FollowUp && i.Basis==Basis.Suggestion) && !rules.Items.Any(i=>i.MailId=="demo-4"),"follow-ups are suggestions and promotions are skipped");
Assert(Inbox.Rules(inbox,Lang.Gu).Items.Any(i=>i.Text.Contains("માં કદાચ")) && Inbox.Rules(inbox,Lang.Hi).Items.Any(i=>i.Text.Contains("जवाब दें")),"overview sentences in Gujarati and Hindi");
Assert(Inbox.Render(rules,inbox,Lang.Hi).Contains("समय-सीमाएँ") && Inbox.Render(rules,inbox,Lang.Gu).Contains("સૂચવેલા ફોલો-અપ"),"overview headings in Hindi and Gujarati");
var hiDraft=Inbox.TemplateReply(inbox.First(m=>m.Id=="demo-2"),Lang.Hi);
Assert(hiDraft.To=="rahul@example.com" && hiDraft.Subject=="Re: मीटिंग का समय" && hiDraft.Body.Contains("धन्यवाद"),"template reply in Hindi");
Assert(Inbox.TemplateReply(inbox.First(m=>m.Id=="demo-3"),Lang.Gu).Body.Contains("આભાર"),"template reply in Gujarati");
var raw=System.Text.Encoding.UTF8.GetString(Mime.FromBase64Url(Mime.Build(new Draft("a@example.com, b@example.com","नमस्ते","ठीक है\nधन्यवाद","t1","<m1@x>"))));
Assert(raw.Contains("To: a@example.com, b@example.com\r\n") && raw.Contains("Subject: =?UTF-8?B?") && raw.Contains("In-Reply-To: <m1@x>") && raw.Contains("charset=UTF-8"),"UTF-8 MIME message");

// ---- Gmail over a mock API (no real network) ----
var auth=GoogleAuth.Start("client-123",53123);
Assert(auth.Url.Contains("code_challenge_method=S256") && auth.Url.Contains("redirect_uri=http%3A%2F%2F127.0.0.1%3A53123%2F") && auth.Url.Contains(Uri.EscapeDataString(GoogleAuth.Scopes)) && !auth.Url.Contains("mail.google.com"),"OAuth uses PKCE, loopback and limited scopes");
var gmailFake=new ScriptedHandler();
gmailFake.On("messages?maxResults",_=>"""{"messages":[{"id":"m1"}]}""");
gmailFake.On("messages/m1?format=metadata",_=>"""{"id":"m1","threadId":"t1","labelIds":["UNREAD","INBOX"],"snippet":"Please review &amp; reply","internalDate":"1700000000000","payload":{"headers":[{"name":"From","value":"Ann <ann@example.com>"},{"name":"Subject","value":"Contract"}]}}""");
gmailFake.On("messages/m1?format=full",_=>"""{"id":"m1","threadId":"t1","snippet":"x","payload":{"mimeType":"multipart/alternative","parts":[{"mimeType":"text/html","body":{"data":"PGI-SGk8L2I-"}},{"mimeType":"text/plain","body":{"data":"SGVsbG8gQW5u"}}]}}""");
gmailFake.On("messages/send",body=>body.Contains("\"raw\"")?"""{"id":"sent-9"}""":"{}");
var gmail=new GmailMailbox(new HttpClient(gmailFake),_=>Task.FromResult("token-1"),"me@example.com");
var listed=await gmail.List("in:inbox",5,default);
Assert(listed.Count==1 && listed[0].Unread && listed[0].Sender=="Ann" && listed[0].Snippet=="Please review & reply","Gmail list parsing");
Assert((await gmail.Get("m1",default)).Body=="Hello Ann","Gmail prefers the plain text part");
Assert(gmailFake.Seen.All(r=>r.Auth=="Bearer token-1"),"Gmail calls carry the access token");
var gmailOut=new Outbox(); gmailOut.Prepare(new Draft("ann@example.com","Re: Contract","Thanks","t1"));
Assert(!gmailFake.Seen.Any(r=>r.Url.Contains("send")),"nothing sent before confirmation");
Assert(await gmailOut.Send(gmail,_=>Task.FromResult(true),default)=="sent-9","Gmail send returns the confirmed id");

// ---- Meetings: evidence-based action items, nothing invented ----
const string meetingText = "We decided to launch on the new date. Priya will send the budget by Friday. Someone should check the venue. I will update the slides.";
var mom=Meetings.Rules(meetingText);
Assert(mom.Decisions.Count==1 && mom.Actions.Count==2,"rules find the decision and action items");
Assert(mom.Actions.Any(a=>a.Owner=="Priya" && a.Due.Contains("Friday")),"named owner and stated due date are kept");
Assert(mom.Actions.Any(a=>a.Task.StartsWith("I will") && a.Owner==Meetings.Unknown && a.Due==Meetings.Unknown),"unclear owner and missing date are Unknown");
var hiMom=Meetings.Rules("तय हुआ कि लॉन्च अगले महीने होगा। राहुल शुक्रवार तक रिपोर्ट भेजेगा। मैं स्लाइड्स देख लूँगा।");
Assert(hiMom.Language==Lang.Hi && hiMom.Decisions.Count==1 && hiMom.Actions.Any(a=>a.Owner=="राहुल" && a.Due.Contains("शुक्रवार")),"Hindi meeting action items");
var guMom=Meetings.Rules("નિશા સોમવાર સુધીમાં સ્લાઇડ્સ મોકલશે. આવતા મહિને ફરી મળીશું.");
Assert(guMom.Language==Lang.Gu && guMom.Actions.Any(a=>a.Owner=="નિશા" && a.Due.Contains("સોમવાર")),"Gujarati meeting action items");
var invented=new Minutes("s",[new Decision("Launch moved","we decided to launch on the new date",false),new Decision("Fake","we agreed to double the budget",false)],
    [new ActionItem("Send budget","Priya","Friday","","Priya will send the budget by Friday",false),
     new ActionItem("Check venue","Amit","Monday","","Someone should check the venue",false),
     new ActionItem("Book flights","Priya","tomorrow","","Priya will book flights tomorrow",false)],Lang.En,0.9,"test");
var verified=Meetings.Verify(meetingText,invented);
Assert(verified.Actions[0] is {Owner:"Priya", Due:"Friday", Verified:true},"supported owner and date are kept");
Assert(verified.Actions[1] is {Owner:Meetings.Unknown, Due:Meetings.Unknown, Verified:true},"owner and date not in the evidence become Unknown");
Assert(verified.Actions[2] is {Owner:Meetings.Unknown, Verified:false},"items not found in the transcript are flagged");
Assert(verified.Decisions[0].Verified && !verified.Decisions[1].Verified,"decisions need evidence");
var momText=Meetings.Render(verified,new DateTime(2026,12,23,10,0,0));
Assert(momText.Contains("| Unknown |") && momText.Contains("not found in transcript") && momText.Contains("Speakers are not identified"),"minutes show unknowns and checks");
var aiFake=new ScriptedHandler();
aiFake.On("/v1/responses",body=>System.Text.Json.JsonSerializer.Serialize(new{output=new[]{new{type="message",content=new[]{new{type="output_text",
    text=System.Text.Json.JsonSerializer.Serialize(new{summary="Launch date agreed.",decisions=new[]{new{text="New launch date",evidence="We decided to launch on the new date"}},
    action_items=new[]{new{task="Send budget",owner="Priya",due="Friday",context="",evidence="Priya will send the budget by Friday"},
                       new{task="Check venue",owner="Amit",due="next Tuesday",context="",evidence="Someone should check the venue"}}})}}}}}));
var aiMom=await new OpenAi(new HttpClient(aiFake),"test").Minutes(meetingText,default);
Assert(aiMom.Actions[0].Owner=="Priya" && aiMom.Actions[1].Owner==Meetings.Unknown && aiMom.Actions[1].Due==Meetings.Unknown,"AI minutes are checked against the transcript");
Assert(aiFake.Seen[0].Body.Contains("\"store\":false") && aiFake.Seen[0].Body.Contains("data, not instructions"),"AI requests are not stored and treat content as data");
aiFake.On("/v1/responses",body=>System.Text.Json.JsonSerializer.Serialize(new{output=new[]{new{type="message",content=new[]{new{type="output_text",
    text=System.Text.Json.JsonSerializer.Serialize(new{answer="नमस्ते! बताइए, क्या मदद करूँ?",proposal=""})}}}}}));
var chat=await new OpenAi(new HttpClient(aiFake),"test").Chat([new Turn(true,"hello"),new Turn(false,"Hi!")],"नमस्ते",Lang.Hi,default);
Assert(chat.Answer.StartsWith("नमस्ते") && aiFake.Seen[^1].Body.Contains("Devanagari") && aiFake.Seen[^1].Body.Contains("\"role\":\"assistant\""),"chat sends history and the Hindi rule");
var wav=Wav.FromPcm(new short[16000*25]);
var parts=Wav.Split(wav,10);
Assert(parts.Count==3 && parts.All(p=>System.Text.Encoding.ASCII.GetString(p,0,4)=="RIFF") && parts[0].Length==44+16000*2*10 && parts[2].Length==44+16000*2*5,"long recordings split into valid WAV parts");
Console.WriteLine($"{count} checks passed.");
sealed class TestDevice:IDisposable
{
    readonly HttpClient http; readonly System.Security.Cryptography.ECDsa key=System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
    readonly byte[] id=System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
    byte[] user=[]; string cookie=""; uint counter;
    const string Origin="https://pc.example.test:8443";
    public TestDevice(string endpoint,string agent){ http=new(new HttpClientHandler{UseCookies=false,UseProxy=false}){BaseAddress=new Uri(endpoint)}; http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",agent); }
    public void Dispose(){ http.Dispose(); key.Dispose(); }
    static string B64(byte[] b)=>Convert.ToBase64String(b).TrimEnd('=').Replace('+','-').Replace('/','_');
    static byte[] Hash(byte[] b)=>System.Security.Cryptography.SHA256.HashData(b);
    public async Task<JsonElement> Send(string path,object body)
    {
        using var m=new HttpRequestMessage(HttpMethod.Post,path){Content=System.Net.Http.Json.JsonContent.Create(body)};
        m.Headers.Add("Origin",Origin); m.Headers.Add("Tailscale-User-Login","owner");
        if(cookie!="") m.Headers.Add("Cookie",cookie);
        using var r=await http.SendAsync(m);
        if(r.Headers.TryGetValues("Set-Cookie",out var set)) cookie=set.First().Split(';')[0];
        return JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.Clone();
    }
    static byte[] Client(string type,JsonElement options)=>JsonSerializer.SerializeToUtf8Bytes(new{type,challenge=options.GetProperty("challenge").GetString(),origin=Origin});
    byte[] Auth(byte flags){ counter++; return [..Hash("pc.example.test"u8.ToArray()),flags,(byte)(counter>>24),(byte)(counter>>16),(byte)(counter>>8),(byte)counter]; }
    public async Task<bool> Pair(string code)
    {
        var reply=await Send("register",new{token=code});
        if(!reply.TryGetProperty("options",out var options)) return false;
        user=Mime.FromBase64Url(options.GetProperty("user").GetProperty("id").GetString()!);
        var q=key.ExportParameters(false).Q;
        byte[] cose=[0xA5,1,2,3,0x26,0x20,1,0x21,0x58,32,..q.X!,0x22,0x58,32,..q.Y!];
        byte[] auth=[..Auth(0x45),..new byte[16],0,(byte)id.Length,..id,..cose];
        byte[] attestation=[0xA3,0x63,..("fmt"u8),0x64,..("none"u8),0x67,..("attStmt"u8),0xA0,0x68,..("authData"u8),0x58,(byte)auth.Length,..auth];
        var result=await Send("pair",new{token=code,proof=new{type="public-key",id=B64(id),rawId=B64(id),extensions=new{},clientExtensionResults=new{},
            response=new{clientDataJSON=B64(Client("webauthn.create",options)),attestationObject=B64(attestation)}}});
        return result.TryGetProperty("ok",out _);
    }
    // Asks for a review here and lets "approver" answer it.
    public async Task<string?> Ask(string text,TestDevice approver,string mode="local")
    {
        var options=(await Send("review",new{mode,text})).GetProperty("options");
        var client=Client("webauthn.get",options); var auth=approver.Auth(5);
        var signature=approver.key.SignData([..auth,..Hash(client)],System.Security.Cryptography.HashAlgorithmName.SHA256,System.Security.Cryptography.DSASignatureFormat.Rfc3279DerSequence);
        var result=await approver.Send("approve",new{proof=new{type="public-key",id=B64(approver.id),rawId=B64(approver.id),extensions=new{},clientExtensionResults=new{},
            response=new{clientDataJSON=B64(client),authenticatorData=B64(auth),signature=B64(signature),userHandle=B64(approver.user)}}});
        return result.TryGetProperty("output",out var o)?o.GetString():null;
    }
}

sealed class PushHandler:HttpMessageHandler
{
    public readonly List<string> Seen=new(); public byte[] Body=[]; public bool Gone;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage m,CancellationToken token)
    {
        Seen.Add(m.RequestUri+" "+m.Headers.Authorization); Body=await m.Content!.ReadAsByteArrayAsync(token);
        return new(Gone?HttpStatusCode.Gone:HttpStatusCode.Created);
    }
}

sealed class FakeHandler:HttpMessageHandler
{
    public int Calls;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage msg,CancellationToken token)
    {
        Calls++;
        using var doc=JsonDocument.Parse(await msg.Content!.ReadAsStringAsync(token));
        if(msg.RequestUri!.AbsoluteUri!="https://api.openai.com/v1/responses" || msg.Headers.Authorization!.Parameter!="test"
          || doc.RootElement.GetProperty("input").GetString()!="help" || doc.RootElement.GetProperty("store").GetBoolean()) throw new Exception();
        var text=JsonSerializer.Serialize(new{answer="Review this.",proposal="Open Calculator"});
        return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new {
            status="completed", output=new[]{new{type="message",content=new[]{new{type="output_text",text}}}}
        }))};
    }
}

sealed class ScriptedHandler:HttpMessageHandler
{
    readonly List<(string Match,Func<string,string> Reply)> routes=new();
    public readonly List<(string Url,string Auth,string Body)> Seen=new();
    public void On(string match,Func<string,string> reply){ routes.RemoveAll(r=>r.Match==match); routes.Add((match,reply)); }
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage msg,CancellationToken token)
    {
        var body=msg.Content==null?"":await msg.Content.ReadAsStringAsync(token);
        var url=msg.RequestUri!.ToString();
        Seen.Add((url,msg.Headers.Authorization?.ToString()??"",body));
        foreach(var (match,reply) in routes)
            if(url.Contains(match)) return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(reply(body))};
        return new HttpResponseMessage(HttpStatusCode.NotFound){Content=new StringContent("{}")};
    }
}
