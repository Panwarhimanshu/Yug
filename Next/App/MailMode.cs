using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;

namespace Yug;

// Email: connect Gmail with Google sign-in (or use the labeled demo inbox), get an overview,
// read and search, draft replies, and send only after an explicit, verified confirmation.
public partial class MainWindow
{
    IMailbox? mailbox;
    readonly List<Mail> mails = new();
    Mail? reading;
    Draft draftMeta = new("", "", "");
    readonly Outbox outbox = new();
    Tokens? gmailTokens;

    IMailbox? CurrentMailbox()
    {
        if (mailbox == null && Yug.Owner.HasGmail && Config.GmailConfigured)
        {
            try { mailbox = new GmailMailbox(Net, GmailAccess, Yug.Owner.LoadGmail().Address); }
            catch (Exception err) { PanelNote("Saved Gmail sign-in can't be read: " + err.Message); }
        }
        return mailbox;
    }

    async Task<string> GmailAccess(CancellationToken token)
    {
        if (gmailTokens is Tokens t && t.Expires > DateTimeOffset.UtcNow) return t.Access;
        var (address, refresh) = Yug.Owner.LoadGmail();
        var fresh = await GoogleAuth.Refresh(Net, Config.GoogleClientId!, Config.GoogleClientSecret!, refresh, token);
        if (fresh.Refresh != refresh) Yug.Owner.SaveGmail(address, fresh.Refresh);
        gmailTokens = fresh;
        return fresh.Access;
    }

    void RefreshMail()
    {
        var box = CurrentMailbox();
        MailSetup.Visibility = ShowIf(box == null);
        MailBody.Visibility = ShowIf(box != null);
        DemoBanner.Visibility = ShowIf(box?.IsDemo == true);
        MailTitle.Text = box?.Name ?? "Email";
        ConnectGmail.IsEnabled = Config.GmailConfigured;
        MailHint.Text = box != null
            ? "Ask “check my email” any time. Reading and summarizing need no approval; sending always asks first."
            : Config.GmailConfigured
                ? "Connect Gmail to get inbox overviews and reply drafts. You sign in on Google's own page; Yug never sees your password. It can read mail and send what you confirm, nothing else."
                : "Gmail isn't set up on this PC yet. Set YUG_GOOGLE_CLIENT_ID and YUG_GOOGLE_CLIENT_SECRET as described in Guide.txt, then restart Yug. Until then, try the demo inbox.";
    }

    void DemoInboxClick(object s, RoutedEventArgs e)
    {
        mailbox = new DemoMailbox();
        RefreshMail();
        PanelNote("");
        _ = MailOverview("", false);
    }

    async void ConnectGmailClick(object s, RoutedEventArgs e)
    {
        if (busy || !unlocked) return;
        if (!Config.GmailConfigured) { PanelNote("Set YUG_GOOGLE_CLIENT_ID and YUG_GOOGLE_CLIENT_SECRET first (see Guide.txt)."); return; }
        var listener = new TcpListener(IPAddress.Loopback, 0);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        cts.CancelAfter(TimeSpan.FromMinutes(5));
        SetBusy(true);
        try
        {
            Yug.Owner.RequireInstall();
            listener.Start();
            var request = GoogleAuth.Start(Config.GoogleClientId!, ((IPEndPoint)listener.LocalEndpoint).Port);
            Process.Start(new ProcessStartInfo(request.Url) { UseShellExecute = true })?.Dispose();
            SetStatus("Waiting for Google sign-in in your browser…", "#0069DD");
            PanelNote("Finish signing in on the Google page in your browser. Google will show what Yug is allowed to do.");
            var code = await GoogleAuth.WaitForCode(listener, request.State, cts.Token);
            SetStatus("Connecting Gmail…", "#0069DD");
            var tokens = await GoogleAuth.Exchange(Net, Config.GoogleClientId!, Config.GoogleClientSecret!, request, code, cts.Token);
            var address = await GmailMailbox.Address(Net, tokens.Access, cts.Token);
            Yug.Owner.SaveGmail(address, tokens.Refresh);
            gmailTokens = tokens;
            calendarOff = false; nextCalendar = 0;
            mailbox = null;
            RefreshMail();
            PanelNote("Gmail connected: " + address);
            await MailOverview("", false);
        }
        catch (OperationCanceledException) { PanelNote(session.IsCancellationRequested ? "" : "Google sign-in timed out. Try again."); }
        catch (Exception err) { PanelNote(err.Message); }
        finally { listener.Stop(); SetBusy(false); if (StatusText.Text.Contains("Google") || StatusText.Text.Contains("Gmail")) SetStatus(null); }
    }

