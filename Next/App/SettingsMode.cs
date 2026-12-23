using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Yug;

// Settings and privacy: language and voice, OpenAI consent, connected services and stored data.
public partial class MainWindow
{
    bool refreshingSettings;

    void RefreshSettings()
    {
        refreshingSettings = true;
        var p = Prefs.Current;
        LangChoice.SelectedItem = LangChoice.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == p.Language) ?? LangChoice.Items[0];
        SpeakChoice.IsChecked = p.SpeakReplies;
        AwakeChoice.IsChecked = p.StayAwake;
        AllowAi.IsChecked = p.AllowOpenAi;
        WrapChoice.IsChecked = p.WrapUp;
        AllowVoice.IsChecked = p.OnlineVoice;

        VoiceChoice.Items.Clear();
        VoiceChoice.Items.Add(new ComboBoxItem { Content = "Automatic (best voice for the reply language)", Tag = "" });
        var voices = new List<Windows.Media.SpeechSynthesis.VoiceInformation>();
        try { voices = Mouth.Voices.ToList(); } catch { }
        foreach (var v in voices) VoiceChoice.Items.Add(new ComboBoxItem { Content = $"{v.DisplayName} ({v.Language})", Tag = v.DisplayName });
        foreach (var online in new[] { "coral", "alloy", "sage", "verse" })
            VoiceChoice.Items.Add(new ComboBoxItem { Content = $"OpenAI voice: {online} (online, all languages)", Tag = "online:" + online, IsEnabled = p.OnlineVoice });
        VoiceChoice.SelectedItem = VoiceChoice.Items.Cast<ComboBoxItem>().FirstOrDefault(i => (string)i.Tag == p.Voice) ?? VoiceChoice.Items[0];

        string Has(Lang l) => voices.Any(v => v.Language.StartsWith(Langs.Code(l)[..2], StringComparison.OrdinalIgnoreCase)) ? "yes" : "no";
        VoiceNote.Text = (Offline.HasVoice(Lang.Hi) ? "Hindi and Gujarati use Yug’s free offline voice when Windows has none. " : "") +
            $"Windows voices on this PC — English: {Has(Lang.En)}, Hindi: {Has(Lang.Hi)}, Gujarati: {Has(Lang.Gu)}. " +
            (Has(Lang.Hi) == "no" ? "For a free Hindi voice, add Hindi with Text-to-speech in Windows Settings › Time & language › Language & region. " : "") +
            (Has(Lang.Gu) == "no" && !Offline.HasVoice(Lang.Gu) ? "Windows has no Gujarati voice; allow OpenAI's voice below, or Gujarati replies are shown as text." : "");

        AiState.Text = Yug.Owner.HasKey ? "OpenAI key: saved on this PC (encrypted for your Windows account)."
            : Config.HasOpenAi ? "OpenAI key: from the OPENAI_API_KEY environment variable."
            : "OpenAI key: none. Chat answers, smart summaries, drafts, minutes, transcription and Hindi or Gujarati speech need one. API usage is billed by OpenAI.";

        if (Yug.Owner.HasGmail)
        {
            string address = "";
            try { address = Yug.Owner.LoadGmail().Address; } catch { }
            GmailState.Text = "Gmail: connected as " + address;
            GmailButton.Content = "Disconnect Gmail";
            GmailButton.IsEnabled = true;
        }
        else
        {
            GmailState.Text = Config.GmailConfigured ? "Gmail: not connected." : "Gmail: needs setup (YUG_GOOGLE_CLIENT_ID and YUG_GOOGLE_CLIENT_SECRET, see Guide.txt).";
            GmailButton.Content = "Connect Gmail";
            GmailButton.IsEnabled = Config.GmailConfigured;
        }

