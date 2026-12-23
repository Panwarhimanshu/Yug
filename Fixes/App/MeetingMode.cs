using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.Wave;

namespace Yug;

// Meetings: record with consent (or import audio, or paste a transcript), transcribe,
// and produce editable minutes with evidence-based action items. Everything stays in
// the owner-only folder until the user exports or emails it.
public partial class MainWindow
{
    WaveInEvent? recorder;
    WaveFileWriter? recordFile;
    TaskCompletionSource? recordStopped;
    DateTime recordStart;
    bool earsWerePaused;
    string? openMeeting;
    readonly DispatcherTimer recordTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly CancellationTokenSource meetingWork = new();   // not tied to locking: processing continues

    void RefreshMeetings()
    {
        MeetingHint.Text = AiAllowed
            ? "After you stop, Yug transcribes the audio with OpenAI and writes minutes. You can edit everything."
            : "Recording works offline. To transcribe, add an OpenAI key and allow OpenAI in Settings. Without it you can paste a transcript and get rule-based minutes.";
        RecordButton.Content = recorder != null ? "Stop recording" : "Start recording";
        MeetingList.Items.Clear();
        if (!Directory.Exists(Yug.Owner.Root)) return;
        foreach (var dir in Directory.GetDirectories(Yug.Owner.Meetings).OrderByDescending(d => d))
        {
            var name = Path.GetFileName(dir);
            var when = DateTime.TryParseExact(name, "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.None, out var t) ? t.ToString("dd MMM yyyy, HH:mm") : name;
            var minutes = Path.Combine(dir, "minutes.md");
            string summary = File.Exists(minutes) ? File.ReadLines(minutes).SkipWhile(l => l != "## Summary").Skip(1).FirstOrDefault() ?? "" : "No minutes yet";
            MeetingList.Items.Add(new ListBoxItem { Content = $"{when} — {(summary.Length > 70 ? summary[..70] + "…" : summary)}", Tag = dir, Padding = new Thickness(8, 6, 8, 6) });
        }
    }

    string NewMeetingFolder()
    {
        var dir = Path.Combine(Yug.Owner.Meetings, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    async void RecordClick(object s, RoutedEventArgs e)
    {
        if (recorder != null) { await StopRecording(); return; }
        if (Consent.IsChecked != true) { PanelNote("Tick the consent box first: everyone in the meeting must know it is being recorded and agree."); return; }
        try
        {
            var dir = NewMeetingFolder();
            var format = new WaveFormat(Yug.Mic.Rate, 16, 1);
            if (WaveInEvent.DeviceCount == 0) throw new InvalidOperationException("No microphone found. Allow microphone access for desktop apps in Windows Settings.");
            recordFile = new WaveFileWriter(Path.Combine(dir, "audio.wav"), format);
            recorder = new WaveInEvent { WaveFormat = format, BufferMilliseconds = 100 };
            var file = recordFile;
            recorder.DataAvailable += (_, a) => { lock (file) file.Write(a.Buffer, 0, a.BytesRecorded); };
            recordStopped = new TaskCompletionSource();
            var stopped = recordStopped;
            recorder.RecordingStopped += (_, a) =>
            {
                lock (file) file.Dispose();
                stopped.TrySetResult();
                if (a.Exception != null) Dispatcher.BeginInvoke(() => PanelNote("Recording stopped: " + a.Exception.Message));
            };
            recorder.StartRecording();
            openMeeting = dir;
            recordStart = DateTime.Now;
            // The wake word must not trigger during a meeting.
            if (ears != null) { earsWerePaused = ears.Paused; ears.Paused = true; }
            Consent.IsChecked = false;
            recordTimer.Tick -= RecordTick; recordTimer.Tick += RecordTick; recordTimer.Start();
            RecordTick(null, EventArgs.Empty);
            RecordingBanner.Visibility = Visibility.Visible;
            Title = "● Recording — Yug";
            if (tray != null) tray.Text = "Yug • recording a meeting";
            RefreshMeetings();
            PanelNote("");
        }
        catch (Exception err)
        {
            recorder?.Dispose(); recorder = null; recordFile?.Dispose(); recordFile = null;
            PanelNote(err.Message);
        }
    }

    void RecordTick(object? s, EventArgs e) =>
        RecordingText.Text = $"Recording {(DateTime.Now - recordStart):hh\\:mm\\:ss} — make sure everyone has agreed";

    void StopRecordingClick(object s, RoutedEventArgs e) => _ = StopRecording();

    async Task StopRecording()
    {
        if (recorder is not WaveInEvent r) return;
        recorder = null;
        r.StopRecording();
        if (recordStopped != null) await recordStopped.Task;
        r.Dispose();
        recordFile = null;
        recordTimer.Stop();
        RecordingBanner.Visibility = Visibility.Collapsed;
        Title = "Yug";
        if (ears != null) ears.Paused = earsWerePaused;
        if (tray != null) tray.Text = "Yug • say “Hey Yug”";
        if (unlocked) { ShowTab(Tab.Meet); await Say(Words.Get("recording_off", lang)); }
        if (openMeeting is string dir) await Transcribe(dir, Path.Combine(dir, "audio.wav"));
    }

    async void ImportAudioClick(object s, RoutedEventArgs e)
    {
        var pick = new OpenFileDialog { Title = "Choose meeting audio", Filter = "Audio files|*.wav;*.mp3;*.m4a;*.mp4;*.webm;*.ogg;*.flac;*.mpeg;*.mpga|All files|*.*" };
        if (pick.ShowDialog(this) != true) return;
        try
        {
            var dir = NewMeetingFolder();
            var copy = Path.Combine(dir, "audio" + Path.GetExtension(pick.FileName).ToLowerInvariant());
            File.Copy(pick.FileName, copy);
            openMeeting = dir;
            RefreshMeetings();
            await Transcribe(dir, copy);
        }
        catch (Exception err) { PanelNote(err.Message); }
    }

    void PasteTranscriptClick(object s, RoutedEventArgs e)
    {
        try
        {
            openMeeting = NewMeetingFolder();
            ShowMeeting(openMeeting);
            MeetingStatus.Text = "Paste or type the transcript, then choose Write minutes.";
            MeetingTranscript.Focus();
            RefreshMeetings();
        }
        catch (Exception err) { PanelNote(err.Message); }
    }

    // Transcribes in parts small enough for upload, then writes minutes. Keeps going if Yug locks.
    async Task Transcribe(string dir, string audio)
    {
        ShowMeeting(dir);
        if (!AiAllowed || Ai is not OpenAi ai)
        {
            MeetingStatus.Text = "Audio saved on this PC. Transcription needs OpenAI: add a key and allow OpenAI in Settings, then import this audio again. You can also paste a transcript and choose Write minutes.";
            return;
        }
        var token = meetingWork.Token;
        try
        {
            var bytes = await File.ReadAllBytesAsync(audio, token);
            var parts = audio.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ? Wav.Split(bytes, 600) : [bytes];
            var text = new System.Text.StringBuilder();
            for (int i = 0; i < parts.Count; i++)
            {
                MeetingStatus.Text = parts.Count > 1 ? $"Transcribing part {i + 1} of {parts.Count}…" : "Transcribing…";
                SetStatus("Transcribing…", "#8264E7");
                text.AppendLine(await ai.Transcribe(parts[i], parts.Count > 1 || audio.EndsWith(".wav") ? $"part{i + 1}.wav" : Path.GetFileName(audio), token));
                await File.WriteAllTextAsync(Path.Combine(dir, "transcript.txt"), text.ToString(), token);
            }
            var transcript = text.ToString().Trim();
            if (openMeeting == dir) MeetingTranscript.Text = transcript;
            if (transcript.Length == 0) { MeetingStatus.Text = "No speech was found in the audio."; return; }
            MeetingStatus.Text = "Writing minutes and action items…";
            SetStatus("Writing minutes…", "#8264E7");
            var minutes = await ai.Minutes(transcript, token);
            var rendered = Meetings.Render(minutes, StartOf(dir));
            await File.WriteAllTextAsync(Path.Combine(dir, "minutes.md"), rendered, token);
            if (openMeeting == dir) MeetingMinutes.Text = rendered;
            _ = phone?.Portal.Alert(new Alert("Meeting minutes are ready", $"Meeting of {StartOf(dir):d MMM, h:mm tt}. Read them in Yug on the PC."));
            MeetingStatus.Text = $"Done. Language (estimated): {Langs.English(minutes.Language)}. Review the transcript and minutes; edit anything that's wrong.";
        }
        catch (Exception err) when (!token.IsCancellationRequested)
        {
            MeetingStatus.Text = "Stopped: " + err.Message + " The audio and any transcript so far are saved.";
        }
        finally { SetStatus(null); if (unlocked && tab == Tab.Meet) RefreshMeetings(); }
    }

    static DateTime StartOf(string dir) =>
        DateTime.TryParseExact(Path.GetFileName(dir), "yyyyMMdd-HHmmss", null, System.Globalization.DateTimeStyles.None, out var t) ? t : DateTime.Now;

    void ShowMeeting(string dir)
    {
        openMeeting = dir;
        MeetingReview.Visibility = Visibility.Visible;
        DeleteConfirm.Visibility = Visibility.Collapsed;
        var transcript = Path.Combine(dir, "transcript.txt");
        var minutes = Path.Combine(dir, "minutes.md");
        MeetingTranscript.Text = File.Exists(transcript) ? File.ReadAllText(transcript) : "";
        MeetingMinutes.Text = File.Exists(minutes) ? File.ReadAllText(minutes) : "";
        MeetingStatus.Text = "";
        TranscriptLabel.Text = $"Transcript — {StartOf(dir):dd MMM yyyy, HH:mm} — edit to fix mistakes";
    }

    void MeetingSelected(object s, SelectionChangedEventArgs e)
    {
        if (MeetingList.SelectedItem is ListBoxItem { Tag: string dir } && Directory.Exists(dir)) ShowMeeting(dir);
    }

    async void MinutesClick(object s, RoutedEventArgs e)
    {
        if (openMeeting is not string dir) return;
        var transcript = MeetingTranscript.Text.Trim();
        if (transcript.Length == 0) { MeetingStatus.Text = "Add a transcript first."; return; }
        try
        {
            Minutes minutes;
            if (AiAllowed && Ai is OpenAi ai)
            {
                MeetingStatus.Text = "Writing minutes and action items…";
                SetStatus("Writing minutes…", "#8264E7");
                minutes = await ai.Minutes(transcript, meetingWork.Token);
            }
            else minutes = Meetings.Rules(transcript);
            MeetingMinutes.Text = Meetings.Render(minutes, StartOf(dir));
            await File.WriteAllTextAsync(Path.Combine(dir, "transcript.txt"), transcript);
            await File.WriteAllTextAsync(Path.Combine(dir, "minutes.md"), MeetingMinutes.Text);
            MeetingStatus.Text = AiAllowed ? "Minutes written and checked against the transcript. Review before sharing."
                                           : "Rule-based minutes (OpenAI not allowed). They catch clear phrases only; review and edit them.";
            RefreshMeetings();
        }
        catch (Exception err) { MeetingStatus.Text = "Stopped: " + err.Message; }
        finally { SetStatus(null); }
    }

    void SaveMeetingClick(object s, RoutedEventArgs e)
    {
        if (openMeeting is not string dir) return;
        File.WriteAllText(Path.Combine(dir, "transcript.txt"), MeetingTranscript.Text);
        File.WriteAllText(Path.Combine(dir, "minutes.md"), MeetingMinutes.Text);
        MeetingStatus.Text = "Saved on this PC.";
        RefreshMeetings();
    }

    void ExportMeetingClick(object s, RoutedEventArgs e)
    {
        if (openMeeting is not string dir) return;
        var save = new SaveFileDialog { Title = "Export minutes", FileName = $"Minutes {StartOf(dir):yyyy-MM-dd HHmm}.md", Filter = "Markdown|*.md|Text|*.txt" };
        if (save.ShowDialog(this) != true) return;
        File.WriteAllText(save.FileName, MeetingMinutes.Text + "\n\n## Transcript\n\n" + MeetingTranscript.Text);
        MeetingStatus.Text = "Exported to " + save.FileName;
    }

    void EmailMinutesClick(object s, RoutedEventArgs e)
    {
        if (openMeeting is not string dir || MeetingMinutes.Text.Trim().Length == 0) { MeetingStatus.Text = "Write the minutes first."; return; }
        ComposeDraft($"Minutes of meeting — {StartOf(dir):dd MMM yyyy}", MeetingMinutes.Text);
    }

    void DeleteMeetingClick(object s, RoutedEventArgs e) { if (openMeeting != null) DeleteConfirm.Visibility = Visibility.Visible; }
    void CancelDeleteClick(object s, RoutedEventArgs e) { DeleteConfirm.Visibility = Visibility.Collapsed; DataConfirm.Visibility = Visibility.Collapsed; }

    void ConfirmDeleteMeetingClick(object s, RoutedEventArgs e)
    {
        if (openMeeting is not string dir) return;
        if (recorder != null && dir == openMeeting && RecordingBanner.IsVisible) { MeetingStatus.Text = "Stop the recording first."; return; }
        try
        {
            Directory.Delete(dir, true);
            openMeeting = null;
            MeetingReview.Visibility = DeleteConfirm.Visibility = Visibility.Collapsed;
            MeetingStatus.Text = "Meeting deleted from this PC.";
            RefreshMeetings();
        }
        catch (Exception err) { MeetingStatus.Text = err.Message; }
    }

    void ClearMeetingView()
    {
        MeetingTranscript.Text = MeetingMinutes.Text = "";
        MeetingReview.Visibility = Visibility.Collapsed;
        if (recorder == null) openMeeting = null;
    }
}
