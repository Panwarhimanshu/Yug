using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Yug;

public sealed record PushTarget(string Endpoint,string Key,string Auth);
public sealed record Alert(string Title,string Body,string Request="")
{
    public string Id {get;init;}=Guid.NewGuid().ToString("N");
    public DateTimeOffset At {get;init;}=DateTimeOffset.Now;
    public string Tel {get;init;}="";   // a call the owner asked for; the phone shows a Call button
    public bool Speak {get;init;}   // read aloud if the app is open on the phone
}

// Web Push: the PC sends notifications straight to the free push service of the phone's own
// browser (Apple, Google, Mozilla or Microsoft). The text is encrypted for that one device
// (RFC 8291), so the push service can't read it. The key identifies this PC (RFC 8292).
public sealed class Push(HttpClient http,byte[] key,string contact)
{
    readonly ECDsa signer=Load(key);
    static ECDsa Load(byte[] key){var e=ECDsa.Create();e.ImportPkcs8PrivateKey(key,out _);return e;}
    public static byte[] NewKey(){using var e=ECDsa.Create(ECCurve.NamedCurves.nistP256);return e.ExportPkcs8PrivateKey();}
    static string B64(byte[] b)=>Mime.Base64Url(b);
    static byte[] Raw(ECParameters p)=>[4,..p.Q.X!,..p.Q.Y!];
    public string PublicKey=>B64(Raw(signer.ExportParameters(false)));

    // Only real push services, so a paired browser can't make the PC call any other address.
    public static bool Valid(PushTarget t)
    {
        if(t.Endpoint.Length>1000 || !Uri.TryCreate(t.Endpoint,UriKind.Absolute,out var u) || u.Scheme!="https" || !u.IsDefaultPort || u.UserInfo.Length>0) return false;
        if(!(u.Host is "fcm.googleapis.com" or "web.push.apple.com" or "updates.push.services.mozilla.com" || u.Host.EndsWith(".push.apple.com") || u.Host.EndsWith(".notify.windows.com"))) return false;
        try {var k=Mime.FromBase64Url(t.Key);return k.Length==65 && k[0]==4 && Mime.FromBase64Url(t.Auth).Length==16;} catch(FormatException){return false;}
    }

    public static byte[] Encrypt(PushTarget to,byte[] text,ECDiffieHellman? sender=null,byte[]? salt=null)
    {
        using var mine=sender??ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        salt??=RandomNumberGenerator.GetBytes(16);
        var theirs=Mime.FromBase64Url(to.Key);
        var ours=Raw(mine.ExportParameters(false));
        using var peer=ECDiffieHellman.Create(new ECParameters{Curve=ECCurve.NamedCurves.nistP256,Q=new ECPoint{X=theirs[1..33],Y=theirs[33..]}});
        var shared=mine.DeriveRawSecretAgreement(peer.PublicKey);
        var ikm=HKDF.DeriveKey(HashAlgorithmName.SHA256,shared,32,Mime.FromBase64Url(to.Auth),[..("WebPush: info\0"u8),..theirs,..ours]);
        var prk=HKDF.Extract(HashAlgorithmName.SHA256,ikm,salt);
        var cek=HKDF.Expand(HashAlgorithmName.SHA256,prk,16,"Content-Encoding: aes128gcm\0"u8.ToArray());
        var nonce=HKDF.Expand(HashAlgorithmName.SHA256,prk,12,"Content-Encoding: nonce\0"u8.ToArray());
        byte[] plain=[..text,2];
        var cipher=new byte[plain.Length];
        var tag=new byte[16];
        using(var gcm=new AesGcm(cek,16)) gcm.Encrypt(nonce,plain,cipher,tag);
        var size=new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size,4096);
        return [..salt,..size,(byte)ours.Length,..ours,..cipher,..tag];
    }

    string Token(Uri endpoint)
    {
        var head=B64(Encoding.UTF8.GetBytes("""{"typ":"JWT","alg":"ES256"}"""))+"."+B64(JsonSerializer.SerializeToUtf8Bytes(new{
            aud=endpoint.GetLeftPart(UriPartial.Authority),exp=DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds(),sub=contact}));
        return head+"."+B64(signer.SignData(Encoding.ASCII.GetBytes(head),HashAlgorithmName.SHA256));
    }

    // False means the phone turned notifications off or removed the app.
    public async Task<bool> Send(PushTarget to,Alert alert,CancellationToken ct)
    {
        if(!Valid(to)) return false;
        static string Cut(string s,int n)=>s.Length<=n?s:s[..n]+"…";
        var endpoint=new Uri(to.Endpoint);
        using var m=new HttpRequestMessage(HttpMethod.Post,endpoint);
        m.Headers.Authorization=new AuthenticationHeaderValue("vapid",$"t={Token(endpoint)}, k={PublicKey}");
        m.Headers.Add("TTL","86400");
        m.Headers.Add("Urgency","high");
        m.Content=new ByteArrayContent(Encrypt(to,JsonSerializer.SerializeToUtf8Bytes(new{title=Cut(alert.Title,100),body=Cut(alert.Body,300),tag=alert.Id,speak=alert.Speak})));
        m.Content.Headers.ContentType=new("application/octet-stream");
        m.Content.Headers.ContentEncoding.Add("aes128gcm");
        using var r=await http.SendAsync(m,ct);
        if(r.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return false;
        r.EnsureSuccessStatusCode();
        return true;
    }
}
