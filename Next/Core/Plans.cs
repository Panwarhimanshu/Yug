using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Yug;

public enum Job { App, Lookup, RegisteredApp, Folder, Website, Search, Find, Note, CreateFolder, Status, Lock, Ask, Shell, SaveKey, ClearKey,
    Batch, Remind, Reminders, ClearReminders, MailRead, MailDraft, MailSend, Call, SaveContact, DeleteContact,
    Remember, Recall, Forget, Focus, EndFocus, Clip, Log, Wrap, Weekly, Prep, ShowFile }
public sealed record Plan(Job Kind, string Target, string Description, string Data = "")
{
    public IReadOnlyList<Plan>? Steps { get; init; }   // Batch: done in order under one approval
    public Draft? Draft { get; init; }                  // MailSend: the exact email
    public Reminder? Reminder { get; init; }
    public FileQuery? Files { get; init; }              // Find: names, types and dates
    public string Title => Kind switch
    {
        Job.App or Job.RegisteredApp => "Open this app?", Job.Lookup => "Look up an installed app?",
        Job.Folder => "Open this folder?", Job.Website => "Visit this website?",
        Job.Search => "Search the web?", Job.Find => "Search your files?", Job.Note => "Save this note?",
        Job.CreateFolder => "Create this folder?", Job.Status => "Read PC status?", Job.Lock => "Lock this PC?",
        Job.Ask => "Send this request to OpenAI?", Job.Shell => "Run this PowerShell command?",
        Job.Batch => $"Do these {Steps!.Count} things?", Job.Remind => "Set this reminder?",
        Job.Reminders => "Show your reminders?", Job.ClearReminders => "Delete all reminders?",
        Job.MailRead => "Check your email?", Job.MailDraft => "Prepare this reply?", Job.MailSend => "Send this email?",
        Job.Call => $"Call {Target}?", Job.SaveContact => "Save this contact?", Job.DeleteContact => "Delete this contact?",
        Job.Remember => "Remember this?", Job.Recall => "Show what Yug remembers?", Job.Forget => "Forget this?",
        Job.Focus => "Start focus mode?", Job.EndFocus => "End focus mode?", Job.Clip => "Send the copied text to OpenAI?",
        Job.Log => "Log this as finished?", Job.Wrap => "Wrap up your day?", Job.Weekly => "Draft your weekly report?",
        Job.Prep => "Prepare for this call?", Job.ShowFile => "Show this file in its folder?",
        Job.SaveKey => "Save your OpenAI key?", Job.ClearKey => "Remove the saved key?",
        _ => throw new InvalidOperationException()
    };
}

// What a finished action shows, and the next step it offers for a separate approval.
public sealed record Outcome(string Text, Plan? Next = null)
{
    public string? Spoken { get; init; }   // a shorter version to read aloud
}

// Each authorization belongs to a single immutable review. Replacing or cancelling
// a pending review during a Windows Hello prompt also invalidates the old prompt.
public sealed class Gate
{
    public Plan? Pending {get; private set;}
    private int revision;
    private bool verifying;
    public void Set(Plan? plan) { revision++; Pending = plan; }
    public async Task<bool> Approve(Func<Plan,Task<bool>> verify, Func<Plan,Task> run)
    {
        if (Pending is not Plan plan || verifying) return false;
        var version=revision;
        verifying=true;
        try
        {
            if (!await verify(plan) || version!=revision) return false;
            Set(null);
            await run(plan);
            return true;
        }
        finally { verifying=false; }
    }
}

