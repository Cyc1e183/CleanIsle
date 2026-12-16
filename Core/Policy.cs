using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Jingyu;

public sealed partial class Cleaner
{
    private const string ScratchFiles = @"^(?:[a-f0-9]{16,64}\.(?:tmp|cache)|(?:debug|stdout|stderr)\.log|.+\.cpython-\d+\.pyc)$";
    private static bool ScratchOnly(string root)
    {
        try
        {
            if (!SafeDirectory(root)) return false;
            int count = 0;
            foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos())
            {
                if (++count > 5000 || entry is DirectoryInfo || (entry.Attributes & NativeFile.Unsafe) != 0 ||
                    !Regex.IsMatch(entry.Name,ScratchFiles,RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return false;
            }
            return count>0;
        }
        catch (Exception e) when (IoError(e)) { return false; }
    }
    private static string? GitExecutable() => new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.LocalApplicationData}
        .Select(x=>Path.Combine(Environment.GetFolderPath(x),x==Environment.SpecialFolder.LocalApplicationData ? @"Programs\Git\cmd\git.exe" : @"Git\cmd\git.exe")).FirstOrDefault(File.Exists);
    private static ProcessStartInfo GitStart(string root, params string[] args)
    {
        var info = new ProcessStartInfo(GitExecutable() ?? throw new IOException("未检测到 Git for Windows"))
            { WorkingDirectory=root, UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true };
        foreach (var key in info.Environment.Keys.Where(k=>k.StartsWith("GIT_",StringComparison.OrdinalIgnoreCase)).ToArray()) info.Environment.Remove(key);
        info.Environment["GIT_TERMINAL_PROMPT"]="0";
        info.Environment["GIT_NO_LAZY_FETCH"]="1";
        foreach (string arg in new[]{"--no-optional-locks","-c","core.fsmonitor=false","-c","core.hooksPath=NUL"}.Concat(args)) info.ArgumentList.Add(arg);
        return info;
    }
    private static bool CanRebuild(string modules)
    {
        try
        {
            var parent=Directory.GetParent(modules)!.FullName;
            if (!Paths.Equals(Path.GetFileName(modules),"node_modules") || !SafeDirectory(modules) ||
                !Directory.Exists(Path.Combine(parent,".git")) || !SafeDirectory(Path.Combine(parent,".git"))) return false;
            string? Run(params string[] args)
            {
                using var proc=Process.Start(GitStart(parent,args));
                if (proc==null) return null;
                var text=proc.StandardOutput.ReadToEndAsync(); var errors=proc.StandardError.ReadToEndAsync();
                if (!proc.WaitForExit(6000)) { proc.Kill(true); return null; }
                Task.WaitAll(text,errors);
                return proc.ExitCode==0 && string.IsNullOrWhiteSpace(errors.Result) ? text.Result.Trim() : null;
            }
            bool Ordinary(string name)
            {
                var fi=new FileInfo(Path.Combine(parent,name));
                return fi.Exists && fi.Length>0 && (fi.Attributes & NativeFile.Unsafe)==0;
            }
            var lockName=new[]{"package-lock.json","npm-shrinkwrap.json","pnpm-lock.yaml","yarn.lock","bun.lock","bun.lockb"}.FirstOrDefault(Ordinary);
            if (lockName==null || !Ordinary("package.json")) return false;
            var gitRoot = Run("rev-parse","--show-toplevel");
            return !string.IsNullOrEmpty(gitRoot) && Paths.Equals(Path.GetFullPath(gitRoot),parent) &&
                Run("ls-files","--error-unmatch","--","package.json",lockName) is {Length:>0} &&
                Run("ls-files","--cached","--","node_modules/")=="" &&
                Run("ls-tree","HEAD","--","node_modules")=="" &&
                Run("check-ignore","-q","--","node_modules/")=="";
        }
        catch(Exception e) when (IoError(e) || e is System.ComponentModel.Win32Exception or InvalidOperationException or AggregateException) { return false; }
    }
}
