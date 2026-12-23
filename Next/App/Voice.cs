using System.Collections.Concurrent;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using NAudio.Wave;

namespace Yug;
internal static class Voice
{
    internal static RecognizerInfo Recognizer()
    {
        var installed=SpeechRecognitionEngine.InstalledRecognizers();
        if(installed.Count==0) throw new InvalidOperationException("No Windows speech recognizer is installed.");
        return installed.FirstOrDefault(i=>i.Culture.Name==System.Globalization.CultureInfo.CurrentUICulture.Name)
                ?? installed.FirstOrDefault(i=>i.Culture.TwoLetterISOLanguageName=="en") ?? installed.First();
    }
    public static async Task<string> Listen(CancellationToken token)
    {
        using var engine=new SpeechRecognitionEngine(Recognizer());
        var done=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.LoadGrammar(new DictationGrammar());
        engine.SetInputToDefaultAudioDevice();
        engine.InitialSilenceTimeout=TimeSpan.FromSeconds(7);
        engine.RecognizeCompleted+=(_,e)=>{
            if(e.Cancelled) done.TrySetCanceled();
            else if(e.Error!=null) done.TrySetException(e.Error);
            else done.TrySetResult(e.Result?.Text??"");
        };
        engine.RecognizeAsync(RecognizeMode.Single);
        try {return await done.Task.WaitAsync(TimeSpan.FromSeconds(25),token);}
        finally {if(!done.Task.IsCompleted) engine.RecognizeAsyncCancel();}
    }
    // English words in a recorded phrase, on this PC. Used when OpenAI isn't allowed.
    public static string Dictate(short[] pcm)
    {
        using var engine=new SpeechRecognitionEngine(Recognizer());
        engine.LoadGrammar(new DictationGrammar());
        engine.SetInputToWaveStream(new MemoryStream(Wav.FromPcm([..pcm,..new short[Mic.Rate]])));
        return engine.Recognize()?.Text??"";
    }
    // "Yug" on its own or after a greeting, then any speech in any language. The "you" phrases
    // compete with it, because that is what most sentences that sound like "Yug" really are.
    public static Grammar CallGrammar(System.Globalization.CultureInfo culture)
    {
        string[] greetings=["","hey ","hi ","hello ","okay "];
        string[] names=["<token sapi:pron='J UH G'>yug</token>","<token sapi:pron='J U G'>yug</token>"];
        var calls=greetings.SelectMany(g=>names.Append("you").Select(n=>g+n)).Concat(["your","the youth","use"]);
        var xml="<grammar version='1.0' xml:lang='"+culture.Name+"' root='call' xmlns='http://www.w3.org/2001/06/grammar'"+
            " xmlns:sapi='http://schemas.microsoft.com/Speech/2002/06/SRGSExtensions' sapi:alphabet='x-microsoft-ups'>"+
            "<rule id='call' scope='public'><one-of>"+string.Concat(calls.Select(c=>"<item>"+c+"</item>"))+
            "</one-of><item repeat='0-1'><one-of><item><ruleref special='GARBAGE'/></item>"+string.Concat(new[]{"open","open up","open please","wake up"}.Select(o=>"<item>"+o+"</item>"))+"</one-of></item></rule></grammar>";
        using var reader=System.Xml.XmlReader.Create(new StringReader(xml));
        return new Grammar(new System.Speech.Recognition.SrgsGrammar.SrgsDocument(reader)){Name="wake"};
    }
}

// 16 kHz mono 16-bit microphone capture, the format both engines expect.
internal sealed class Mic : IDisposable
{
    public const int Rate=16000;
    readonly WaveInEvent wave=new(){WaveFormat=new WaveFormat(Rate,16,1),BufferMilliseconds=32,NumberOfBuffers=4};
    public event Action<short[]>? Samples;
    public event Action<byte[]>? Bytes;
    public bool Failed {get;private set;}   // Windows stopped the recording: the device went away or the PC slept
    public Mic()
    {
        wave.RecordingStopped+=(_,e)=>{ if(e.Exception!=null) Failed=true; };
        if(WaveInEvent.DeviceCount==0) throw new InvalidOperationException("No microphone found. Connect one and allow microphone access for desktop apps in Settings → Privacy & security → Microphone.");
        wave.DataAvailable+=(_,e)=>{
            var bytes=e.Buffer.AsSpan(0,e.BytesRecorded).ToArray();
            Bytes?.Invoke(bytes);
            var pcm=new short[bytes.Length/2];
            Buffer.BlockCopy(bytes,0,pcm,0,pcm.Length*2);
            Samples?.Invoke(pcm);
        };
    }
    public void Start()=>wave.StartRecording();
    public void Dispose(){ try{wave.StopRecording();}catch{} wave.Dispose(); }
}