public sealed class Planner(string home, string desktop, string documents, string downloads, string pictures,
                            string system, string windows)
{
    public static readonly string[] Examples = [
        "Open Calculator", "Open Downloads", "Open Chrome", "Check PC status", "Find file invoice",
        "Create folder Projects", "Take a note buy coffee", "Search the web for jazz", "Open wikipedia.org", "Lock my PC"
    ];
    public static string Clean(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Enter a request first.");
        if (text.Length>6000) throw new ArgumentException("Please keep your request under 6,000 characters.");
        foreach (var c in text.EnumerateRunes())
            if (Rune.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.Control
               or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator && c.Value is not (10 or 13 or 9))
                throw new ArgumentException("Remove hidden formatting or control characters before reviewing.");
        return text.Trim();
    }
    public static Plan Command(string value)
    {
        string line=Clean(value);
        if (line.IndexOfAny(['\n','\r','\t'])>=0 || line.Length>1800)
            throw new ArgumentException("Enter one PowerShell line of up to 1,800 characters.");
        return new(Job.Shell, line, "Windows PowerShell • Current user • Starts in your home folder\nThis can permanently change files or share private data. Only run a command you understand.\n\n"+line);
    }

    static readonly Regex Then = new(@"\s*(?:\r?\n|[,;]?\s+(?:and then|then|aur phir|phir|ane pachi|pachi|और फिर|फिर|અને પછી|પછી)\s+)", RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    // "Open Downloads and then check PC status": one review for several actions. Every part
    // must be a supported action on its own, otherwise the request is read as a single one.
    public Plan? Local(string request)
    {
        var parts=Then.Split(Clean(request)).Where(p=>p.Trim().Length>0).ToArray();
        if(parts.Length is >1 and <=6)
        {
            var steps=new List<Plan>();
            foreach(var part in parts)
            {
                Plan? step;
                try { step=One(part); } catch(ArgumentException) { step=null; }
                if(step==null) break;
                steps.Add(step);
            }
            if(steps.Count==parts.Length && !steps.SkipLast(1).Any(s=>s.Kind==Job.Lock)) return Together(steps);
        }
        return One(request);
    }
    public static Plan Together(IReadOnlyList<Plan> steps)=>new(Job.Batch,"",
        string.Join("\n\n",steps.Select((s,i)=>$"{i+1}. {s.Title.TrimEnd('?')}\n{s.Description}"))){Steps=steps};

    internal static Plan? Reminding(string text)=>Reminders.Parse(text,DateTimeOffset.Now) is Reminder reminder?new(Job.Remind,reminder.Text,$"{reminder.At:dddd d MMMM yyyy, h:mm tt}\n\n{reminder.Text}\n\nYug says it aloud on this PC 10 minutes before, 5 minutes before and at the time, and notifies phones that have notifications on while phone access is on. Yug keeps running next to the clock and starts with Windows while you have reminders."){Reminder=reminder}:null;

    public Plan NewNote(string content,string kind="Note")
    {
        string path=Path.Combine(documents,"Yug Notes",kind+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6]+".txt");
        return new(Job.Note,path,$"Create a plain text file in Documents. This folder may sync through OneDrive.\n{path}\n\n{content}",content);
    }

    Plan? One(string request)
    {
        string input=Regex.Replace(Clean(request), @"^(?:(?:please|can you|could you|yug)[, ]+)+", "", RegexOptions.IgnoreCase|RegexOptions.CultureInvariant).Trim();
        if (Regex.IsMatch(input,@"^(?:show |list |what are )?(?:my |all )?(?:my )?reminders\??$",RegexOptions.IgnoreCase))
            return new(Job.Reminders,"","Show the reminders saved on this PC.");
        if (Regex.IsMatch(input,@"^(?:delete|cancel|clear|remove) (?:all )?(?:my )?reminders$",RegexOptions.IgnoreCase))
            return new(Job.ClearReminders,"","Delete every reminder saved on this PC.");
        if (!Regex.IsMatch(input,@"^(?:(?:take |save |write |create )?(?:a )?note|search|google|look up|find)\b",RegexOptions.IgnoreCase) && Reminding(input) is Plan remind) return remind;
        if (Memories.Parse(input) is Plan memory) return memory;
        if (Focus.Parse(input,DateTimeOffset.Now) is Plan focus) return focus;
        if (Day.Parse(input) is Plan day) return day;
        if (Clip.Parse(input) is Plan clip) return clip;
        if (FileSearch.Parse(input,DateTime.Now) is Plan files) return files;
        if (Regex.IsMatch(input,@"^(?:(?:please )?(?:brief me|give me (?:my|a) (?:daily |morning )?briefing)|(?:my )?(?:daily |morning )?briefing)[.!]?$",RegexOptions.IgnoreCase))
            return Together([new(Job.Reminders,"","Your saved reminders."),new(Job.Status,"","Free disk space and Windows version."),MailDesk.ReadPlan("")]);
        if (Contacts.Parse(input) is Plan person) return person;
        // Hindi, Gujarati and Hinglish commands become the English ones below, then pass the same checks.
        if (Phrases.ToCommand(input) is string english) input=english;
        string lower=input.ToLowerInvariant().TrimEnd('.', '?','!');
        if (lower is "check pc status" or "pc status" or "system status" or "system info" or "disk space" or "check disk space" or "status")
            return new(Job.Status,"","Show the Windows version, processor count and free space on the system drive.");
        if (lower is "lock my pc" or "lock pc" or "lock computer" or "lock my computer" or "lock windows")
            return new(Job.Lock,"","Lock your Windows session. You will need to sign back in.");
        string? After(string pattern)
        {
            var match=Regex.Match(input, "^("+pattern+@")(?:\s*:\s*|\s+)(.+)$",RegexOptions.IgnoreCase | RegexOptions.Singleline|RegexOptions.CultureInvariant);
            return match.Success?match.Groups[2].Value.Trim():null;
        }
        if (After(@"(?:take |save |write |create )?(?:a )?note") is string content)
            return NewNote(content);
        if (After(@"(?:make|create|new)(?: a)?(?: new)? folder(?: named| called)?") is string name)
        {
            name=name.TrimEnd('.');
            if (name.Length is <1 or >100 || name.IndexOfAny("<>:\"/\\|?*\r\n\t".ToCharArray())>=0 ||
                name.EndsWith(' ') || Regex.IsMatch(name,@"^(?:con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³]) *(?:\.|$)",RegexOptions.IgnoreCase))
                throw new ArgumentException("Choose a simple folder name without a path, special characters or reserved Windows names.");
            var target=Path.Combine(documents,name);
            return new(Job.CreateFolder,target,"Create one folder in Documents. This folder may sync through OneDrive.\n\n"+target);
        }
        if (After(@"(?:find|search for)(?: my| a)? files?(?: named| called)?|find") is string file)
            return new(Job.Find,file,$"Look for names containing “{file}” in Desktop, Downloads, Documents and Pictures, skipping links and hidden items. Show up to 30 matches locally.");
        if (After(@"(?:search(?: the web| online| google)?(?: for)?|google|look up)") is string query)
        {
            var url="https://www.google.com/search?q="+Uri.EscapeDataString(query);
            return new(Job.Search,url,"Send this search to Google in your default browser.\n\n"+query+"\n\n"+url);
        }
        string? targetName=After("open|launch|start|go to|visit");
        if (targetName==null && input.StartsWith("https://",StringComparison.OrdinalIgnoreCase)) targetName=input;
        if (targetName==null) return null;
        var key=targetName.ToLowerInvariant().TrimEnd('.', '!', '?');
        string? dir=key switch {
            "downloads" or "my downloads"=> downloads, "documents" or "my documents"=> documents,
            "pictures" or "my pictures"=>pictures, "home" or "file explorer" or "explorer"=>home, "desktop"=>desktop,
            "notes" or "my notes"=>Path.Combine(documents,"Yug Notes"), _=>null
        };
        if (dir!=null) return new(Job.Folder,dir,"Show this location in File Explorer.\n\n"+dir);
        string? app=key switch {
            "calculator" or "the calculator" or "calc"=>Path.Combine(system,"calc.exe"),
            "notepad"=>Path.Combine(system,"notepad.exe"),
            "paint"=>Path.Combine(system,"mspaint.exe"),
            "task manager"=>Path.Combine(system,"Taskmgr.exe"),
            "settings" or "windows settings"=>"ms-settings:",
            "bluetooth" or "bluetooth settings"=>"ms-settings:bluetooth",
            "wi-fi" or "wifi" or "wi-fi settings"=>"ms-settings:network-wifi",
            "display settings"=>"ms-settings:display", "sound settings"=>"ms-settings:sound",
            "windows update"=>"ms-settings:windowsupdate",
            "snipping tool"=>Path.Combine(system,"SnippingTool.exe"),
            "clock"=>"ms-clock:", "camera"=>"microsoft.windows.camera:",
            "control panel"=>Path.Combine(system,"control.exe"),
            "character map"=>Path.Combine(system,"charmap.exe"),
            "windows explorer"=>Path.Combine(windows,"explorer.exe"), _=>null
        };
        if(app!=null) return new(Job.App,app,$"{targetName}\n\n{app}");
        string? registered=key switch {
            "google chrome" or "chrome"=>"chrome", "edge" or "microsoft edge"=>"msedge",
            "firefox"=>"firefox", "word" or "microsoft word"=>"winword",
            "excel" or "microsoft excel"=>"excel", "powerpoint"=>"powerpnt",
            "outlook"=>"outlook", "vs code" or "visual studio code"=>"code",
            "spotify"=>"spotify", "zoom"=>"zoom",
            _ when key.StartsWith("app ")=>key[4..],
            _ when key.EndsWith(".exe")=>key,
            _=>null
        };
        if(registered!=null)
        {
            if(registered.EndsWith(".exe")) registered=registered[..^4];
            if(!Regex.IsMatch(registered,@"^[a-z0-9][a-z0-9 _-]{0,64}$")) return null;
            return new(Job.Lookup,registered+".exe","Check Windows App Paths for "+registered+".exe. You’ll review the full path separately before launch.");
        }
        string web=key switch {
            "youtube"=>"https://www.youtube.com/", "google" or "browser" or "my browser"=>"https://www.google.com/",
            "gmail"=>"https://mail.google.com/", "chatgpt"=>"https://chatgpt.com/", _=>targetName
        };
        if (!web.Contains("://")) web="https://"+web;
        if (web.Any(char.IsWhiteSpace) || web.Contains('\\') ||
            !Uri.TryCreate(web,UriKind.Absolute,out var uri) || uri.Scheme!="https" ||
            uri.UserInfo.Length!=0 || uri.HostNameType!=UriHostNameType.Dns || !uri.Host.Contains('.') || !uri.IsDefaultPort)
            return null;
        var safe=new UriBuilder(uri){Host=uri.IdnHost}.Uri;
        return new(Job.Website,safe.AbsoluteUri,"Open this address in your default browser. The site will receive your visit.\n\n"+safe.AbsoluteUri);
    }
    public Plan? Suggestion(string proposed)
    {
        if(string.IsNullOrWhiteSpace(proposed)) return null;
        var plan=Local(proposed);
        static bool Safe(Plan p)=>p.Kind is Job.App or Job.Folder or Job.Search or Job.Website or Job.Note or Job.CreateFolder or Job.Status or Job.Find or Job.Remind
            || p.Kind==Job.Batch && p.Steps!.All(Safe);
        return plan!=null && Safe(plan)?plan:null;
    }
}
