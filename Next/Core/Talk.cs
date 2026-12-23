using System.Text.RegularExpressions;

namespace Yug;

public enum Answer { Yes, No }
// What to do with a phrase that sounded like someone calling Yug.
public enum Call { Ignore, Wake, Transcribe, Dictate }

// Spoken side of a review: what Yug asks aloud and which answers count.
public static class Talk
{
    static readonly Regex Name = new(
        @"^(?:(?:hey|hay|hi|hello|ok|okay|arre|are|oh?|हे|हाय|हेलो|हैलो|ओके|अरे|ओ|હે|હાય|હેલો|ઓકે|અરે|ઓ|એ)[\s,.!]+)?" +
        @"(?:yug|yugh|yuge|yoog|yuk|युग|यूग|युक|યુગ|યૂગ|યુક)(?=$|[\s,.!?।:;-])[\s,.!?।:;-]*(?<rest>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    // "Yug, can you check my email?" -> "can you check my email?". Null when Yug wasn't called.
    public static string? AfterName(string transcript) =>
        Name.Match(transcript.Trim().TrimStart('"', '“', '\'', '-', ' ')) is { Success: true } m ? m.Groups["rest"].Value.Trim() : null;

    // The free offline model spells the name the way it sounds ("look", "youke", "heyug"), so it is
    // matched loosely. Only used on speech that already sounded like a call and in the owner's voice.
    static readonly Regex LooseName = new(
        @"^(?:(?:h[aeiy]{0,3}|hello|ok|okay|are|हे|हाय|अरे|ओ|હે|અરે|ઓ|એ)[\s,.!]+)?(?:(?:h[aei]*)?[yjl]\s?[aeou]{1,3}\s?[gk]+h?e?|h[aei]+\s?hug|hyuk|hyug)(?=$|[\s,.])[\s,.]*(?<rest>.*)$|" +
        @"^(?:(?:हे|हाय|अरे|ओ|હે|અરે|ઓ|એ)\s*)?[यजયજ][ुूोુૂો]\s?[गकગક](?=$|[\s,.])[\s,.]*(?<rest>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    public static string? AfterLooseName(string transcript) =>
        AfterName(transcript) ?? (LooseName.Match(transcript.Trim()) is { Success: true } m ? m.Groups["rest"].Value.Trim() : null);

    // "Hey Yug, open" is only a call: there is nothing to open yet, so Yug asks what you need.
    static readonly Regex JustOpen = new(@"^\W*(?:(?:please|can you|yug)\W+)*(?:open(?:\s+up|\s+yourself|\s+yug)?|opened|wake\s*up|start|come on|khol|kholo|khul|khulo|khul ja(?:o)?|chalu|uth(?:o)?|ओपन|खोल|खोलो|खुलो|खुल जा|खुल जाओ|उठो|चालू|ઓપન|ખોલ|ખોલો|ખુલ|ખુલો|ખૂલો|ચાલુ|ઉઠો)(?:\s+(?:please|now|yug|karo|कर|करो|हो जाओ|કર|કરો|થા))*\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public static bool OnlyOpen(string request) => JustOpen.IsMatch(request);

    // Short commands lose their vowels offline ("cek ma emal"). The consonants still identify the common ones.
    static readonly string[] Common = ["check my email", "check my mail", "brief me", "show my reminders", "check pc status", "lock my pc",
        "open calculator", "open downloads", "open documents", "open notepad", "open settings", "open chrome", "record the meeting", "stop recording"];
    static string Bones(string s) => Regex.Replace(Regex.Replace(s.ToLowerInvariant().Replace('c', 'k').Replace("ph", "f"), "[^a-z]|[aeiouyh]", ""), @"(.)\1+", "$1");
    static readonly (Regex Heard, string Word)[] Spelling = [(new(@"\bc?h?ek\b|\bchec\b"), "check"), (new(@"\bpce\b"), "pc"), (new(@"\bkal[ck]ulat[eo]r\b"), "calculator"), (new(@"\bremin me\b"), "remind me"), (new(@"\bmaill\b"), "mail")];
    public static string Repair(string heard)
    {
        if (heard.Any(c => c > 127)) return heard;
        foreach (var (wrong, word) in Spelling) heard = wrong.Replace(heard, word);
        return Common.FirstOrDefault(c => Bones(c) == Bones(heard)) ?? heard;
    }

    // The Windows recognizer only knows English and often hears "Yug" as "you", so what it reports
    // ("hey yug ...", where "..." is any speech) is only a hint. With a transcript available, every
    // candidate is checked for the name; without one, a clear greeting is required.
    public static Call Triage(string heard, bool transcripts)
    {
        var words = heard.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        bool greeted = words.Length > 1 && words[0] is "hey" or "hi" or "hello" or "okay";
        var name = words.ElementAtOrDefault(greeted ? 1 : 0);
        bool named = name == "yug", more = words.Length > (greeted ? 2 : 1);   // "hey yug open" may be the start of "open calculator", so its words are checked too
        if (named && greeted && !more) return Call.Wake;
        if (transcripts) return named || (greeted && name == "you") ? Call.Transcribe : Call.Ignore;
        return named && greeted && words[0] != "okay" ? Call.Dictate : Call.Ignore;
    }

    // Romanized words the Windows English recognizer can listen for.
    public static readonly string[] Yes = [
        "do", "do it", "yes", "yes do it", "go ahead", "okay", "okay do it", "confirm",
        "karo", "kar do", "haan", "haan karo", "theek hai", "kari do", "barabar", "chalo", "ha"
    ];
    public static readonly string[] No = ["no", "cancel", "stop", "don't", "leave it", "mat karo", "nahi", "ruko", "rehne do", "na", "reva do"];
    // Typed or transcribed answers can also be in Devanagari or Gujarati script.
    static readonly string[] YesNative = [
        "हाँ", "हां", "हा", "जी", "जी हाँ", "जी हां", "करो", "कर दो", "हाँ करो", "हां करो", "ठीक है", "चलो", "कर दीजिए",
        "હા", "હા કરો", "કરો", "કરી દો", "બરાબર", "ચાલો", "જી", "ji", "ji haan", "haan ji", "thik hai", "kar dijiye"
    ];
    static readonly string[] NoNative = [
        "नहीं", "नही", "मत करो", "रुको", "रहने दो", "कैंसल", "ना",
        "ના", "નહીં", "ન કરો", "રહેવા દો", "રોકો", "કેન્સલ", "nai", "na karo", "rahne do", "rok do"
    ];

    public static Answer? Hear(string heard)
    {
        var text = string.Join(' ', heard.ToLowerInvariant().Trim().TrimEnd('.', '!', '?', ',', '।')
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (No.Contains(text) || NoNative.Contains(text)) return Answer.No;
        if (Yes.Contains(text) || YesNative.Contains(text)) return Answer.Yes;
        return null;
    }

    // PowerShell, key changes and sending email keep Windows Hello even when your voice says yes.
    public static bool NeedsHello(Plan plan) => plan.Kind is Job.Shell or Job.SaveKey or Job.ClearKey or Job.MailSend;

    // Asked for by name, private to this PC and easy to undo, so on the unlocked PC these run at once.
    public static bool RunsAtOnce(Plan plan) => plan.Kind is Job.Remember or Job.Recall or Job.Focus or Job.EndFocus or Job.Log or Job.Wrap or Job.Weekly or Job.Prep;

    public static string Question(Plan plan) => Question(plan, Lang.En);

    public static string Question(Plan plan, Lang lang)
    {
        string name = plan.Kind switch
        {
            Job.App => plan.Description.Split('\n')[0],
            Job.RegisteredApp or Job.Lookup => Path.GetFileNameWithoutExtension(plan.Target),
            Job.Folder => Path.GetFileName(plan.Target.TrimEnd('\\', '/')),
            Job.Website => new Uri(plan.Target).Host,
            Job.Search => Uri.UnescapeDataString(plan.Target[(plan.Target.IndexOf("q=") + 2)..]),
            Job.Find => plan.Target,
            Job.Note => plan.Data,
            Job.Remind => plan.Target + ", " + plan.Reminder!.At.ToString("d MMM, h:mm tt", System.Globalization.CultureInfo.InvariantCulture),
            Job.Batch => plan.Steps!.Count.ToString(),
            Job.CreateFolder => Path.GetFileName(plan.Target),
            Job.Call or Job.SaveContact or Job.DeleteContact or Job.Remember or Job.Forget or Job.Focus or Job.Log => plan.Target,
            Job.ShowFile => Path.GetFileName(plan.Target),
            _ => ""
        };
        return (plan.Kind, lang) switch
        {
            (Job.App, Lang.Hi) => $"क्या {name} खोल दूँ?",
            (Job.App, Lang.Gu) => $"{name} ખોલું?",
            (Job.App, _) => $"Can I open {name}?",
            (Job.RegisteredApp, Lang.Hi) => $"क्या {name} चालू कर दूँ?",
            (Job.RegisteredApp, Lang.Gu) => $"{name} ચાલુ કરું?",
            (Job.RegisteredApp, _) => $"Can I start {name}?",
            (Job.Lookup, Lang.Hi) => $"क्या {name} ढूँढ लूँ?",
            (Job.Lookup, Lang.Gu) => $"{name} શોધું?",
            (Job.Lookup, _) => $"Can I look up {name}?",
            (Job.Folder, Lang.Hi) => $"क्या आपका {name} फ़ोल्डर खोल दूँ?",
            (Job.Folder, Lang.Gu) => $"તમારું {name} ફોલ્ડર ખોલું?",
            (Job.Folder, _) => $"Can I open your {name} folder?",
            (Job.Website, Lang.Hi) => $"क्या {name} खोल दूँ?",
            (Job.Website, Lang.Gu) => $"{name} ખોલું?",
            (Job.Website, _) => $"Can I open {name}?",
            (Job.Search, Lang.Hi) => $"क्या वेब पर “{name}” खोज दूँ?",
            (Job.Search, Lang.Gu) => $"વેબ પર “{name}” શોધું?",
            (Job.Search, _) => $"Can I search the web for {name}?",
            (Job.Find, Lang.Hi) => $"क्या “{name}” नाम की फ़ाइलें ढूँढ दूँ?",
            (Job.Find, Lang.Gu) => $"“{name}” નામની ફાઇલો શોધું?",
            (Job.Find, _) => plan.Files != null ? $"Can I look for {name} in your files?" : $"Can I look for files named {name}?",
            (Job.Note, Lang.Hi) => $"क्या यह नोट सेव कर दूँ: {name}?",
            (Job.Note, Lang.Gu) => $"આ નોંધ સેવ કરું: {name}?",
            (Job.Note, _) => $"Can I save the note: {name}?",
            (Job.CreateFolder, Lang.Hi) => $"क्या {name} नाम का फ़ोल्डर बना दूँ?",
            (Job.CreateFolder, Lang.Gu) => $"{name} નામનું ફોલ્ડર બનાવું?",
            (Job.CreateFolder, _) => $"Can I create the folder {name}?",
            (Job.Status, Lang.Hi) => "क्या पीसी का स्टेटस देख लूँ?",
            (Job.Status, Lang.Gu) => "પીસીનું સ્ટેટસ જોઉં?",
            (Job.Status, _) => "Can I check your PC status?",
            (Job.Lock, Lang.Hi) => "क्या पीसी लॉक कर दूँ?",
            (Job.Lock, Lang.Gu) => "પીસી લૉક કરું?",
            (Job.Lock, _) => "Can I lock your PC?",
            (Job.Remind, Lang.Hi) => $"क्या यह रिमाइंडर लगा दूँ: {name}?",
            (Job.Remind, Lang.Gu) => $"આ રિમાઇન્ડર સેટ કરું: {name}?",
            (Job.Remind, _) => $"Can I set this reminder: {name}?",
            (Job.Batch, Lang.Hi) => $"क्या ये {name} काम कर दूँ?",
            (Job.Batch, Lang.Gu) => $"આ {name} કામ કરી દઉં?",
            (Job.Batch, _) => $"Can I do these {name} things?",
            (Job.Reminders or Job.ClearReminders, Lang.Hi) => plan.Kind == Job.Reminders ? "क्या रिमाइंडर दिखा दूँ?" : "क्या सारे रिमाइंडर हटा दूँ?",
            (Job.Reminders or Job.ClearReminders, Lang.Gu) => plan.Kind == Job.Reminders ? "રિમાઇન્ડર બતાવું?" : "બધા રિમાઇન્ડર કાઢી નાખું?",
            (Job.Reminders, _) => "Can I show your reminders?",
            (Job.ClearReminders, _) => "Can I delete all your reminders?",
            (Job.Call, Lang.Hi) => $"क्या {name} को कॉल लगाऊँ?",
            (Job.Call, Lang.Gu) => $"{name} ને કૉલ લગાવું?",
            (Job.Call, _) => $"Shall I call {name}?",
            (Job.SaveContact, Lang.Hi) => $"क्या {name} का नंबर सेव कर दूँ?",
            (Job.SaveContact, Lang.Gu) => $"{name} નો નંબર સેવ કરું?",
            (Job.SaveContact, _) => $"Can I save the number for {name}?",
            (Job.DeleteContact, Lang.Hi) => $"क्या {name} का नंबर हटा दूँ?",
            (Job.DeleteContact, Lang.Gu) => $"{name} નો નંબર કાઢી નાખું?",
            (Job.DeleteContact, _) => $"Can I delete the number for {name}?",
            (Job.Remember, Lang.Hi) => $"क्या यह याद रख लूँ: {name}?",
            (Job.Remember, Lang.Gu) => $"આ યાદ રાખું: {name}?",
            (Job.Remember, _) => $"Shall I remember this: {name}?",
            (Job.Forget, Lang.Hi) => name.Length > 0 ? $"क्या {name} के बारे में भूल जाऊँ?" : "क्या सब कुछ भूल जाऊँ?",
            (Job.Forget, Lang.Gu) => name.Length > 0 ? $"{name} વિશે ભૂલી જાઉં?" : "બધું ભૂલી જાઉં?",
            (Job.Forget, _) => name.Length > 0 ? $"Shall I forget what you told me about {name}?" : "Shall I forget everything you told me?",
            (Job.Recall, Lang.Hi) => "क्या याद रखी बातें दिखा दूँ?",
            (Job.Recall, Lang.Gu) => "યાદ રાખેલી વાતો બતાવું?",
            (Job.Recall, _) => "Can I show what I remember?",
            (Job.Focus, Lang.Hi) => $"क्या {name} मिनट का फोकस मोड चालू करूँ?",
            (Job.Focus, Lang.Gu) => $"{name} મિનિટનો ફોકસ મોડ ચાલુ કરું?",
            (Job.Focus, _) => $"Shall I start focus mode for {name} minutes?",
            (Job.EndFocus, Lang.Hi) => "क्या फोकस मोड बंद कर दूँ?",
            (Job.EndFocus, Lang.Gu) => "ફોકસ મોડ બંધ કરું?",
            (Job.EndFocus, _) => "Shall I end focus mode?",
            (Job.Clip, Lang.Hi) => "क्या कॉपी किया हुआ टेक्स्ट OpenAI को भेज दूँ?",
            (Job.Clip, Lang.Gu) => "કૉપી કરેલું લખાણ OpenAI ને મોકલું?",
            (Job.Clip, _) => "Can I send the copied text to OpenAI?",
            (Job.Log, Lang.Hi) => $"क्या इसे पूरा हुआ काम लिख लूँ: {name}?",
            (Job.Log, Lang.Gu) => $"આને પૂરું થયેલું કામ નોંધું: {name}?",
            (Job.Log, _) => $"Can I log this as finished: {name}?",
            (Job.Wrap, Lang.Hi) => "क्या आज का सार दिखा दूँ?",
            (Job.Wrap, Lang.Gu) => "આજનો સારાંશ બતાવું?",
            (Job.Wrap, _) => "Shall I wrap up your day?",
            (Job.Weekly, Lang.Hi) => "क्या हफ्ते की रिपोर्ट बना दूँ?",
            (Job.Weekly, Lang.Gu) => "અઠવાડિયાનો રિપોર્ટ બનાવું?",
            (Job.Weekly, _) => "Shall I draft your weekly report?",
            (Job.Prep, Lang.Hi) => "क्या कॉल की तैयारी दिखा दूँ?",
            (Job.Prep, Lang.Gu) => "કૉલની તૈયારી બતાવું?",
            (Job.Prep, _) => "Shall I prepare you for the call?",
            (Job.ShowFile, Lang.Hi) => $"क्या {name} फ़ोल्डर में दिखा दूँ?",
            (Job.ShowFile, Lang.Gu) => $"{name} ફોલ્ડરમાં બતાવું?",
            (Job.ShowFile, _) => $"Can I show {name} in its folder?",
            (Job.Ask, Lang.Hi) => "क्या इसे OpenAI को भेज दूँ?",
            (Job.Ask, Lang.Gu) => "આ OpenAI ને મોકલું?",
            (Job.Ask, _) => "Can I send this to OpenAI?",
            _ => Words.Get("hello_needed", lang)
        };
    }
}

// Short lines Yug says or shows, written for each language rather than translated word for word.
public static class Words
{
    static readonly Dictionary<string, (string En, string Hi, string Gu)> Lines = new()
    {
        ["yes_prompt"] = ("Yes?", "जी, बताइए?", "હા, બોલો?"),
        ["done"] = ("Done.", "हो गया।", "થઈ ગયું."),
        ["cancelled"] = ("Okay, cancelled. Nothing was changed.", "ठीक है, रद्द कर दिया। कुछ नहीं बदला।", "બરાબર, રદ કર્યું. કંઈ બદલાયું નથી."),
        ["unsupported"] = ("I can't do that on this PC yet.", "यह काम अभी इस पीसी पर नहीं हो सकता।", "આ કામ હજી આ પીસી પર થઈ શકતું નથી."),
        ["failed"] = ("That didn't work.", "यह नहीं हो पाया।", "આ થઈ શક્યું નહીં."),
        ["switched"] = ("Okay, I'll reply in English.", "ठीक है, अब जवाब हिंदी में मिलेंगे।", "બરાબર, હવે જવાબ ગુજરાતીમાં મળશે."),
        ["hello_needed"] = ("This one needs Windows Hello. Click Approve once.", "इसके लिए Windows Hello ज़रूरी है। Approve once पर क्लिक करें।", "આ માટે Windows Hello જરૂરી છે. Approve once પર ક્લિક કરો."),
        ["checking_mail"] = ("Checking your email…", "ईमेल चेक हो रहे हैं…", "ઈમેલ ચેક થઈ રહ્યા છે…"),
        ["mail_ready"] = ("The reply is ready. Check it, then send it with Windows Hello.", "जवाब तैयार है। देख लीजिए, फिर Windows Hello से भेजें।", "જવાબ તૈયાર છે. જોઈ લો, પછી Windows Hello થી મોકલો."),
        ["remembered"] = ("Okay, I’ll remember that.", "ठीक है, याद रखूँगा।", "બરાબર, યાદ રાખીશ."),
        ["logged"] = ("Nice. I’ve logged it.", "बढ़िया, लिख लिया।", "સરસ, નોંધી લીધું."),
        ["reminder"] = ("Reminder", "रिमाइंडर", "રિમાઇન્ડર"),
        ["mail_setup"] = ("Email isn't connected yet. Connect Gmail or try the demo inbox in Email.", "ईमेल अभी कनेक्ट नहीं है। Email में Gmail कनेक्ट करें या डेमो इनबॉक्स आज़माएँ।", "ઈમેલ હજી કનેક્ટ નથી. Email માં Gmail કનેક્ટ કરો અથવા ડેમો ઇનબોક્સ અજમાવો."),
        ["mail_draft_hint"] = ("Pick a message in Email and choose Draft reply. Nothing is sent until you confirm.", "Email में कोई मेल चुनें और Draft reply दबाएँ। आपकी पुष्टि के बिना कुछ नहीं भेजा जाएगा।", "Email માં કોઈ મેલ પસંદ કરો અને Draft reply દબાવો. તમારી પુષ્ટિ વગર કંઈ મોકલાશે નહીં."),
        ["need_ai"] = ("I need OpenAI to answer that. Add a key and allow OpenAI in Settings.", "इसका जवाब देने के लिए OpenAI चाहिए। Settings में key जोड़ें और OpenAI की अनुमति दें।", "આનો જવાબ આપવા OpenAI જોઈએ. Settings માં key ઉમેરો અને OpenAI ને મંજૂરી આપો."),
        ["meeting_consent"] = ("Open Meetings, confirm everyone agreed to be recorded, then press Start.", "Meetings खोलें, पुष्टि करें कि सबने रिकॉर्डिंग की सहमति दी है, फिर Start दबाएँ।", "Meetings ખોલો, બધાએ રેકોર્ડિંગની સંમતિ આપી છે તેની પુષ્ટિ કરો, પછી Start દબાવો."),
        ["recording_on"] = ("Recording started.", "रिकॉर्डिंग शुरू हो गई।", "રેકોર્ડિંગ શરૂ થયું."),
        ["recording_off"] = ("Recording stopped. Preparing the transcript.", "रिकॉर्डिंग बंद। ट्रांसक्रिप्ट तैयार हो रहा है।", "રેકોર્ડિંગ બંધ. ટ્રાન્સક્રિપ્ટ તૈયાર થઈ રહી છે."),
        ["not_recording"] = ("Nothing is being recorded right now.", "अभी कुछ रिकॉर्ड नहीं हो रहा।", "અત્યારે કંઈ રેકોર્ડ થઈ રહ્યું નથી."),
        ["mail_overview"] = ("Here's what stands out in your inbox.", "आपके इनबॉक्स में ये बातें ध्यान देने लायक हैं।", "તમારા ઇનબોક્સમાં આ બાબતો ધ્યાન આપવા જેવી છે."),
        ["mail_empty"] = ("No matching messages.", "कोई मैचिंग मेल नहीं मिला।", "કોઈ મેળ ખાતો મેલ મળ્યો નહીં."),
        ["important"] = ("Important", "ज़रूरी", "મહત્વના"),
        ["requests"] = ("Waiting on you", "आपसे अपेक्षित", "તમારી રાહ જુએ છે"),
        ["deadlines"] = ("Deadlines", "समय-सीमाएँ", "સમયમર્યાદા"),
        ["followups"] = ("Suggested follow-ups", "सुझाए गए फ़ॉलो-अप", "સૂચવેલા ફોલો-અપ"),
        ["fact"] = ("seen in email", "ईमेल में लिखा है", "ઈમેલમાં લખેલું છે"),
        ["inference"] = ("likely", "संभावित", "સંભવિત"),
        ["suggestion"] = ("suggestion", "सुझाव", "સૂચન"),
        ["unread"] = ("unread", "अनपढ़े", "વાંચ્યા વગરના"),
        ["thanks_reply"] = ("Thank you for your email. I'll get back to you on this shortly.", "आपके ईमेल के लिए धन्यवाद। इस बारे में जल्द ही आपको जवाब मिलेगा।", "તમારા ઈમેલ બદલ આભાર. હું આ અંગે ટૂંક સમયમાં તમને જવાબ આપીશ."),
        ["regards"] = ("Regards", "धन्यवाद", "આભાર"),
        ["hi_name"] = ("Hi {0},", "नमस्ते {0},", "નમસ્તે {0},"),
        ["says_deadline"] = ("{0} mentions “{1}”", "{0} में “{1}” लिखा है", "{0} માં “{1}” લખેલું છે"),
        ["is_urgent"] = ("{0} is marked as urgent or important", "{0} को ज़रूरी या अर्जेंट बताया गया है", "{0} ને તાત્કાલિક અથવા મહત્વનું ગણાવ્યું છે"),
        ["asks"] = ("{0} seems to ask you for something", "{0} में शायद आपसे कुछ माँगा गया है", "{0} માં કદાચ તમારી પાસે કંઈક માગ્યું છે"),
        ["reply_to"] = ("Reply to {0} about “{1}”", "{0} को “{1}” के बारे में जवाब दें", "{0} ને “{1}” વિશે જવાબ આપો"),
    };

    public static string Get(string key, Lang lang)
    {
        var line = Lines[key];
        return lang switch { Lang.Hi => line.Hi, Lang.Gu => line.Gu, _ => line.En };
    }
}