        int meetings = Directory.Exists(Yug.Owner.Root) && Directory.Exists(Path.Combine(Yug.Owner.Root, "meetings")) ? Directory.GetDirectories(Path.Combine(Yug.Owner.Root, "meetings")).Length : 0;
        DataState.Text = Directory.Exists(Yug.Owner.Root)
            ? $"{meetings} saved meeting(s) and {(Yug.Owner.Existing ? Yug.Owner.LoadMemories().Count : 0)} memory item(s). Recordings, transcripts, minutes, preferences, encrypted keys, and what you asked Yug to remember or log as finished are kept in {Yug.Owner.Root}, readable only by your Windows account. Conversations and email content are not saved; they clear when Yug locks. The finished-work log keeps the subject and recipient of emails you send with Yug for 60 days."
            : "Nothing is stored until Yug is installed. Conversations and email content are never saved.";
        DataConfirm.Visibility = Visibility.Collapsed;
        refreshingSettings = false;
    }

    void LangChoiceChanged(object s, SelectionChangedEventArgs e)
    {
        if (refreshingSettings || LangChoice.SelectedItem is not ComboBoxItem { Tag: string code }) return;
        Prefs.Current.Language = code;
        Prefs.Current.Save();
        asked = null;
        lang = ReplyLang;
    }

    void SpeakChoiceClick(object s, RoutedEventArgs e)
    {
        Prefs.Current.SpeakReplies = SpeakChoice.IsChecked == true;
        Prefs.Current.Save();
        if (!Prefs.Current.SpeakReplies) Mouth.Stop();
    }

    void AwakeChoiceClick(object s, RoutedEventArgs e)
    {
        Prefs.Current.StayAwake = AwakeChoice.IsChecked == true;
        Prefs.Current.Save();
        KeepListening();
    }

    void VoiceChoiceChanged(object s, SelectionChangedEventArgs e)
    {
        if (refreshingSettings || VoiceChoice.SelectedItem is not ComboBoxItem { Tag: string voice }) return;
        Prefs.Current.Voice = voice;
        Prefs.Current.Save();
    }

    async void TestVoiceClick(object s, RoutedEventArgs e)
    {
        var l = ReplyLang;
        await Say(l switch { Lang.Hi => "नमस्ते, मैं Yug हूँ। आज क्या मदद करूँ?", Lang.Gu => "નમસ્તે, હું Yug છું. આજે શું મદદ કરું?", _ => "Hello, I'm Yug. How can I help today?" }, l);
    }

    void AllowAiClick(object s, RoutedEventArgs e)
    {
        Prefs.Current.AllowOpenAi = AllowAi.IsChecked == true;
        Prefs.Current.Save();
        if (Prefs.Current.AllowOpenAi && !Config.HasOpenAi) PanelNote("Allowed, but there's no OpenAI key yet. Choose API key… to add one.");
    }

    void AllowVoiceClick(object s, RoutedEventArgs e)
    {
        Prefs.Current.OnlineVoice = AllowVoice.IsChecked == true;
        if (!Prefs.Current.OnlineVoice && Prefs.Current.Voice.StartsWith("online:")) Prefs.Current.Voice = "";
        Prefs.Current.Save();
        RefreshSettings();
    }

    // These open the existing reviewed screens on the Assistant tab.
    void SettingsKeyClick(object s, RoutedEventArgs e) { if (FromSettings()) Keys(s, e); }
    void SettingsVoiceClick(object s, RoutedEventArgs e) { if (FromSettings()) VoiceClick(s, e); }
    void SettingsPhoneClick(object s, RoutedEventArgs e) { if (FromSettings()) PhoneClick(s, e); }
    bool FromSettings()
    {
        if (!unlocked || busy || listening) return false;
        ShowTab(Tab.Home);
        if (page != Page.Write) Write(draft);
        return true;
    }

    async void GmailButtonClick(object s, RoutedEventArgs e)
    {
        if (!Yug.Owner.HasGmail) { ShowTab(Tab.Mail); ConnectGmailClick(s, e); return; }
        if (MessageBox.Show(this, "Disconnect Gmail? Yug will revoke its access at Google and delete the sign-in token from this PC.",
                "Yug", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        await DisconnectGmail();
        RefreshSettings();
        PanelNote("Gmail disconnected.");
    }

    void DeleteAllMeetingsClick(object s, RoutedEventArgs e) => DataConfirm.Visibility = Visibility.Visible;

    void ConfirmDeleteAllClick(object s, RoutedEventArgs e)
    {
        if (recorder != null) { PanelNote("Stop the recording first."); return; }
        try
        {
            var dir = Path.Combine(Yug.Owner.Root, "meetings");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            ClearMeetingView();
            PanelNote("All meetings were deleted from this PC.");
        }
        catch (Exception err) { PanelNote(err.Message); }
        RefreshSettings();
    }

    void ResetPrefsClick(object s, RoutedEventArgs e)
    {
        Prefs.Reset();
        RefreshSettings();
        PanelNote("Preferences reset. Keys, Gmail and meetings were not changed.");
    }
}
