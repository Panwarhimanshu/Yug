using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Yug;

internal static class Actions
{
    static string Known(Environment.SpecialFolder folder) => Environment.GetFolderPath(folder,Environment.SpecialFolderOption.DoNotVerify);
    static readonly string Home=Known(Environment.SpecialFolder.UserProfile);
    static readonly string Desktop=Known(Environment.SpecialFolder.DesktopDirectory);
    static readonly string Documents=Known(Environment.SpecialFolder.MyDocuments);
    static readonly string Pictures=Known(Environment.SpecialFolder.MyPictures);
    static readonly string SystemDir=Environment.SystemDirectory;
    static readonly string WindowsDir=Known(Environment.SpecialFolder.Windows);
    static readonly string Downloads=DownloadsPath();
    internal static readonly Planner Planner=new(Home,Desktop,Documents,Downloads,Pictures,SystemDir,WindowsDir);
    [DllImport("user32.dll", SetLastError=true)]
    static extern bool LockWorkStation();
    [DllImport("shell32.dll")]
    static extern int SHGetKnownFolderPath(in Guid id,uint flags,IntPtr token,out IntPtr path);
    static string DownloadsPath()
    {
        Guid downloads=new("374DE290-123F-4565-9164-39C4925E467B");
        int status=SHGetKnownFolderPath(in downloads,0x4000,IntPtr.Zero,out IntPtr path);
        try { if(status==0 && Marshal.PtrToStringUni(path) is string value) return value; }
        finally { Marshal.FreeCoTaskMem(path); }
        return Path.Combine(Home,"Downloads");
    }

    internal static Plan? Lookup(string exe)
    {
        foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
        foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
        {
            using var root=RegistryKey.OpenBaseKey(hive,view);
            using var subkey=root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\"+exe);
            if(subkey?.GetValue("") is not string raw) continue;
            var path=Planner.Clean(raw).Trim('"');
            if(!Path.IsPathFullyQualified(path) || !char.IsAsciiLetter(path[0]) || path[1]!=':' ||
               !Path.GetFileName(path).Equals(exe,StringComparison.OrdinalIgnoreCase)) continue;
            path=Path.GetFullPath(path);
            if(!File.Exists(path)) continue;
            return new(Job.RegisteredApp,path,"Only approve if you recognize the program and its location.\n\n"+path);
        }
        return null;
    }
    // "Open Chrome and then ...": finds the programs first, so the one review shows their real paths.
    internal static Plan Resolve(Plan plan)=>plan.Kind!=Job.Batch?plan:Planner.Together(plan.Steps!.Select(s=>s.Kind!=Job.Lookup?s:
        Lookup(s.Target)??throw new ArgumentException("Couldn’t find "+s.Target+" on this PC. Nothing was started.")).ToList());
    internal static async Task<string> Run(Plan plan,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var target=plan.Target;
        switch(plan.Kind)
        {
            case Job.RegisteredApp:
                Process.Start(new ProcessStartInfo(target){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(target)!})?.Dispose();
                return "Started the registered application.\n\n"+target;
            case Job.App:
            case Job.Website:
            case Job.Search:
                Process.Start(new ProcessStartInfo(target){UseShellExecute=true})?.Dispose();
                return "Sent the launch request to Windows.\n\n"+target;
            case Job.Folder:
                if(!Directory.Exists(target)) throw new DirectoryNotFoundException("This folder does not exist yet.\n"+target);
                Process.Start(new ProcessStartInfo(Path.Combine(WindowsDir,"explorer.exe")){ArgumentList={target}})?.Dispose();
                return "Requested File Explorer.\n\n"+target;
            case Job.Note:
                var folder=Path.GetDirectoryName(target)!;
                if(!Path.IsPathFullyQualified(target)) throw new IOException("No Documents folder is configured.");
                if((Directory.CreateDirectory(folder).Attributes & FileAttributes.ReparsePoint)!=0)
                    throw new IOException("The notes location is a link. Choose a regular local folder.");
                using(var stream=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var writer=new StreamWriter(stream)) writer.Write(plan.Data);
                return "Note saved.\n\n"+target;
            case Job.CreateFolder:
                if(!Path.IsPathFullyQualified(target)) throw new IOException("No Documents folder is configured.");
                if(Directory.Exists(target)) return "That folder already exists. Nothing changed.\n\n"+target;
                Directory.CreateDirectory(target);
                return "Folder created.\n\n"+target;
            case Job.Find:
                return await Task.Run(()=>FindFiles(target,ct),ct);
            case Job.Status:
                var drive=new DriveInfo(Path.GetPathRoot(SystemDir)!);
                return $"Windows 11  •  Build {Environment.OSVersion.Version.Build}\n{Environment.ProcessorCount} logical processors available\n\n{drive.Name}  {drive.AvailableFreeSpace/1073741824.0:N1} GB free of {drive.TotalSize/1073741824.0:N1} GB";
            case Job.Lock:
                if(!LockWorkStation()) throw new InvalidOperationException("Windows declined the lock request.");
                return "Lock requested.";
            case Job.ShowFile:
                if(!File.Exists(target) || target.Contains('"')) throw new FileNotFoundException("That file is no longer there.\n"+target);
                Process.Start(new ProcessStartInfo(Path.Combine(WindowsDir,"explorer.exe"),"/select,\""+target+"\"") {UseShellExecute=false})?.Dispose();
                return "Shown in File Explorer.\n\n"+target;
            case Job.Shell: return await RunShell(target,ct);
            default: throw new InvalidOperationException("Unsupported action.");
        }
    }

