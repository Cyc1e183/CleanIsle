using Microsoft.Win32.SafeHandles;

namespace Jingyu;

public sealed class Candidate
{
    internal Candidate(Rule rule, string path, NativeFile.Stamp stamp) => (Rule, Path, Stamp) = (rule, path, stamp);
    internal Rule Rule { get; }
    internal NativeFile.Stamp Stamp { get; }
    public string Path { get; }
    public long Size => Stamp.Size;
    public DateTime Modified => DateTime.FromFileTime(Stamp.Modified);
    public string Name => Rule.Name;
    public string? AgentRoot=>Rule.Agent?.Path;
    public string GroupRoot => Rule.Root;
    public Category Category => Rule.Category;
    public string Description => Rule.Description;
    public bool Bundle => Rule.Bundle;
    // Recommendation, explicit consent and the storage method are independent decisions.
    public bool NeedsConsent => Rule.Scratch || Rule.Agent?.Custom == true || Category == Category.Project;
    public bool Recommended => !Rule.ReviewOnly && (Category == Category.Application || Category == Category.Temporary && !Rule.Name.Contains("日志"));
}

public sealed record ScanResult(IReadOnlyList<Candidate> Files, int Skipped, int Roots, int Recent)
{
    public IReadOnlyList<Coverage> Coverage { get;init; }=[];
    internal AgentPlan? Agents {get;init;}
    internal List<string> AuditFiles {get;init;}=[];
    public IReadOnlySet<string> IncompleteBundles {get;init;} = new HashSet<string>();
    public IReadOnlySet<string> RecentRoots {get;init;} = new HashSet<string>();
    public IReadOnlyList<UpdateItem> Updates { get; init; } = [];
    public IReadOnlyList<Finding> Findings { get; init; } = [];
}
public sealed record CleanResult(int Removed, long Bytes, int Skipped);