// A stream the recognizer can read from while the microphone keeps writing.
internal sealed class PcmPipe : Stream
{
    readonly BlockingCollection<byte[]> queue=new();
    byte[] current=[]; int offset;
    public void Write(byte[] data){ if(!queue.IsAddingCompleted) queue.Add(data); }
    // SAPI treats a short read as the end of the stream, so wait until the request is filled.
    public override int Read(byte[] buffer,int start,int count)
    {
        int filled=0;
        while(filled<count)
        {
            if(offset>=current.Length)
            {
                try { current=queue.Take(); offset=0; }
                catch(InvalidOperationException) { break; }
            }
            int n=Math.Min(count-filled,current.Length-offset);
            Array.Copy(current,offset,buffer,start+filled,n);
            offset+=n; filled+=n;
        }
        position+=filled;
        return filled;
    }
    protected override void Dispose(bool disposing){ queue.CompleteAdding(); base.Dispose(disposing); }
    public override bool CanRead=>true; public override bool CanSeek=>false; public override bool CanWrite=>false;
    // System.Speech asks for these; a live stream has no length and only moves forward.
    long position;
    public override long Length=>-1;
    public override long Position{get=>position;set{}}
    public override void Flush(){}
    public override long Seek(long o,SeekOrigin s)=>position;
    public override void SetLength(long v)=>throw new NotSupportedException();
    public override void Write(byte[] b,int o,int c)=>throw new NotSupportedException();
}

internal enum Heard { Wake, Transcribe, Dictate, Command, Yes, No }
internal enum Expect { Wake, Command, Answer }

// Always-on listener. It only reacts to the wake phrase until Yug asks for a
// command or an answer, and it reports whether the voice matched the owner.
internal sealed class Listener : IDisposable
{
    readonly Mic mic=new();
    readonly PcmPipe pipe=new();
    readonly SpeechRecognitionEngine engine;
    readonly SpeakerId speaker;
    readonly Grammar wake, answer, dictation;
    readonly short[] ring=new short[Mic.Rate*20];
    long written;
    long ignoreUntil;
    long lastAudio=Environment.TickCount64, lastSound=Environment.TickCount64;
    volatile bool ended;
    // False when the microphone or the recognizer has stopped, or the microphone sends only digital
    // silence, as after sleep or when a headset is switched off. The window then starts a new listener.
    public bool Alive=>!ended && !mic.Failed && Environment.TickCount64-Interlocked.Read(ref lastAudio)<4000 && Environment.TickCount64-Interlocked.Read(ref lastSound)<180000;
    public bool Paused {get;set;}  // from the tray menu
    public bool Deaf {get;set;}    // while Windows is locked
    public Func<bool> Transcripts {get;init;}=()=>false;  // can phrases be transcribed in all three languages?
    public event Action<Heard,string,bool,short[]>? Recognized;
    public event Action<short[]>? Samples;

    public Listener(SpeakerId speaker)
    {
        this.speaker=speaker;
        var recognizer=Voice.Recognizer();
        engine=new SpeechRecognitionEngine(recognizer);
        wake=Voice.CallGrammar(recognizer.Culture);
        answer=new Grammar(new GrammarBuilder(new Choices([..Talk.Yes,..Talk.No]))){Name="answer",Enabled=false};
        dictation=new DictationGrammar(){Name="command",Enabled=false};
        engine.LoadGrammar(wake); engine.LoadGrammar(answer); engine.LoadGrammar(dictation);
        engine.EndSilenceTimeout=TimeSpan.FromMilliseconds(600);
        engine.SetInputToAudioStream(pipe,new SpeechAudioFormatInfo(Mic.Rate,AudioBitsPerSample.Sixteen,AudioChannel.Mono));
        engine.SpeechRecognized+=OnRecognized;
        engine.RecognizeCompleted+=(_,_)=>ended=true;   // it should never finish by itself
        mic.Bytes+=pipe.Write;
        mic.Samples+=Keep;
    }
    public void Start(){ mic.Start(); engine.RecognizeAsync(RecognizeMode.Multiple); }