    internal static (List<FoundFile> Files,string Note) FindFiles(FileQuery query,CancellationToken ct)
    {
        var found=new List<FoundFile>();
        var watch=Stopwatch.StartNew();
        int scanned=0; bool limit=false;
        var options=new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,MaxRecursionDepth=20,AttributesToSkip=FileAttributes.System|FileAttributes.Hidden|FileAttributes.ReparsePoint};
        foreach(var root in new[]{Downloads,Desktop,Documents,Pictures}.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(limit || !Path.IsPathFullyQualified(root) || !Directory.Exists(root)) continue;
            try
            {
                foreach(var file in new DirectoryInfo(root).EnumerateFiles("*",options))
                {
                    ct.ThrowIfCancellationRequested();
                    if(++scanned>=200000 || watch.Elapsed.TotalSeconds>=15) {limit=true;break;}
                    if(FileSearch.Named(query,file.FullName)) found.Add(new(file.FullName,file.LastWriteTime,file.CreationTime));
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
        }
        var (files,note)=FileSearch.Pick(query,found.DistinctBy(f=>f.Path,StringComparer.OrdinalIgnoreCase));
        return (files,limit?note+" I stopped early because there are many files.":note);
    }

    static string FindFiles(string query,CancellationToken ct)
    {
        var matches=new List<string>();
        var stopwatch=Stopwatch.StartNew();
        int scanned=0, skipped=0;
        var options=new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,
           MaxRecursionDepth=20,AttributesToSkip=FileAttributes.System|FileAttributes.Hidden|FileAttributes.ReparsePoint};
        foreach(var root in new[]{Desktop,Downloads,Documents,Pictures}.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if(!Path.IsPathFullyQualified(root) || !Directory.Exists(root)) { skipped++; continue; }
            try
            {
                if ((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0) {skipped++;continue;}
                foreach(string file in Directory.EnumerateFiles(root,"*",options))
                {
                    ct.ThrowIfCancellationRequested();
                    scanned++;
                    if(Path.GetFileName(file).Contains(query,StringComparison.OrdinalIgnoreCase)) matches.Add(file);
                    if(matches.Count>=30 || scanned>=50000 || stopwatch.Elapsed.TotalSeconds>=15) return Report(true);
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {skipped++;}
        }
        return Report(false);
        string Report(bool limit) => $"{matches.Count} matches in {scanned:N0} file names checked."+
          (limit?" Search limit reached.":"")+(skipped>0?" Some locations were unavailable.":"")+"\n\n"+string.Join("\n\n",matches);
    }

    static async Task<string> RunShell(string line,CancellationToken ct)
    {
        var exe=Path.Combine(SystemDir,"WindowsPowerShell","v1.0","powershell.exe");
        using var process=new Process{StartInfo=new ProcessStartInfo(exe){
            UseShellExecute=false, WorkingDirectory=Home, RedirectStandardOutput=true, RedirectStandardError=true,
            RedirectStandardInput=true,CreateNoWindow=true,ArgumentList={"-NoLogo","-NoProfile","-NonInteractive","-Command",line}
        }};
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(60));
        process.Start();
        process.StandardInput.Close();
        try
        {
            var stdout=Collect(process.StandardOutput,deadline.Token);
            var stderr=Collect(process.StandardError,deadline.Token);
            await process.WaitForExitAsync(deadline.Token);
            return $"PowerShell returned exit code {process.ExitCode}.\n\n{await stdout}\n{await stderr}";
        }
        catch(OperationCanceledException)
        {
            try { if(!process.HasExited) process.Kill(true); } catch { }
            return "Stopped waiting for PowerShell. Changes may already have happened. Detached programs can still be running.";
        }
    }
    static async Task<string> Collect(StreamReader reader,CancellationToken token)
    {
        var output=new StringBuilder();
        var buffer=new char[2048];
        int read;
        while((read=await reader.ReadAsync(buffer.AsMemory(),token))>0)
            if(output.Length<16000) output.Append(buffer,0,read);
        if(output.Length>=16000) output.AppendLine("\n[Output shortened]");
        return output.ToString();
    }
}