    async Task DisconnectGmail()
    {
        try
        {
            var (_, refresh) = Yug.Owner.LoadGmail();
            await GoogleAuth.Revoke(Net, refresh, CancellationToken.None);
        }
        catch { /* Removing the local token still disconnects; Google access can be removed at myaccount.google.com/permissions. */ }
        Yug.Owner.ForgetGmail();
        gmailTokens = null;
        if (mailbox is GmailMailbox) mailbox = null;
        ClearMail();
    }

    void MailOverviewClick(object s, RoutedEventArgs e) => _ = MailOverview("", false);
    void MailSearchClick(object s, RoutedEventArgs e) => _ = MailOverview(MailQuery.Text.Trim(), false);

    async Task MailOverview(string query, bool speak)
    {
        var box = CurrentMailbox();
        if (box == null)
        {
            RefreshMail();
            PanelNote(Words.Get("mail_setup", lang));
            if (speak) await Say(Words.Get("mail_setup", lang));
            return;
        }
        if (busy) return;
        var token = session.Token;
        SetBusy(true);
        SetStatus(query.Length > 0 ? "Searching email…" : "Checking email…", "#0069DD");
        try
        {
            var found = await box.List(query.Length > 0 ? query : "in:inbox newer_than:14d", 15, token);
            if (token.IsCancellationRequested) return;
            mails.Clear(); mails.AddRange(found);
            MailList.Items.Clear();
            foreach (var m in mails)
                MailList.Items.Add(new ListBoxItem { Content = $"{(m.Unread ? "● " : "   ")}{m.Sender} — {m.Subject}   ·   {m.Date.LocalDateTime:dd MMM, HH:mm}", Tag = m.Id, Padding = new Thickness(8, 6, 8, 6) });
            if (mails.Count == 0)
            {
                OverviewBox.Visibility = Visibility.Visible;
                OverviewText.Text = Words.Get("mail_empty", lang);
                if (speak) await Say(Words.Get("mail_empty", lang));
                return;
            }
            Overview overview;
            if (AiAllowed && Ai is OpenAi ai)
            {
                SetStatus("Summarizing…", "#8264E7");
                overview = await ai.Overview(mails, lang, token);
            }
            else overview = Inbox.Rules(mails, lang);
            if (token.IsCancellationRequested) return;
            OverviewBox.Visibility = Visibility.Visible;
            OverviewText.Text = Inbox.Render(overview, mails, lang) +
                (AiAllowed ? "" : "\n\nTip: allow OpenAI in Settings for fuller summaries and better drafts.");
            SetStatus(null);
            if (speak) await Say(Words.Get("mail_overview", lang) + " " + overview.Summary);
        }
        catch (Exception err) when (!token.IsCancellationRequested) { PanelNote(err.Message); }
        finally { SetBusy(false); if (StatusText.Text is "Checking email…" or "Searching email…" or "Summarizing…") SetStatus(null); }
    }