    public void Listen(Expect what)
    {
        wake.Enabled=what==Expect.Wake;
        dictation.Enabled=what==Expect.Command;
        answer.Enabled=what==Expect.Answer;
    }
    // Ignore what the microphone hears while Yug itself is talking.
    public void Mute(TimeSpan span)=>Interlocked.Exchange(ref ignoreUntil,Environment.TickCount64+(long)span.TotalMilliseconds);

    void Keep(short[] pcm)
    {
        Interlocked.Exchange(ref lastAudio,Environment.TickCount64);
        if(Array.Exists(pcm,s=>s!=0)) Interlocked.Exchange(ref lastSound,Environment.TickCount64);
        Samples?.Invoke(pcm);
        lock(ring)
        {
            foreach(var s in pcm) ring[written++%ring.Length]=s;
        }
    }
    short[] Tail(int count)
    {
        lock(ring)
        {
            count=(int)Math.Min(Math.Min(count,ring.Length),written);
            var result=new short[count];
            for(int i=0;i<count;i++) result[i]=ring[(written-count+i)%ring.Length];
            return result;
        }
    }

    void OnRecognized(object? s,SpeechRecognizedEventArgs e)
    {
        if(Paused || Deaf || Environment.TickCount64<Interlocked.Read(ref ignoreUntil)) return;
        var kind=e.Result.Grammar.Name switch{"command"=>Heard.Command,"answer"=>Talk.Hear(e.Result.Text)==Answer.No?Heard.No:Heard.Yes,_=>Heard.Wake};
        if(kind==Heard.Wake)
        {
            var call=Talk.Triage(e.Result.Text,Transcripts());
            if(call==Call.Ignore) return;
            kind=call switch{Call.Transcribe=>Heard.Transcribe,Call.Dictate=>Heard.Dictate,_=>Heard.Wake};
        }
        if(kind!=Heard.Command && e.Result.Confidence<0.5f) return;
        // The phrase just ended; score it with a little context around it.
        int span=(int)((e.Result.Audio?.Duration.TotalSeconds??1.5)*Mic.Rate)+Mic.Rate*8/10;
        var said=Tail(span);
        Recognized?.Invoke(kind,e.Result.Text,IsOwner(said),said);
    }
    // Compares speech that just ended with the enrolled voice, whatever the language.
    public bool IsOwner(short[] pcm)
    {
        try {return speaker.IsOwner(pcm.Length<speaker.MinSamples?Tail(speaker.MinSamples):pcm);}
        catch {return false;}
    }

    public void Dispose()
    {
        // The recognizer may be waiting for sound that will never come, so end the stream first. Stopping
        // it, or a microphone that went away, can take a while and must not freeze the window.
        Recognized=null; Samples=null;
        pipe.Dispose();
        Task.Run(()=>{
            try{mic.Dispose();}catch{}
            try{engine.RecognizeAsyncCancel();}catch{}
            try{engine.Dispose();}catch{}
            speaker.Dispose();
        });
    }
}

