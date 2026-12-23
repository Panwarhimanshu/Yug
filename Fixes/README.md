# Yug 1.2

A personal assistant for Windows 11 x64 that you can type or talk to in English,
Hindi or Gujarati. It runs PC actions after you review them, gives inbox overviews
and reply drafts (Gmail or a labeled demo inbox), and records meetings into
transcripts, minutes and evidence-based action items. It is a per-user WPF app
with a self-installing first run. See Guide.txt for setup, permissions and limits.

## Build, check and run

Install a current .NET 10 SDK (the original build used 10.0.405). From this folder:

    dotnet run --project Checks -c Release        # automated checks, no network
    dotnet publish App -c Release -o publish      # single-file publish/Yug.exe

Run publish/Yug.exe as a standard user and choose Verify and install (Windows
Hello). Open Yug from the desktop shortcut. Without any configuration you get PC
actions, Hindi/Gujarati/English text commands, the demo inbox, meeting recording
and rule-based minutes.

## Configuration

Optional services are configured without putting credentials in the source.
See config.example.env.

| Feature | Needs | Where |
|---|---|---|
| Chat answers, smart inbox summaries, AI drafts, AI minutes | OpenAI API key (billed) + the OpenAI permission box | Settings in Yug, or OPENAI_API_KEY |
| Hindi, Gujarati and English speech input | Nothing: free offline models in `publish/voice` | Built in |
| Meeting transcription | OpenAI, as above | Same |
| Spoken Hindi and Gujarati replies | Nothing: free offline voice | Built in |
| Gmail | Google OAuth desktop client, Gmail API enabled | YUG_GOOGLE_CLIENT_ID, YUG_GOOGLE_CLIENT_SECRET |
| "Hey Yug", "Yug, check my email" and voice ID | One voice enrollment, no account | Settings › Voice in Yug |

## Real versus demo

- Real: PC actions, Gmail read and send (after OAuth), OpenAI chat, summaries,
  drafts, minutes, transcription and voice, Windows voices, meeting recording.
- Demo: the "Try the demo inbox" mailbox. Its messages are samples marked
  "(sample)", and its Send only shows the confirmation step; nothing is sent.
- Without OpenAI, summaries, drafts and minutes come from simple rules and are
  labeled "Rules (no AI)".

## Code

- Core: planner and gate; Lang (detection and switching), Phrases (Hindi,
  Gujarati and Hinglish commands), Talk and Words (localized questions and
  lines), Intent (routing), Mail (mailbox interface, demo, rule overview,
  Outbox confirmation, MIME), Gmail (OAuth with PKCE and REST), Meeting (rule
  minutes, transcript verification, WAV splitting), Brain (OpenAI provider
  behind ILanguageModel, ISpeechToText and ITextToSpeech).
- App: WPF window and tabs. AssistantMode (conversation, status, routing),
  MailMode, MeetingMode, SettingsMode, VoiceMode (wake word), Voice (mic,
  recognizer, utterance capture, speech output), SpeakerId (voice check), Offline (free sherpa-onnx models),
  Owner (install, Windows Hello, DPAPI storage), Prefs (preferences, env config).
- Phone: installable web app for iPhone, Android, Mac and Windows with passkey approvals over Tailscale and encrypted Web Push notifications (`Push.cs`, no third-party service or fee).
- Relay: optional online phone link for Vercel, or any Node server (`node server.js`). `Setup.ps1` puts it on your account. After changing `Phone/Mobile.html`, copy it to `Relay/app` and deploy again.
- Checks: 264 automated checks with mock Gmail and OpenAI APIs.

## Manual Windows checks

- Install, unlock with Hello, and run a Hindi command ("कैलकुलेटर खोलो"), a
  Gujarati one ("ડાઉનલોડ ફોલ્ડર ખોલો") and a Hinglish one ("notepad kholo").
  Cancel once, then approve.
- Say or type "ગુજરાતીમાં વાત કરો" and check replies switch to Gujarati.
- Demo inbox: overview, open a message, draft a reply in each language, review,
  then Simulate sending. Confirm nothing leaves the PC.
- Gmail with a test Google account: connect, overview, search "from:...", draft,
  cancel Hello (nothing sent), then send and check Sent mail. Disconnect, and
  confirm access is gone at myaccount.google.com/permissions.
- Meetings: try Start without consent (blocked), record a short meeting, lock
  Yug while recording (banner stays, Stop works), check transcript and minutes,
  edit and save, export, email the minutes through the review step, delete.
- With voice control and OpenAI on, say "Yug, can you check my email?", "युग, आप
  मेरा ईमेल चेक कर सकते हैं?" and "યુગ, તું મારો ઈમેલ ચેક કરી શકે છે?". Say "You can
  check it later" (ignored) and have someone else call Yug (ignored).
- With OpenAI allowed: Speak in Hindi and Gujarati; test Stop and Esc while Yug
  is speaking; test the online voice for Gujarati.
- The earlier checks still apply: owner ACL, Hello denial, PowerShell review,
  phone pairing and revocation.