    async void MailSelected(object s, SelectionChangedEventArgs e)
    {
        if (MailList.SelectedItem is not ListBoxItem { Tag: string id } || CurrentMailbox() is not IMailbox box) return;
        try
        {
            SetStatus("Opening message…", "#0069DD");
            reading = await box.Get(id, session.Token);
            ReadHeader.Text = $"{reading.From}\n{reading.Subject}\n{reading.Date.LocalDateTime:dddd dd MMM yyyy, HH:mm}";
            ReadBody.Text = reading.Body.Length > 0 ? reading.Body : reading.Snippet;
            MailRead.Visibility = Visibility.Visible;
            DraftPanel.Visibility = SendPanel.Visibility = Visibility.Collapsed;
            ReplyInstruction.Text = "";
        }
        catch (Exception err) { PanelNote(err.Message); }
        finally { SetStatus(null); }
    }

    async void DraftReplyClick(object s, RoutedEventArgs e)
    {
        if (reading is not Mail m || busy) return;
        var l = DraftLangChoice.SelectedIndex switch { 1 => Lang.En, 2 => Lang.Hi, 3 => Lang.Gu, _ => Langs.Detect(m.Subject + " " + (m.Body.Length > 0 ? m.Body : m.Snippet)) };
        string tone = (ToneChoice.SelectedItem as ComboBoxItem)?.Content as string ?? "Professional";
        var token = session.Token;
        SetBusy(true);
        try
        {
            Draft d;
            if (AiAllowed && Ai is OpenAi ai)
            {
                SetStatus("Preparing a draft…", "#8264E7");
                d = await ai.DraftReply(m, ReplyInstruction.Text.Trim(), tone, l, token, Known(ReplyInstruction.Text + " " + m.Sender + " " + m.Subject));
                DraftSource.Text = $"Drafted by OpenAI in {Langs.English(l)}. Check every fact and fill any [placeholders] before sending.";
            }
            else
            {
                d = Inbox.TemplateReply(m, l);
                DraftSource.Text = $"Simple {Langs.English(l)} template (OpenAI isn't allowed). Edit it before sending.";
            }
            if (token.IsCancellationRequested) return;
            ShowDraft(d);
        }
        catch (Exception err) when (!token.IsCancellationRequested) { PanelNote(err.Message); }
        finally { SetBusy(false); SetStatus(null); }
    }

    // "Reply to Rahul saying 5 pm works": finds the message, drafts the answer and shows the
    // send review. Only Windows Hello sends it.
    async Task DraftByCommand(string request)
    {
        if (busy) return;
        var token = session.Token;
        SetBusy(true);
        SetStatus("Preparing a draft…", "#8264E7");
        try
        {
            Draft reply;
            if (MailDesk.IsNew(request))
            {
                reply = await Desk().Write(request, token);
                if (token.IsCancellationRequested) return;
                reading = null;
                MailRead.Visibility = Visibility.Collapsed;
            }
            else
            {
                (var mail, reply) = await Desk().Reply(request, token);
                if (token.IsCancellationRequested) return;
                reading = mail;
                ReadHeader.Text = $"{mail.From}\n{mail.Subject}\n{mail.Date.LocalDateTime:dddd dd MMM yyyy, HH:mm}";
                ReadBody.Text = mail.Body.Length > 0 ? mail.Body : mail.Snippet;
                MailRead.Visibility = Visibility.Visible;
            }
            DraftSource.Text = AiAllowed ? "Drafted by OpenAI from your request. Check every fact before sending." : "Drafted from your words (OpenAI isn't allowed). Edit it before sending.";
            ShowDraft(reply);
            ReviewSendClick(this, new RoutedEventArgs());
            await Say(Words.Get("mail_ready", lang));
        }
        catch (Exception err) when (!token.IsCancellationRequested) { PanelNote(err.Message + (MailDesk.IsNew(request) ? "" : " " + Words.Get("mail_draft_hint", lang))); }
        finally { SetBusy(false); if (StatusText.Text == "Preparing a draft…") SetStatus(null); }
    }

    void ShowDraft(Draft d)
    {
        draftMeta = d;
        DraftTo.Text = d.To; DraftSubject.Text = d.Subject; DraftBody.Text = d.Body;
        DraftPanel.Visibility = Visibility.Visible;
        SendPanel.Visibility = Visibility.Collapsed;
        DraftBody.Focus();
    }