// Records one spoken request: waits for speech, then stops after a pause.
internal static class Utterance
{
    public static async Task<short[]> Record(Action<Action<short[]>> subscribe,Action<Action<short[]>> unsubscribe,CancellationToken token)
    {
        var done=new TaskCompletionSource<short[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var kept=new List<short>();
        double floor=0; int frames=0, loud=0, quiet=0; bool speaking=false;
        const int Frame=480; // 30 ms
        var pending=new List<short>();
        void OnSamples(short[] pcm)
        {
            lock(pending)
            {
                pending.AddRange(pcm);
                while(pending.Count>=Frame)
                {
                    var frame=pending.GetRange(0,Frame); pending.RemoveRange(0,Frame);
                    double rms=Math.Sqrt(frame.Average(x=>(double)x*x));
                    frames++;
                    if(frames<=10){ floor+=rms/10; kept.AddRange(frame); continue; }
                    double threshold=Math.Max(350,floor*3);
                    kept.AddRange(frame);
                    if(rms>threshold){ loud++; quiet=0; if(loud>=3) speaking=true; }
                    else { quiet++; if(!speaking) loud=0; }
                    if(!speaking && frames>Mic.Rate/Frame*7) { done.TrySetResult([]); return; }       // 7 s of silence
                    if(!speaking && kept.Count>Mic.Rate) kept.RemoveRange(0,Frame);                  // keep 1 s of lead-in
                    if((speaking && quiet*Frame>Mic.Rate*0.9) || kept.Count>Mic.Rate*20)                // 0.9 s pause, or 20 s
                    { done.TrySetResult(kept.ToArray()); return; }
                }
            }
        }
        subscribe(OnSamples);
        try { return await done.Task.WaitAsync(token); }
        finally { unsubscribe(OnSamples); }
    }
}

// Speaks with a Windows voice for the reply's language, else with Yug's offline Hindi and Gujarati
// voice, or with OpenAI's voice if chosen. Can be interrupted with Stop.
internal static class Mouth
{
    static WaveOutEvent? player;
    static TaskCompletionSource? playing;
    public static event Action<bool>? SpeakingChanged;

    public static IEnumerable<Windows.Media.SpeechSynthesis.VoiceInformation> Voices =>
        Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices;

    public static Windows.Media.SpeechSynthesis.VoiceInformation? VoiceFor(Lang lang,string preferred)
    {
        string two=Langs.Code(lang)[..2];
        var voices=Voices.Where(v=>v.Language.StartsWith(two,StringComparison.OrdinalIgnoreCase)).ToList();
        return voices.FirstOrDefault(v=>v.DisplayName==preferred)
            ?? voices.FirstOrDefault(v=>v.Language.Equals(Langs.Code(lang),StringComparison.OrdinalIgnoreCase))
            ?? voices.FirstOrDefault();
    }

    // Returns false when no voice can speak this language, so the caller can show text instead.
    public static async Task<bool> Say(string text,Lang lang,Listener? ears,string preferred="",Func<string,Task<byte[]>>? online=null)
    {
        Stop();
        if(text.Trim().Length==0) return true;
        if(lang==Lang.En) text=Phonemes.Roman(text);   // an English voice skips other scripts
        byte[] wav;
        var voice=preferred.StartsWith("online:")?null:VoiceFor(lang,preferred);
        if(voice!=null)
        {
            using var synth=new Windows.Media.SpeechSynthesis.SpeechSynthesizer{Voice=voice};
            using var stream=await synth.SynthesizeTextToStreamAsync(text);
            using var read=System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream);
            using var ms=new MemoryStream();
            await read.CopyToAsync(ms);
            wav=ms.ToArray();
        }
        else if(Offline.HasVoice(lang) && !preferred.StartsWith("online:"))
        {
            wav=await Task.Run(()=>{
                var (pcm,rate)=Offline.Say(text,lang);
                using var ms=new MemoryStream();
                using(var file=new WaveFileWriter(ms,new WaveFormat(rate,16,1))) file.WriteSamples(pcm,0,pcm.Length);
                return ms.ToArray();
            });
            if(wav.Length<=44) return false;
        }
        else if(online!=null) wav=await online(text);
        else return false;
        await Play(wav,ears);
        return true;
    }

    static async Task Play(byte[] wav,Listener? ears)
    {
        Stop();
        var reader=new WaveFileReader(new MemoryStream(wav));
        var out_=new WaveOutEvent();
        var done=new TaskCompletionSource();
        out_.Init(reader);
        out_.PlaybackStopped+=(_,_)=>{ reader.Dispose(); done.TrySetResult(); };
        player=out_; playing=done;
        ears?.Mute(reader.TotalTime+TimeSpan.FromSeconds(1));
        SpeakingChanged?.Invoke(true);
        out_.Play();
        await done.Task;
        if(player==out_){ player=null; playing=null; SpeakingChanged?.Invoke(false); }
        out_.Dispose();
        ears?.Mute(TimeSpan.FromMilliseconds(400));
    }

    public static bool Speaking=>player!=null;
    public static void Stop()
    {
        var p=player;
        if(p==null) return;
        player=null;
        try{p.Stop();}catch{}
        playing?.TrySetResult();
        SpeakingChanged?.Invoke(false);
    }
}
