using System.Diagnostics;

namespace Jingyu;

public sealed partial class Cleaner
{
    // Invoked only on explicit request in a trusted repository. Never refresh the index or contact a remote.
    public static async Task<string> CheckWorktree(Finding item)
    {
        if (item.Area != Area.Worktrees || !SafeDirectory(item.Path)) throw new IOException("工作树目录不可用");
        var info=GitStart(item.Path,"status","--porcelain=v1","--branch","--untracked-files=all","--ignore-submodules=all","--no-renames");
        using var process = Process.Start(info) ?? throw new IOException("Git 无法启动");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(true); return "检查超时，继续保护该工作树。"; }
        await Task.WhenAll(output,error);
        if (process.ExitCode != 0) return "Git 无法确认此目录的状态，继续保护该目录。";
        var lines = output.Result.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0 || !lines[0].StartsWith("## ")) return "未读取到分支信息。";
        return $"{lines[0][3..]}    ·    已跟踪变更 {lines.Skip(1).Count(l=>!l.StartsWith("?? "))}    ·    未跟踪 {lines.Count(l=>l.StartsWith("?? "))}    ·    不含忽略项及子模块";
    }
}
