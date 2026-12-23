using System.IO;
using System.Text.Json;

namespace Yug;

// Non-secret preferences, stored in the owner-only install folder. Keys and tokens are
// kept separately with Windows DPAPI (see Owner).
internal sealed class Prefs
{
    public string Language { get; set; } = "en";            // en, hi, gu. Earlier versions saved "auto", which now means English
    public bool StayAwake { get; set; } = true;              // keep the PC from idling to sleep, so "Hey Yug" is heard
    public bool SpeakReplies { get; set; } = true;
    public string Voice { get; set; } = "";                  // Windows voice name, or "online:<voice>"
    public bool AllowOpenAi { get; set; }                    // consent to send chats, chosen emails and audio to OpenAI
    public bool OnlineVoice { get; set; }                    // consent to use OpenAI's voice when Windows has none

    public bool WrapUp { get; set; } = true;                 // the 6 PM wrap-up
    public string LastWrap { get; set; } = "";               // the day it was last given

    static string Path => System.IO.Path.Combine(Owner.Root, "prefs.json");
    public static Prefs Current { get; private set; } = Load();

    static Prefs Load()
    {
        try { return File.Exists(Path) ? JsonSerializer.Deserialize<Prefs>(File.ReadAllText(Path)) ?? new() : new(); }
        catch { return new(); }
    }
    public void Save()
    {
        // Before installation there is no protected folder; keep preferences for this session only.
        if (Directory.Exists(Owner.Root)) File.WriteAllText(Path, JsonSerializer.Serialize(this));
    }
    public static void Reset() { if (File.Exists(Path)) File.Delete(Path); Current = new(); }

    [System.Text.Json.Serialization.JsonIgnore]
    public Lang Reply => Langs.FromCode(Language) ?? Lang.En;
}

// Settings that come from the environment, so no credentials live in the source.
// See config.example.env.
internal static class Config
{
    static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v.Trim() : null;
    public static string? GoogleClientId => Env("YUG_GOOGLE_CLIENT_ID");
    public static string? GoogleClientSecret => Env("YUG_GOOGLE_CLIENT_SECRET");
    public static bool GmailConfigured => GoogleClientId != null && GoogleClientSecret != null;
    // A key saved in Yug wins; OPENAI_API_KEY is a fallback for developers.
    public static string? OpenAiKey => Owner.HasKey ? Owner.Read() : Env("OPENAI_API_KEY");
    public static bool HasOpenAi => Owner.HasKey || Env("OPENAI_API_KEY") != null;
}