    void DiscardDraftClick(object s, RoutedEventArgs e)
    {
        outbox.Discard();
        DraftPanel.Visibility = SendPanel.Visibility = Visibility.Collapsed;
        PanelNote("Draft discarded. Nothing was sent.");
    }

    void ReviewSendClick(object s, RoutedEventArgs e)
    {
        if (CurrentMailbox() is not IMailbox box) return;
        try
        {
            var d = outbox.Prepare(new Draft(DraftTo.Text.Trim(), DraftSubject.Text.Trim(), DraftBody.Text, draftMeta.ThreadId, draftMeta.InReplyTo));
            SendPreview.Text = $"From: {box.Name}\nTo: {string.Join(", ", Outbox.Recipients(d.To))}\nSubject: {d.Subject}\n\n{d.Body}";
            SendNote.Text = box.IsDemo
                ? "Demo mode: nothing will be sent anywhere. This shows the confirmation step."
                : "This is exactly what will be sent from your Gmail account. Confirm with Windows Hello to send.";
            SendButton.Content = box.IsDemo ? "Simulate sending" : "Send with Windows Hello";
            DraftPanel.Visibility = Visibility.Collapsed;
            SendPanel.Visibility = Visibility.Visible;
            PanelNote("");
        }
        catch (ArgumentException err) { PanelNote(err.Message); }
    }

    void BackToDraftClick(object s, RoutedEventArgs e)
    {
        outbox.Discard();
        SendPanel.Visibility = Visibility.Collapsed;
        DraftPanel.Visibility = Visibility.Visible;
    }

    async void SendMailClick(object s, RoutedEventArgs e)
    {
        if (busy || CurrentMailbox() is not IMailbox box) return;
        var token = session.Token;
        SetBusy(true);
        try
        {
            SetStatus("Sending…", "#0069DD");
            var id = await outbox.Send(box, d => box.IsDemo ? Task.FromResult(true) : Yug.Owner.Verify(this, "Send email to " + d.To), token);
            SetStatus(null);
            if (id != null && !box.IsDemo) AddDone($"Sent “{DraftSubject.Text.Trim()}” to {DraftTo.Text.Trim()}");
            if (id == null) { PanelNote("Not sent. Verification was cancelled or the draft changed."); return; }
            SendPanel.Visibility = MailRead.Visibility = Visibility.Collapsed;
            PanelNote(box.IsDemo ? "Demo mode: nothing was sent. With Gmail connected, this would have gone out after Windows Hello."
                                 : $"Sent. Gmail confirmed the message (id {id}).");
            await Say(Words.Get("done", lang));
        }
        catch (Exception err) when (!token.IsCancellationRequested) { SetStatus(null); PanelNote("Not sent: " + err.Message); }
        finally { SetBusy(false); }
    }

    // Prefills a draft (for example meeting minutes); sending still needs the confirmation step.
    void ComposeDraft(string subject, string body)
    {
        ShowTab(Tab.Mail);
        if (CurrentMailbox() == null) { PanelNote(Words.Get("mail_setup", lang)); return; }
        reading = null;
        MailRead.Visibility = Visibility.Collapsed;
        DraftSource.Text = "Add recipients and check the minutes before sending.";
        ShowDraft(new Draft("", subject, body));
        DraftTo.Focus();
    }

    void ClearMail()
    {
        mails.Clear();
        MailList.Items.Clear();
        OverviewText.Text = ""; OverviewBox.Visibility = Visibility.Collapsed;
        reading = null;
        outbox.Discard();
        DraftTo.Text = DraftSubject.Text = DraftBody.Text = ReadBody.Text = MailQuery.Text = "";
        MailRead.Visibility = DraftPanel.Visibility = SendPanel.Visibility = Visibility.Collapsed;
    }
}
