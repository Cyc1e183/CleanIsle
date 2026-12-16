using System.Runtime.InteropServices;

namespace Jingyu;

public sealed record SkippedFile(string Source,string Path,string Reason,long Size);

// The per-file report exists only for the current operation. History stores totals only.
public sealed class CleanupTrace
{
    private readonly List<SkippedFile> skipped=[];
    public IReadOnlyList<SkippedFile> Skipped=>skipped;
    public bool Stopped {get; internal set;}
    internal void Skip(Candidate file,string reason)=>skipped.Add(new(file.Name,file.Path,reason,file.Size));
    internal static string OpenFailure() => Marshal.GetLastWin32Error() switch
    {
        2 or 3 => "路径已不存在",
        5 => "访问被拒绝",
        32 or 33 => "文件正在使用",
        _ => "无法打开文件"
    };
    internal static string FromException(Exception e)=>e switch
    {
        FileNotFoundException or DirectoryNotFoundException => "路径已不存在",
        UnauthorizedAccessException or System.Security.SecurityException => "访问被拒绝",
        _ => "读写失败"
    };
}