public sealed partial class Cleaner
{
    private readonly Locations locations;
    public Cleaner() : this(Locations.Current()) { UseWindowsDiscovery=true; CacheVariable=Environment.GetEnvironmentVariable; }
    internal Cleaner(Locations locations) => this.locations = locations;
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    private static bool IoError(Exception e) => e is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    // Reject redirected ancestors, even when the rule root itself looks like an ordinary directory.
    private static bool SafeDirectory(string path)
    {
        if (path.Length < 3 || path[1] != ':' || new DriveInfo(path[..3]).DriveType != DriveType.Fixed) return false;
        var current = path[..3];
        foreach (var part in path[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if ((File.GetAttributes(current) & (NativeFile.Unsafe | FileAttributes.Directory)) != FileAttributes.Directory) return false;
        }
        return true;
    }

    private bool InstalledSandbox(string file)
    {
        string path=Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(file))!,"bases",Path.GetFileName(file));
        if(Protected(path) || !Directory.Exists(path) || !SafeDirectory(path)) return false;
        foreach(var name in new[]{".ready","base.json"})
        {
            var marker=new FileInfo(Path.Combine(path,name));
            if(!marker.Exists || (marker.Attributes & NativeFile.Unsafe)!=0) return false;
        }
        return true;
    }

    public ScanResult Scan(int days, CancellationToken cancel = default, IProgress<string>? progress = null)
    {
        if (days is < 1 or > 3650) throw new ArgumentOutOfRangeException(nameof(days));
        long cutoff = DateTime.UtcNow.AddDays(-days).ToFileTimeUtc();
        int skipped = 0, recent = 0, roots = 0;
        List<Candidate> result = [];
        HashSet<string> visited = new(Paths);
        IEnumerable<string> Folders(string parent, string pattern)
        {
            try
            {
                if (Protected(parent) || !Directory.Exists(parent) || !SafeDirectory(parent)) return [];
                return Directory.GetDirectories(parent, pattern).Where(SafeDirectory).ToArray();
            }
            catch (Exception e) when (IoError(e)) { skipped++; return []; }
        }
        var recentRoots=new HashSet<string>(Paths);
        var incompleteBundles=new HashSet<string>(Paths);
        progress?.Report("Agent 数据目录");
        var agents=DetectAgents(Folders,cancel);
        var rules = Catalog.Resolve(locations,agents,Folders);
        var agentUsage=new Dictionary<AgentLocation,long>();
        var agentCounts=new Dictionary<AgentLocation,int>();
        var busyAgents=new HashSet<AgentLocation>();
        var auditFiles=new List<string>();
        var developer=DeveloperRules(Folders);
        rules.AddRange(developer);
        var findings = Discover(rules,developer,cancel,progress,ref skipped);
        progress?.Report("Agent 更新包");
        var updates=ScanUpdates(agents,cutoff,result,cancel,ref roots,ref skipped,ref recent);
        foreach (var rule in rules)
        {
            cancel.ThrowIfCancellationRequested();
            if (!visited.Add(rule.Root) || !Directory.Exists(rule.Root)) continue;
            int start = result.Count, errors = skipped, fresh = recent;
            try
            {
                if (Protected(rule.Root) || !SafeDirectory(rule.Root)) { if(rule.Agent!=null) busyAgents.Add(rule.Agent); skipped++; continue; }
                roots++;
                progress?.Report(rule.Name);
                Stack<DirectoryInfo> todo = new();
                todo.Push(new DirectoryInfo(rule.Root));
                while (todo.TryPop(out var dir))
                {
                    try
                    {
                        if ((File.GetAttributes(dir.FullName) & NativeFile.Unsafe) != 0) { skipped++; continue; }
                        if (rule.Bundle && dir.LastWriteTimeUtc.ToFileTimeUtc() > cutoff) { recent++; break; }
                        foreach (var entry in dir.EnumerateFileSystemInfos())
                        {
                            cancel.ThrowIfCancellationRequested();
                            if (Protected(entry.FullName) || (entry.Attributes & NativeFile.Unsafe) != 0) { skipped++; continue; }
                            if (entry is DirectoryInfo child)
                            {
                                if (rule.Bundle && (child.Name==".git" || (rule.Category==Category.Shared && dir.FullName == rule.Root && child.Name != "node_modules"))) { skipped++; continue; }
                                todo.Push(child);
                                continue;
                            }
                            if (!rule.Allows(entry)) continue;
                            if (rule.Bundle && (entry.Name==".git" || (rule.Category==Category.Shared && dir.FullName == rule.Root && entry.Name is not ("package.json" or "package-lock.json"))))
                            { skipped++; continue; }
                            if (rule.SandboxDownload && !InstalledSandbox(entry.FullName)) continue;
                            if (rule.Agent is {} agent)
                            {
                                agentUsage[agent]=agentUsage.GetValueOrDefault(agent)+((FileInfo)entry).Length;
                                agentCounts[agent]=agentCounts.GetValueOrDefault(agent)+1;
                            }
                            if (((FileInfo)entry).Length>=1024*1024) auditFiles.Add(entry.FullName);
                            if (entry.LastWriteTimeUtc.ToFileTimeUtc() > cutoff || entry.CreationTimeUtc.ToFileTimeUtc() > cutoff)
                            { recent++; continue; }
                            using var h = NativeFile.Open(entry.FullName);
                            if (NativeFile.Inspect(h, entry.FullName) is not { } stamp) { skipped++; continue; }
                            if (stamp.Modified > cutoff || stamp.Created > cutoff) { recent++; continue; }
                            if (stamp.Size > 0 || rule.Bundle) result.Add(new(rule, entry.FullName, stamp));
                        }
                    }
                    catch (Exception e) when (IoError(e)) { skipped++; }
                    if (rule.Bundle && (errors != skipped || fresh != recent)) break;
                }
            }
            catch (Exception e) when (IoError(e)) { skipped++; }
            if (rule.Agent!=null && errors!=skipped) busyAgents.Add(rule.Agent);
            if (rule.Bundle && errors!=skipped) incompleteBundles.Add(rule.Root);
            if (recent!=fresh) recentRoots.Add(rule.Root);
            if (rule.Bundle && (errors != skipped || fresh != recent)) result.RemoveRange(start, result.Count - start);
        }
        var candidates=result.DistinctBy(f=>f.Path,Paths).ToArray();
        var eligible=candidates.Where(f=>f.Rule.Agent!=null).GroupBy(f=>f.Rule.Agent!).ToDictionary(g=>g.Key,g=>g.Sum(f=>f.Size));
        var coverage=agents.Locations.Select(x=>{
            long total=agentUsage.GetValueOrDefault(x), amount=eligible.GetValueOrDefault(x);
            string status=Protected(x.Path)?"受保护":busyAgents.Contains(x)?"部分跳过":amount>0?"可复核":total>0?"保留期内":"未匹配缓存";
            string note=(x.Custom?"仅复核已知格式的缓存文件。":"仅统计匹配清理规则的文件。") + (x.Install==null?"":" 安装目录  "+x.Install);
            return new Coverage(x.Name,x.Path,x.Source,status,note,total,amount,agentCounts.GetValueOrDefault(x));
        }).Concat(agents.Unavailable).OrderByDescending(c=>c.Bytes).ToArray();
        return new(candidates, skipped, roots, recent) { Agents=agents, Coverage=coverage, AuditFiles=auditFiles, Findings = findings, Updates = updates, RecentRoots=recentRoots, IncompleteBundles=incompleteBundles };
    }

    public CleanResult Clean(ScanResult scan, IEnumerable<Candidate> selected, IProgress<int>? progress = null,
        bool includeSensitive = false,CleanupTrace? trace=null,CancellationToken cancel=default) =>
        CleanCore(scan,selected,progress,null,includeSensitive,trace,cancel);

    private CleanResult CleanCore(ScanResult scan,IEnumerable<Candidate> selected,IProgress<int>? progress,IReadOnlyDictionary<Candidate,string>? fingerprints,bool includeSensitive,CleanupTrace? trace,CancellationToken cancel)
    {
        var chosen = selected.ToHashSet();
        if (!chosen.IsSubsetOf(scan.Files)) throw new ArgumentException("清理项不属于本次扫描。");
        bool backedUp=fingerprints!=null;
        var buffer=new byte[81920];
        bool Matches(Candidate file,SafeFileHandle h)
        {
            if(NativeFile.Inspect(h,file.Path)!=file.Stamp) return false;
            if(fingerprints==null) return true;
            using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            long offset=0;
            while(offset<file.Size)
            {
                if(cancel.IsCancellationRequested) return false;
                int len=RandomAccess.Read(h,buffer.AsSpan(0,(int)Math.Min(file.Size-offset,buffer.Length)),offset);
                if(len==0) return false;
                hash.AppendData(buffer,0,len); offset+=len;
            }
            return Convert.ToHexString(hash.GetHashAndReset())==fingerprints[file];
        }
        int removed=0,done=0;
        long bytes=0;
        var pending=new HashSet<Candidate>(chosen);
        void Finish(Candidate file,string? reason)
        {
            if (!pending.Remove(file)) return;
            if(reason==null) { removed++; bytes+=file.Size; }
            else trace?.Skip(file,reason);
            if(++done%128==0 || done==chosen.Count) progress?.Report(done);
        }
        void Record(Candidate file,SafeFileHandle handle) => Finish(file,NativeFile.Erase(handle)?null:"系统拒绝删除");
        var versions=chosen.Any(f=>f.Category==Category.Update) ? InstalledApps() : new Dictionary<string,string>();
        var packages=scan.Files.Where(f=>f.Bundle).ToLookup(f=>f.Rule);
        foreach(var group in chosen.GroupBy(f=>f.Rule))
        {
            if(cancel.IsCancellationRequested) break;
            void SkipGroup(string reason) { foreach(var file in group) Finish(file,reason); }
            try
            {
                var rule=group.Key;
                if (!SafeDirectory(rule.Root) || group.Any(f=>Protected(f.Path))) { SkipGroup("路径受保护或已重定向");continue; }
                if (!includeSensitive && group.Any(f=>f.NeedsConsent)) { SkipGroup("未单独确认");continue; }
                if (rule.Scratch && !ScratchOnly(rule.Root)) { SkipGroup("临时目录内容已变化");continue; }
                if (rule.Category==Category.Project && (!Settings.Projects.Any(root=>Inside(rule.Root,root)) ||
                    (rule.Bundle ? !CanRebuild(rule.Root) : HasRepository(rule.Root))))
                { SkipGroup("项目范围或 Git 检查未通过");continue; }
                if (rule.Bundle)
                {
                    var package=packages[rule].ToArray();
                    if(package.Length!=group.Count()) { SkipGroup("未选择完整工具包");continue; }
                    var reason=CleanBundle(rule,package,Record,Matches,backedUp,cancel);
                    if(reason!=null && !cancel.IsCancellationRequested) SkipGroup(reason);
                    continue;
                }
                foreach(var file in group)
                {
                    if(cancel.IsCancellationRequested) break;
                    try
                    {
                        if(file.Rule.SandboxDownload && !InstalledSandbox(file.Path)) { Finish(file,"沙箱运行环境未就绪");continue; }
                        if(file.Category==Category.Update && !StillApplied(file,versions)) { Finish(file,"安装版本复核未通过");continue; }
                        using var h=NativeFile.Open(file.Path,delete:true,read:backedUp);
                        if(h.IsInvalid) { Finish(file,CleanupTrace.OpenFailure());continue; }
                        bool matches=Matches(file,h);
                        if(cancel.IsCancellationRequested) break;
                        if(matches) Record(file,h);
                        else Finish(file,"文件已变化或身份复核未通过");
                    }
                    catch(Exception e) when(IoError(e)) { Finish(file,CleanupTrace.FromException(e)); }
                }
            }
            catch(Exception e) when(IoError(e)) { SkipGroup(CleanupTrace.FromException(e)); }
        }
        if(pending.Count>0)
        {
            if(trace!=null) trace.Stopped=cancel.IsCancellationRequested;
            foreach(var file in pending.ToArray()) Finish(file,cancel.IsCancellationRequested?"已停止，未处理":"未完成复核");
        }
        return new(removed,bytes,chosen.Count-removed);
    }

    private static string? CleanBundle(Rule rule, Candidate[] files, Action<Candidate, SafeFileHandle> remove, Func<Candidate,SafeFileHandle,bool> matches,bool backedUp,CancellationToken cancel)
    {
        var locked=new List<SafeFileHandle>();
        try
        {
            var expected=files.ToDictionary(f=>f.Path,Paths);
            List<string> dirs=[rule.Root];
            for(int i=0;i<dirs.Count;i++)
            {
                if(cancel.IsCancellationRequested) return "已停止，未处理";
                foreach(var e in new DirectoryInfo(dirs[i]).EnumerateFileSystemInfos())
                {
                    if((e.Attributes & NativeFile.Unsafe)!=0) return "工具包包含链接或受保护文件";
                    if(e is DirectoryInfo) dirs.Add(e.FullName);
                    else if(!expected.Remove(e.FullName)) return "工具包新增文件";
                }
            }
            if(expected.Count!=0) return "工具包缺少文件";
            foreach(var file in files)
            {
                if(cancel.IsCancellationRequested) return "已停止，未处理";
                var handle=NativeFile.Open(file.Path,delete:true,read:backedUp);
                locked.Add(handle);
                if(handle.IsInvalid) return "整包保留 · "+CleanupTrace.OpenFailure();
                if(!matches(file,handle)) return "整包保留 · 文件复核未通过";
            }
            // Never interrupt an already committed package midway through removal.
            if(cancel.IsCancellationRequested) return "已停止，未处理";
            for(int i=0;i<files.Length;i++) remove(files[i],locked[i]);
            foreach(var h in locked) h.Dispose();
            locked.Clear();
            for(int i=dirs.Count-1;i>=0;i--)
            {
                using var h=NativeFile.Open(dirs[i],delete:true,directory:true);
                if(NativeFile.Inspect(h,dirs[i],directory:true)!=null) NativeFile.Erase(h);
            }
            return null;
        }
        finally { foreach(var h in locked) h.Dispose(); }
    }
}
