using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Yug;

// Where this PC keeps the address and key of the owner's online phone link.
static class RelaySetup
{
    static readonly string Record = Path.Combine(Owner.Root, "relay.bin");   // written by Relay\Setup.ps1, encrypted for this account
    public static bool Configured => File.Exists(Record);
    public static (Uri Address, string Key) Load()
    {
        var parts = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(Record), null, DataProtectionScope.CurrentUser)).Split('\n');
        if (parts.Length < 2 || !Uri.TryCreate(parts[0].Trim(), UriKind.Absolute, out var url) || url.Scheme != "https" || parts[1].Trim().Length < 40)
            throw new InvalidOperationException("The online phone link isn’t set up correctly. Run Relay\\Setup.ps1 again.");
        return (new Uri(url.GetLeftPart(UriPartial.Authority) + "/"), parts[1].Trim());
    }
}
