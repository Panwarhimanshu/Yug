using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Windows.Security.Credentials.UI;

namespace Yug;

internal static class Owner
{
    private static readonly SecurityIdentifier Sid=WindowsIdentity.GetCurrent().User!;
    internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"YugPersonal");
    private static readonly string Executable=Path.Combine(Root,"Yug.exe");
    private static readonly string Identity=Path.Combine(Root,"owner.sid");
    private static readonly string KeyPath=Path.Combine(Root,"openai.bin");
    private static readonly string Link=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"Yug.lnk");
    internal static bool Installed => string.Equals(Environment.ProcessPath,Executable,StringComparison.OrdinalIgnoreCase);
    internal static bool Existing=>File.Exists(Executable);
    internal static bool HasKey=>File.Exists(KeyPath);

    internal static void Check()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))
            throw new InvalidOperationException("This version requires Windows 11 with Windows Hello.");
        if(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("Close this window and open Yug normally, without Run as administrator.");
        if(Directory.Exists(Root))
        {
            if((File.GetAttributes(Root)&FileAttributes.ReparsePoint)!=0 ||
               !Sid.Equals(new DirectoryInfo(Root).GetAccessControl().GetOwner(typeof(SecurityIdentifier))) ||
               !File.Exists(Identity) || File.ReadAllText(Identity)!=Sid.Value)
                throw new InvalidOperationException("This installation could not be verified for your Windows account.");
        }
        else if(Installed) throw new InvalidOperationException("Your owner record is missing. Reinstall from the original download.");
    }

    internal static async Task<bool> Verify(Window win, string reason)
    {
        Check();
        var available=await UserConsentVerifier.CheckAvailabilityAsync();
        if(available!=UserConsentVerifierAvailability.Available)
            throw new InvalidOperationException("Windows Hello is unavailable ("+available+"). Go to Settings → Accounts → Sign-in options and set up a PIN, face or fingerprint.");
        var hwnd=new WindowInteropHelper(win).Handle;
        if(hwnd==0 || !win.IsVisible) return false;
        var result=await UserConsentVerifierInterop.RequestVerificationForWindowAsync(hwnd,"Yug • "+reason);
        return result==UserConsentVerificationResult.Verified;
    }

    internal static void Install(bool update)
    {
        Check();
        if(Installed) throw new InvalidOperationException();
        if(!Directory.Exists(Root))
        {
            var acl=new DirectorySecurity();
            acl.SetAccessRuleProtection(true,false);
            acl.AddAccessRule(new FileSystemAccessRule(Sid,FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit|InheritanceFlags.ObjectInherit,PropagationFlags.None,AccessControlType.Allow));
            FileSystemAclExtensions.CreateDirectory(acl,Root);
            File.WriteAllText(Identity,Sid.Value);
        }
        Check();
        if(string.IsNullOrEmpty(Path.GetDirectoryName(Link))) throw new InvalidOperationException("Windows could not find your Desktop folder.");
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true)!)!;
        dynamic shortcut=shell.CreateShortcut(Link);
        if (File.Exists(Link) && !string.Equals((string)shortcut.TargetPath,Executable,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A different Yug shortcut already exists. Rename it before installing.");
        if(!File.Exists(Executable)) File.Copy(Environment.ProcessPath!,Executable,false);
        else if(!SameBuild())
        {
            if(!update || (File.GetAttributes(Executable)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidOperationException("The installed file has changed. Close setup and check the installation.");
            var staged=Path.Combine(Root,Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                File.Copy(Environment.ProcessPath!,staged,false);
                File.Replace(staged,Executable,null);
            }
            catch(IOException ex)
            {
                throw new IOException("Could not update Yug. Close all Yug windows, choose Quit Yug from its icon next to the clock, and try again. "+ex.Message,ex);
            }
            finally { if(File.Exists(staged)) File.Delete(staged); }
        }
        CopyVoiceFiles();
        shortcut.TargetPath=Executable;
        shortcut.Arguments="";
        shortcut.WorkingDirectory=Root;
        shortcut.IconLocation=Executable+",0";
        shortcut.Description="Yug • Windows Hello required";
        shortcut.Save();
        if(!File.Exists(Link)) throw new IOException("Windows did not create the shortcut.");
    }
    // The free speech models sit in a "voice" folder beside the setup copy. Yug works without them, minus offline voice.
    static void CopyVoiceFiles()
    {
        var from=Path.Combine(Path.GetDirectoryName(Environment.ProcessPath!)!,"voice");
        if(!Directory.Exists(from)) return;
        foreach(var file in Directory.EnumerateFiles(from,"*",SearchOption.AllDirectories))
        {
            var to=Path.Combine(VoiceFiles,Path.GetRelativePath(from,file));
            if(File.Exists(to) && new FileInfo(to).Length==new FileInfo(file).Length && File.GetLastWriteTimeUtc(to)==File.GetLastWriteTimeUtc(file)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file,to,true);
        }
    }
    static bool SameBuild()
    {
        using var source=File.OpenRead(Environment.ProcessPath!);
        using var installed=File.OpenRead(Executable);
        return SHA256.HashData(source).SequenceEqual(SHA256.HashData(installed));
    }
    internal static void Save(string key)
    {
        var bytes=Encoding.UTF8.GetBytes(key);
        try {File.WriteAllBytes(KeyPath,ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));}
        finally {CryptographicOperations.ZeroMemory(bytes);}
    }
    internal static void Clear()=>File.Delete(KeyPath);

    // Voice control: the enrolled voice fingerprint, DPAPI-protected. The first two files are from
    // earlier versions, which used Picovoice; they are only deleted.
    static readonly string VoiceKeyPath=Path.Combine(Root,"picovoice.bin");
    static readonly string OldVoicePath=Path.Combine(Root,"voice.bin");
    static readonly string VoicePath=Path.Combine(Root,"voiceprint.bin");
    internal static readonly string VoiceFiles=Path.Combine(Root,"voice");
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    internal static bool HasVoice=>File.Exists(VoicePath);
    internal static bool VoiceReady=>Installed && HasVoice && Offline.HasSpeaker;
    static void Protect(string path,byte[] bytes)
    {
        try {File.WriteAllBytes(path,ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser));}
        finally {CryptographicOperations.ZeroMemory(bytes);}
    }
    static byte[] Unprotect(string path)=>ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
    internal static void SaveVoice(byte[] profile){Protect(VoicePath,profile);File.Delete(OldVoicePath);File.Delete(VoiceKeyPath);}
    internal static byte[] LoadVoice()=>Unprotect(VoicePath);
    internal static void ForgetVoice()
    {
        File.Delete(VoicePath);
        File.Delete(OldVoicePath);
        File.Delete(VoiceKeyPath);
        StartWithWindows(File.Exists(RemindersPath) && LoadReminders().Count>0);
    }
    // Gmail: only the OAuth refresh token and address are kept, DPAPI-protected.
    static readonly string GmailPath=Path.Combine(Root,"gmail.bin");
    internal static bool HasGmail=>File.Exists(GmailPath);
    internal static void RequireInstall()
    {
        if(!Directory.Exists(Root)) throw new InvalidOperationException("Install Yug first. Email accounts and meetings are stored in the installed copy's protected folder.");
        Check();
    }
    internal static void SaveGmail(string address,string refresh){RequireInstall();Protect(GmailPath,Encoding.UTF8.GetBytes(address+"\n"+refresh));}
    internal static (string Address,string Refresh) LoadGmail()
    {
        var parts=Encoding.UTF8.GetString(Unprotect(GmailPath)).Split('\n',2);
        return (parts[0],parts.Length>1?parts[1]:"");
    }
    internal static void ForgetGmail()=>File.Delete(GmailPath);
    static readonly string RemindersPath=Path.Combine(Root,"reminders.bin");
    internal static List<Reminder> LoadReminders()=>File.Exists(RemindersPath)?JsonSerializer.Deserialize<List<Reminder>>(Unprotect(RemindersPath))??[]:[];
    internal static void SaveReminders(List<Reminder> all){RequireInstall();Protect(RemindersPath,JsonSerializer.SerializeToUtf8Bytes(all));StartWithWindows(all.Count>0 || VoiceReady);}
    static readonly string ContactsPath=Path.Combine(Root,"contacts.bin");
    internal static List<Contact> LoadContacts()=>File.Exists(ContactsPath)?JsonSerializer.Deserialize<List<Contact>>(Unprotect(ContactsPath))??[]:[];
    internal static void SaveContacts(List<Contact> all){RequireInstall();Protect(ContactsPath,JsonSerializer.SerializeToUtf8Bytes(all));}
    // What the user asked Yug to remember, and the log of finished work.
    static readonly string MemoriesPath=Path.Combine(Root,"memories.bin"), DonePath=Path.Combine(Root,"done.bin");
    internal static List<Memory> LoadMemories()=>File.Exists(MemoriesPath)?JsonSerializer.Deserialize<List<Memory>>(Unprotect(MemoriesPath))??[]:[];
    internal static void SaveMemories(List<Memory> all){RequireInstall();Protect(MemoriesPath,JsonSerializer.SerializeToUtf8Bytes(all));}
    internal static List<Done> LoadDone()=>File.Exists(DonePath)?JsonSerializer.Deserialize<List<Done>>(Unprotect(DonePath))??[]:[];
    internal static void SaveDone(List<Done> all){RequireInstall();Protect(DonePath,JsonSerializer.SerializeToUtf8Bytes(all));}
    internal static string Meetings
    {
        get { RequireInstall(); var dir=Path.Combine(Root,"meetings"); Directory.CreateDirectory(dir); return dir; }
    }

    internal static void StartWithWindows(bool on)
    {
        using var run=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(RunKey);
        if(on && Installed) run.SetValue("Yug","\""+Executable+"\" --background");
        else if(!on) run.DeleteValue("Yug",false);
    }
    internal static string Read()
    {
        var bytes=ProtectedData.Unprotect(File.ReadAllBytes(KeyPath),null,DataProtectionScope.CurrentUser);
        try {return Encoding.UTF8.GetString(bytes);}
        finally {CryptographicOperations.ZeroMemory(bytes);}
    }
}
