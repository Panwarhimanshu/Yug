using System.Text.RegularExpressions;

namespace Yug;

// People saved in Yug, so "call Amit" knows the number. A web app can't read the phone's own contacts.
public sealed record Contact(string Name, string Phone);

public static class Contacts
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const string Number = @"(?<tel>\+?[\d][\d\s().-]{1,22}\d)";
    static readonly Regex Save = new($@"^(?:save|add|new) (?:a )?(?:contact|number|phone number)(?: (?:for|of|named))?[:\s]+(?<name>[^\d+]+?)[\s,:-]+{Number}$|^save (?<name>[^\d+]+?)(?:['’]s)? (?:phone )?(?:number|contact)?(?: as| is|:)?\s*{Number}$", Opt);
    static readonly Regex Remove = new(@"^(?:delete|remove) (?:the )?contact[:\s]+(?<name>.+?)[.!]?$", Opt);
    static readonly Regex Call = new(
        @"^(?:make a (?:phone )?call to|give a call to|call up|call|phone|dial|ring)\s+(?<who>.+?)(?:\s+(?:from|on|with|using) my (?:i?phone|mobile|android))?(?:\s+(?:now|please))?[.!?]?$|" +
        @"^(?<who>.+?)\s*(?:ko|ne|को|ને)\s+(?:(?:call|phone|fone|कॉल|फ़ोन|फोन|કૉલ|કોલ|ફોન)\s+)(?:karo|kar do|lagao|lagado|kari do|jodo|करो|कर दो|लगाओ|लगा दो|करें|કરો|કરી દો|કર|લગાવો|જોડો)[.!?।]?$", Opt);

    public static string? Clean(string phone)
    {
        var digits = new string(phone.Where(char.IsAsciiDigit).ToArray());
        return digits.Length is >= 3 and <= 15 ? (phone.TrimStart().StartsWith('+') ? "+" : "") + digits : null;
    }

    // Reads the request only. The number is looked up afterwards, where the saved people are.
    public static Plan? Parse(string text)
    {
        if (Save.Match(text) is { Success: true } s && Clean(s.Groups["tel"].Value) is string phone)
        {
            var name = s.Groups["name"].Value.Trim();
            if (name.Length is 0 or > 60) return null;
            return new(Job.SaveContact, name, $"{name}\n{phone}\n\nSaved encrypted on this PC, so you can say “Yug, call {name}”. It replaces an earlier number for the same name.", phone);
        }
        if (Remove.Match(text) is { Success: true } r)
            return new(Job.DeleteContact, r.Groups["name"].Value.Trim(), "Delete this person’s number from Yug.\n\n" + r.Groups["name"].Value.Trim());
        if (Call.Match(text) is { Success: true } c)
        {
            var who = c.Groups["who"].Value.Trim();
            if (who.Length > 40 || who.Split(' ').Length > 4) return null;
            return Calling(who, Clean(who) is string direct && !who.Any(char.IsLetter) ? direct : "");
        }
        return null;
    }
    static Plan Calling(string name, string phone) => new(Job.Call, name, $"{name}\n{phone}\n\nYour phone shows this call and you tap to start it.", phone);

    // Finds the person, forgiving small spelling slips such as "omit" for "Amit".
    public static Plan Resolve(Plan plan, IReadOnlyList<Contact> people)
    {
        if (plan.Kind == Job.Batch) return Planner.Together(plan.Steps!.Select(s => Resolve(s, people)).ToList());
        if (plan.Kind != Job.Call || plan.Data.Length > 0) return plan;
        string who = plan.Target;
        List<Contact> found = people.Where(p => Same(p.Name, who)).ToList();
        if (found.Count == 0) found = people.Where(p => p.Name.Split(' ').Any(w => Same(w, who))).ToList();
        if (found.Count == 0) found = people.Where(p => p.Name.Split(' ').Append(p.Name).Any(w => Close(w, who))).ToList();
        return found.Count switch
        {
            1 => Calling(found[0].Name, found[0].Phone),
            0 => throw new ArgumentException($"I don’t have a number for {who}. Type “Save contact {who} 98765 43210” with their number first."),
            _ => throw new ArgumentException($"More than one person matches {who}: {string.Join(", ", found.Select(f => f.Name))}. Say the full name.")
        };
    }
    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    internal static bool Close(string a, string b)
    {
        a = a.ToLowerInvariant(); b = b.ToLowerInvariant();
        if (a.Length < 3 || b.Length < 3) return false;
        int[] row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int diagonal = row[0]; row[0] = i;
            for (int j = 1; j <= b.Length; j++) { int up = row[j]; row[j] = Math.Min(Math.Min(up, row[j - 1]) + 1, diagonal + (a[i - 1] == b[j - 1] ? 0 : 1)); diagonal = up; }
        }
        return row[b.Length] <= (Math.Min(a.Length, b.Length) >= 6 ? 2 : 1);
    }
}
