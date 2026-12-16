using System.IO;

namespace Jingyu;

// Read-only inventory. Nodes deliberately have no conversion to cleanup candidates.
public sealed class SpaceNode(string name, string path)
{
    public string Name { get; } = name;
    public string Path { get; } = path;
    public long Bytes { get; internal set; }
    public long Eligible { get; internal set; }
    public int Files { get; internal set; }
    public int Skipped { get; internal set; }
    public List<SpaceNode> Children { get; } = [];
    internal void Include(SpaceNode node)
    {
        if (node.Files > 0) Children.Add(node);
        Bytes += node.Bytes; Eligible += node.Eligible; Files += node.Files; Skipped += node.Skipped;
    }
}

public sealed partial class Cleaner
{
    public SpaceNode Inventory(ScanResult report, CancellationToken cancel, IProgress<string>? progress = null)
    {
        var eligible = report.Files.Select(f => f.Path).ToHashSet(Paths);
        var p = locations;
        SpaceNode root = new("全部工具", "");
        var groups = new Dictionary<string, SpaceNode>();
        var visited = new HashSet<string>(Paths);
        void Add(string group, string path, string label)
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                if (Protected(path) || !Directory.Exists(path)) return;
                path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                if (path.Length <= 3 || !visited.Add(path) || !SafeDirectory(path)) return;
                progress?.Report(group);
                if (!groups.TryGetValue(group, out var tool)) groups[group] = tool = new(group, "");
                tool.Include(Measure(new(path), label, 0));
            }
            catch (Exception e) when (IoError(e)) { root.Skipped++; }
        }
        SpaceNode Measure(DirectoryInfo dir, string label, int depth)
        {
            var folder = new SpaceNode(label, dir.FullName);
            var loose = new SpaceNode("本层文件", dir.FullName);
            try
            {
                if (depth >= 96 || (dir.Attributes & NativeFile.Unsafe) != 0) { folder.Skipped++; return folder; }
                foreach (var entry in dir.EnumerateFileSystemInfos())
                {
                    cancel.ThrowIfCancellationRequested();
                    if (Protected(entry.FullName) || (entry.Attributes & NativeFile.Unsafe) != 0) { folder.Skipped++; continue; }
                    if (entry is DirectoryInfo sub) folder.Include(Measure(sub, sub.Name, depth + 1));
                    else if (entry is FileInfo file)
                    {
                        loose.Bytes += file.Length; loose.Files++;
                        if (eligible.Contains(file.FullName)) loose.Eligible += file.Length;
                    }
                }
            }
            catch (Exception e) when (IoError(e)) { folder.Skipped++; }
            folder.Include(loose);
            if (folder.Children.Count == 1 && folder.Children[0] == loose) folder.Children.Clear();
            return folder;
        }
        Add("Codex", p.Codex, "配置与工作数据");
        Add("Codex", Path.Combine(p.Home, ".cache", "codex-runtimes"), "运行环境");
        Add("Codex", Path.Combine(p.Local, "Codex", "Logs"), "桌面日志");
        Add("Claude", p.Claude, "Claude Code");
        foreach (var (app, sub) in new[] { ("GitHub Copilot", ".copilot"), ("Gemini CLI", ".gemini"), ("OpenCode", @".local\share\opencode"),
            ("Cline", ".cline"), ("Cursor", ".cursor"), ("Ollama", @".ollama\models"), ("LM Studio", @".lmstudio\models"), ("Hugging Face", @".cache\huggingface"), ("ModelScope", @".cache\modelscope") })
            Add(app, Path.Combine(p.Home, sub), sub);
        foreach (var (app, sub) in new[] { ("npm / npx", "npm-cache"), ("pip", @"pip\cache"), ("uv", @"uv\cache"), ("Playwright", "ms-playwright"), ("Claude", @"claude-cli-nodejs\Cache") })
            Add(app, Path.Combine(p.Local, sub), sub);
        void Match(string parent, string pattern, string app, string suffix)
        {
            try
            {
                if (!Directory.Exists(parent) || !SafeDirectory(parent)) return;
                foreach (string dir in Directory.EnumerateDirectories(parent, pattern))
                    Add(app, Path.Combine(dir, suffix), suffix.Length > 0 ? "商店应用" : Path.GetFileName(dir));
            }
            catch (Exception e) when (IoError(e)) { root.Skipped++; }
        }
        if(report.Agents is {} plan)
        {
            foreach(var x in plan.Locations.Where(x=>!x.Custom && x.Source!="专项规则").OrderBy(x=>x.Path.Length))
            {
                var path=x.Store ? Path.GetFullPath(Path.Combine(x.Path,"..","..")) : x.Path;
                if(!visited.Any(parent=>Inside(path,parent))) Add(x.Name,path,x.Source);
            }
            foreach(var x in plan.Locations.Where(x=>x.Custom || x.Source=="专项规则"))
            {
                if(visited.Any(parent=>Inside(x.Path,parent))) continue;
                var stat=report.Coverage.FirstOrDefault(c=>c.Path==x.Path);
                if(stat==null || stat.Bytes==0) continue;
                if(!groups.TryGetValue(x.Name,out var tool)) groups[x.Name]=tool=new(x.Name,"");
                tool.Include(new SpaceNode("匹配缓存",x.Path){Bytes=stat.Bytes,Eligible=stat.Eligible,Files=stat.Matched});
            }
        }
        foreach (var pattern in TaskPatterns) Match(p.Temp, pattern, "临时目录", "");
        foreach (var f in report.Findings.Where(x => x.Area is Area.Projects or Area.Tasks or Area.Runtime or Area.Developer))
            if (!visited.Any(x=>Inside(f.Path,x))) Add(f.Area switch { Area.Projects=>"项目产物",Area.Runtime=>"运行环境",Area.Developer=>"开发缓存",_=>"临时目录" },f.Path,f.Name);
        foreach (var (app,path) in UpdateRoots(report.Agents))
            if (!visited.Any(x=>Inside(path,x))) Add(app,path,"更新缓存");
        foreach (var node in groups.Values) root.Include(node.Children.Count == 1 && node.Skipped == node.Children[0].Skipped ? Rename(node) : node);
        return root;
        static SpaceNode Rename(SpaceNode group)
        {
            var child = group.Children[0];
            var node = new SpaceNode(group.Name, child.Path) { Files = child.Files, Bytes = child.Bytes, Eligible = child.Eligible, Skipped = child.Skipped };
            node.Children.AddRange(child.Children);
            return node;
        }
    }
}
