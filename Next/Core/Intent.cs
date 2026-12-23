using System.Text.RegularExpressions;

namespace Yug;

public enum Want { Local, MailOverview, MailSearch, MailDraft, MeetingStart, MeetingStop, SwitchLanguage, Chat }
public sealed record Intent(Want Kind, string Detail = "", Lang? Language = null);

// Decides what a typed or spoken request is for, in English, Hindi or Gujarati.
public static class Intents
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly Regex MailWord = new(@"\b(e-?mails?|mails?|inbox|gmail)\b|ईमेल|ई-मेल|मेल|इनबॉक्स|जीमेल|ઈમેલ|ઇમેઇલ|ઈ-મેલ|મેલ|ઇનબોક્સ|જીમેલ", Opt);
    static readonly Regex DraftWord = new(@"\b(reply|respond|draft|write back|jawab|javab)\b|जवाब|रिप्लाई|ड्राफ्ट|જવાબ|રિપ્લાય|ડ્રાફ્ટ", Opt);
    static readonly Regex From = new(@"\bfrom\s+(?<who>[\w.@+-]+)|(?<who>[\w.@+-]+)\s+(?:se|ka|ki|ke|से|का|की|के|થી|નો|ના|ની)\s+(?:aaye|aaya|aayi|आए|आया|आई|આવેલા|આવેલો|આવેલી)?\s*(?:e-?mails?|mails?|ईमेल|मेल|ઈમેલ|મેલ)", Opt);
    static readonly Regex About = new(@"\b(?:about|regarding|on)\s+(?<what>.+?)\s*$|(?<what>.+?)\s+(?:ke bare me|ke baare mein|ke bare mein|के बारे में|વિશે|અંગે)", Opt);
    static readonly Regex SearchWord = new(@"\b(search|find|look for|dhundo|khojo|shodho)\b|ढूंढो|ढूँढो|खोजो|શોધો|from\s|से\s|થી\s", Opt);
    // "Reply to Rahul saying 5 pm works", "राहुल को जवाब दो कि...", "Priya ne reply karo ke...".
    static readonly Regex ReplyTo = new(@"^(?:(?:please|can you|could you|yug)[,\s]+)*(?:reply|respond|write back|draft (?:a )?reply)\s+to\s+\S+|\S+\s+(?:ko|ne|को|ને)\s+(?:email\s+|mail\s+|ईमेल\s+|ઈમેલ\s+)?(?:reply|jawab|javab|जवाब|रिप्लाई|જવાબ|રિપ્લાય)", Opt);
    static readonly Regex Recording = new(@"\b(record|recording)\b|रिकॉर्ड|रिकार्ड|રેકોર્ડ", Opt);
    static readonly Regex Meeting = new(@"\bmeeting\b|मीटिंग|बैठक|મીટિંગ|બેઠક", Opt);
    static readonly Regex StopWord = new(@"\b(stop|end|finish|band|bandh|rok)\b|बंद|रोको|ख़त्म|खत्म|બંધ|રોકો|પૂરું", Opt);
    static readonly Regex StartWord = new(@"\b(start|begin|shuru|chalu)\b|शुरू|चालू|शुरु|શરૂ|ચાલુ|करो|કરો|record (the|this|my|a) meeting", Opt);

    public static Intent Route(string text, Func<string, Plan?> local)
    {
        if (Langs.ParseSwitch(text) is Lang lang) return new(Want.SwitchLanguage, "", lang);
        if (Recording.IsMatch(text))
        {
            if (StopWord.IsMatch(text)) return new(Want.MeetingStop);
            if (StartWord.IsMatch(text) || Meeting.IsMatch(text)) return new(Want.MeetingStart);
        }
        // PC commands first, so "open gmail" or "search the web for email tips" stay commands.
        try { if (local(text) != null) return new(Want.Local); }
        catch (ArgumentException) { return new(Want.Local); }
        if (ReplyTo.IsMatch(text) || MailDesk.IsNew(text)) return new(Want.MailDraft, text);
        if (MailWord.IsMatch(text))
        {
            if (DraftWord.IsMatch(text)) return new(Want.MailDraft, text);
            var from = From.Match(text);
            if (from.Success && !MailWord.IsMatch(from.Groups["who"].Value)) return new(Want.MailSearch, "from:" + from.Groups["who"].Value);
            var about = About.Match(text);
            if (about.Success && SearchWord.IsMatch(text)) return new(Want.MailSearch, MailWord.Replace(about.Groups["what"].Value, "").Trim());
            return new(Want.MailOverview);
        }
        return new(Want.Chat);
    }
}
