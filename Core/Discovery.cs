using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jingyu;

public enum Area { Tasks, Projects, Worktrees, Models, Runtime, Developer }
public record Finding(Area Area, string Name, string Path, long Bytes, int Files, DateTime Modified, string Advice, int Skipped = 0);
public record ScanSettings(string[] Projects, string[] Protected, int Days = 7);
public record Snapshot(DateTime Time, int Days, long Total, long Recommended, int Files, string Scope);

public sealed partial class Cleaner
{
    public ScanSettings Settings { get; private set; } = new([], []);
    private bool Protected(string path) => Settings.Protected.Any(p => Inside(path,p)) || Inside(path,DataFolder);
    public static bool Inside(string path, string folder) => Paths.Equals(path,folder) ||
        path.StartsWith(Path.EndsInDirectorySeparator(folder) ? folder : folder + "\\", StringComparison.OrdinalIgnoreCase);
    public void LoadSettings()
    {
        if(File.Exists(ProfileFile)) SetProfiles(ReadProfiles(ProfileFile),false);
        var path = Path.Combine(DataFolder,"settings.json");
        if (File.Exists(path)) Configure(JsonSerializer.Deserialize<ScanSettings>(File.ReadAllBytes(path)) ?? throw new InvalidDataException(), false);
    }
    public void Configure(ScanSettings settings, bool save = true)
    {
        static string[] Normalize(string[] dirs) => dirs.Select(x =>
        {
            if (!Path.IsPathFullyQualified(x) || x.Length < 3 || x[1] != ':') throw new InvalidDataException("只支持本机目录");
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(x));
        }).Distinct(Paths).ToArray();
        var next = new ScanSettings(Normalize(settings.Projects),Normalize(settings.Protected),settings.Days);
        if (next.Projects.Any(x => x.Length <= 3) || next.Days is < 1 or > 3650) throw new InvalidDataException("请选择具体项目或项目的父目录");
        if (save)
        {
            EnsureLocal(DataFolder);
            var path = Path.Combine(DataFolder,"settings.json");
            var temp = path + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(next));
            File.Move(temp,path,true);
        }
        Settings = next;
    }
    public Snapshot[] SaveSnapshot(ScanResult scan, int days)
    {
        EnsureLocal(DataFolder);
        var path = Path.Combine(DataFolder,"scans.json");
        var history = File.Exists(path) ? JsonSerializer.Deserialize<Snapshot[]>(File.ReadAllBytes(path)) ?? [] : [];
        string scope = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { Settings=Settings with { Days = days }, Profiles })));
        var current = new Snapshot(DateTime.Now,days,scan.Files.Sum(f=>f.Size),scan.Files.Where(f=>f.Recommended).Sum(f=>f.Size),scan.Files.Count,scope);
        var all = history.Prepend(current).Take(100).ToArray();
        var temp = path + Guid.NewGuid().ToString("N");
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(all)); File.Move(temp,path,true);
        return all.Where(x=>x.Scope==scope).ToArray();
    }
    private static bool HasRepository(string path)
    {
        for (DirectoryInfo? d = new(path); d != null; d = d.Parent)
        {
            try { File.GetAttributes(Path.Combine(d.FullName,".git")); return true; }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (Exception e) when (IoError(e)) { return true; }
        }
        return false;
    }
    private static readonly Dictionary<string,string> ProjectKinds = new(Paths)
    {
        ["node_modules"]="Node.js 依赖，可能包含本地修改。请先检查锁文件。", [".venv"]="Python 虚拟环境，可能包含未记录依赖。",
        [".next"]="Next.js 构建与部署输出", [".nuxt"]="Nuxt 构建目录", [".gradle"]="Gradle 项目数据", ["target"]="编译输出，可能包含交付物",
        ["build"]="构建输出，可能包含交付物", ["dist"]="分发目录，可能包含唯一交付物", ["bin"]="程序与二进制文件", ["obj"]="中间编译产物",
        ["__pycache__"]="Python 字节码缓存", [".pytest_cache"]="pytest 测试缓存", [".vite"]="Vite 开发缓存", [".turbo"]="Turbo 构建缓存",
        [".mypy_cache"]="mypy 类型检查缓存", [".ruff_cache"]="Ruff 检查缓存", ["coverage"]="测试覆盖率报告"
    };
    internal static readonly string[] TaskPatterns = ["playwright_chromiumdev_profile-*", "playwright-artifacts-*", "codex-artifact-session-*", "codex-agent-*", "zcode-bash-*", "openai-docs-cache", "kiro-log", "qoder-office-*-*", "claude-code-*", "gemini-cli-*", "mcp-server-*", "puppeteer_dev_chrome_profile-*", "codex", "claude", "cline"];
    private List<Finding> Discover(List<Rule> rules, List<Rule> developer, CancellationToken token, IProgress<string>? progress, ref int skipped)
    {
        var findings = new List<Finding>();
        var seen = new HashSet<string>(Paths);
        int errors = 0;
        IEnumerable<DirectoryInfo> Children(string parent)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (Protected(parent) || !Directory.Exists(parent) || !SafeDirectory(parent)) return [];
                return new DirectoryInfo(parent).GetDirectories().Where(x => (x.Attributes & NativeFile.Unsafe)==0 && !Protected(x.FullName)).ToArray();
            }
            catch (Exception e) when (IoError(e)) { errors++; return []; }
        }
        void Measure(Area area, string title, string path, string advice)
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(path) || !seen.Add(path) || Protected(path)) return;
            long bytes = 0; int count = 0, missed = 0;
            DateTime newest = DateTime.MinValue;
            try
            {
                if (!SafeDirectory(path)) return;
                var todo = new Stack<DirectoryInfo>(); todo.Push(new(path));
                while (todo.TryPop(out var dir))
                {
                    try
                    {
                        if ((File.GetAttributes(dir.FullName) & NativeFile.Unsafe) != 0) { missed++; continue; }
                        if (newest < dir.LastWriteTime) newest = dir.LastWriteTime;
                        foreach (var item in dir.EnumerateFileSystemInfos())
                        {
                            token.ThrowIfCancellationRequested();
                            if ((item.Attributes & NativeFile.Unsafe)!=0 || Protected(item.FullName)) { missed++; continue; }
                            if (item is DirectoryInfo sub) todo.Push(sub);
                            else if (item is FileInfo file) { bytes += file.Length; count++; if (newest < file.LastWriteTime) newest=file.LastWriteTime; }
                        }
                    }
                    catch (Exception e) when (IoError(e)) { missed++; }
                }
                findings.Add(new(area,title,path,bytes,count,newest,advice,missed));
            }
            catch (Exception e) when (IoError(e)) { errors++; }
        }
        progress?.Report("AI 任务残留");
        foreach (var dir in Children(locations.Temp))
        {
            if (!TaskPatterns.Any(p=>System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(p,dir.Name,true)))
            {
                if (!Regex.IsMatch(dir.Name,@"^(?:\.tmp[a-zA-Z0-9]{6}|tmp[\w-]{8}|scoped_dir[0-9_]+|_MEI[0-9]+)$")) continue;
                int before=findings.Count;
                Measure(Area.Tasks,dir.Name,dir.FullName,"来源未知，包含非缓存内容或子目录，保留整个目录。");
                if (findings.Count==before) continue;
                if (findings[^1].Files==0) { findings.RemoveAt(before); continue; }
                if (ScratchOnly(dir.FullName))
                {
                    findings[^1]=findings[^1] with { Advice="只发现缓存或调试日志。无法核实来源，建议保留备份。" };
                    rules.Add(new("来源待核实的临时缓存",dir.FullName,Category.Shared,"仅限目录内全部文件符合指定缓存或旧日志命名规则的情况。",ScratchFiles,Scratch:true));
                }
                continue;
            }
            string tool = dir.Name.Split('-','_')[0];
            Measure(Area.Tasks,dir.Name,dir.FullName,"按目录名识别来源。图片、文档、脚本和其他成果保留，仅筛选明确的日志和缓存。");
            if (Regex.IsMatch(dir.Name,@"^(codex-agent-|codex-artifact-session-|qoder-office-|playwright-artifacts-|claude-code-|gemini-cli-|mcp-server-)",RegexOptions.IgnoreCase))
                rules.Add(new(tool + " 任务日志",dir.FullName,Category.Temporary,"任务运行输出，仅匹配 stdout、stderr、debug 和工具调用日志。",
                    @"^(?:(?:stdout|stderr|debug|trace)(?:-\d+)?\.log|call_[a-f0-9]{12,64}-(?:stdout|stderr)\.log)$"));
        }
        foreach (var (label,sub) in new[]{("Codex 暂存区",".tmp"),("Codex 命令临时目录","tmp"),("Codex 可视化产物","visualizations"),("Codex 历史会话","sessions"),("Codex 归档会话","archived_sessions")})
            Measure(Area.Tasks,label,Path.Combine(locations.Codex,sub),"可能有插件、会话或用户生成成果，保留全部内容。");
        progress?.Report("开发缓存");
        foreach(var cache in developer)
        {
            int before=findings.Count;
            Measure(Area.Developer,cache.Name,cache.Root,cache.Description);
            if (before!=findings.Count && findings[^1].Files==0) findings.RemoveAt(before);
        }
        foreach(var (name,folder,advice) in new[]{
            ("Bun 共享依赖",LocalPath(CacheVariable("BUN_INSTALL_CACHE_DIR")) ?? Path.Combine(locations.Home,@".bun\install\cache"),"缓存可能与项目硬链接。仅统计，建议通过 Bun 管理。"),
            ("Maven 本地仓库",Path.Combine(locations.Home,@".m2\repository"),"仓库可能包含本机自行发布的制品，保留所有内容。"),
            ("Yarn 共享依赖",Path.Combine(locations.Local,@"Yarn\Cache"),"包含解压后的依赖，建议通过 Yarn 管理。"),
            ("Gradle 依赖缓存",Path.Combine(LocalPath(CacheVariable("GRADLE_USER_HOME")) ?? Path.Combine(locations.Home,".gradle"),@"caches\modules-2"),"共用模块及索引，仅统计。"),
            ("uv 共享缓存",LocalPath(CacheVariable("UV_CACHE_DIR")) ?? Path.Combine(locations.Local,@"uv\cache"),"可能与项目共享包文件，建议使用 uv 管理。"),
            ("node-gyp 头文件",Path.Combine(locations.Local,@"node-gyp\Cache"),"原生模块编译依赖，仅统计。")})
        {
            int before=findings.Count;
            Measure(Area.Developer,name,folder,advice);
            if (before!=findings.Count && findings[^1].Files==0) findings.RemoveAt(before);
        }
        progress?.Report("模型和运行环境");
        foreach (var (app,sub) in new[]{("Ollama",@".ollama\models"),("LM Studio",@".lmstudio\models"),("Hugging Face",@".cache\huggingface\hub"),("ModelScope",@".cache\modelscope\hub")})
        {
            string folder = Path.Combine(locations.Home,sub);
            var children = Children(folder).ToArray();
            if (children.Length == 0 || app == "Ollama") Measure(Area.Models, app, folder, "模型及共享权重，建议通过模型管理器卸载。");
            else foreach (var d in children) Measure(Area.Models,app+" · "+d.Name,d.FullName,"模型文件可能被多个项目共用，只读统计。");
        }
        foreach(var (label,folder) in new[]{("Playwright",Path.Combine(locations.Local,"ms-playwright")),("Codex",Path.Combine(locations.Home,".cache","codex-runtimes")),("pnpm",Path.Combine(locations.Local,"pnpm","store"))})
            foreach (var d in Children(folder)) Measure(Area.Runtime,label+" · "+d.Name,d.FullName,"共享运行环境或依赖存储，直接删除可能中断其他任务。");
        foreach (var bucket in Children(Path.Combine(locations.Codex,"worktrees")))
        {
            if (File.Exists(Path.Combine(bucket.FullName,".git")) || Directory.Exists(Path.Combine(bucket.FullName,".git"))) Worktree(bucket);
            else foreach (var dir in Children(bucket.FullName)) Worktree(dir);
        }
        void Worktree(DirectoryInfo dir)
        {
            string git = Path.Combine(dir.FullName,".git");
            string state = File.Exists(git) ? "关联 Git 工作树" : Directory.Exists(git) ? "独立仓库" : "未找到 Git 标记";
            Measure(Area.Worktrees,dir.Name,dir.FullName,state+"。保留所有文件。可在信任的仓库中手动检查分支、修改和未跟踪文件。");
        }
        var traversed = new HashSet<string>(Paths);
        void Project(string parent, int depth)
        {
            if (depth > 8 || !traversed.Add(parent)) return;
            foreach (var dir in Children(parent))
            {
                if (dir.Name is ".git" or ".svn" or ".hg" or ".idea" or ".vs" or ".vscode") continue;
                if (!ProjectKinds.TryGetValue(dir.Name,out string? purpose))
                {
                    if (File.Exists(Path.Combine(dir.FullName,".git"))) Worktree(dir);
                    else Project(dir.FullName,depth+1);
                    continue;
                }
                string name = Path.GetFileName(parent) + "  /  " + dir.Name;
                bool repo = HasRepository(dir.FullName);
                string? match = dir.Name switch {
                    "__pycache__" => @"^.+\.(?:cpython|pypy)-\d+(?:\.opt-\d+)?\.pyc$",
                    ".pytest_cache" => "^(lastfailed|nodeids|stepwise)$",
                    ".mypy_cache" => @"\.(meta|data)\.json$",
                    ".ruff_cache" => "^[0-9]{10,24}$",
                    ".vite" => @"^.*\.(?:js\.map|js\.map\.gz)$",
                    _ => null };
                string note = repo ? "Git 仓库内文件受保护。" : match == null ? "仅统计，需自行核对。" : "仅将过期且匹配格式的缓存列为需确认项。";
                if (!repo && (dir.Name is ".next" or "node_modules") && File.Exists(Path.Combine(parent,"package.json")))
                {
                    // Restrict frontend cleanup to generated pack files, not deployed JS or npm dependencies.
                    string sub=dir.Name==".next" ? @"cache\webpack" : @".cache\webpack";
                    string webpack=Path.Combine(dir.FullName,sub);
                    if (Directory.Exists(webpack))
                    {
                        note="仅匹配 webpack 生成的过期 pack 文件，需单独确认。";
                        rules.Add(new(name+" · webpack",webpack,Category.Project,note,
                            RelativePattern:@"^[^/]+/(?:index|[0-9]+)\.pack(?:\.gz|\.br)?(?:\.old)?$"));
                    }
                }
                if (dir.Name=="node_modules" && repo && CanRebuild(dir.FullName))
                {
                    note="清单与锁文件已跟踪，依赖目录受 Git 忽略。仅过期且完整的依赖可在确认后清理。";
                    rules.Add(new(name,dir.FullName,Category.Project,"项目依赖将整包移除。可能需要联网重新安装，局部修改请先核对。",Bundle:true));
                }
                Measure(Area.Projects,name,dir.FullName,purpose+"。"+note);
                if (match != null && !repo) rules.Add(new(name,dir.FullName,Category.Project,purpose+"。请核对所属项目和文件后清理。",match));
            }
        }
        foreach (string root in Settings.Projects)
        {
            progress?.Report("项目目录 · "+Path.GetFileName(root));
            if (File.Exists(Path.Combine(root,".git"))) Worktree(new(root));
            else Project(root,0);
        }
        skipped += errors;
        return findings.OrderByDescending(x => x.Bytes).ToList();
    }
}
