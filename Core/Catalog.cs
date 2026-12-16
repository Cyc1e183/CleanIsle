using System.Text.RegularExpressions;

namespace Jingyu;

internal record Locations(string Home, string Local, string Roaming, string Temp, string Codex, string Claude)
{
    internal static Locations Current()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        static string Config(string key, string fallback) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } s
            && Path.IsPathFullyQualified(s) ? Path.GetFullPath(s) : fallback;
        return new(home, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Path.GetTempPath(),
            Config("CODEX_HOME", Path.Combine(home, ".codex")), Config("CLAUDE_CONFIG_DIR", Path.Combine(home, ".claude")));
    }
}

public enum Category { Application, Log, Temporary, Shared, Project, Update }
internal record Rule(string Name, string Root, Category Category, string Description, string Pattern = ".*", bool Bundle = false, bool Scratch = false, UpdateIdentity? Update = null, string? RelativePattern = null, bool ReviewOnly=false, AgentLocation? Agent=null, bool SandboxDownload=false)
{
    internal bool Allows(FileSystemInfo file) => Regex.IsMatch(
        RelativePattern==null ? file.Name : Path.GetRelativePath(Root,file.FullName).Replace('\\','/'), RelativePattern ?? Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}

internal static class Catalog
{
    private const string LogFiles = @"\.(?:log(?:\.\d+)?|jsonl\.log)(?:\.gz)?$";
    private const string LogHelp = "旧运行日志，清理后无法回看对应的排错记录。";
    private const string AppHelp = "网页、脚本和图形渲染缓存，下次使用时会重新生成。";
    internal static List<Rule> Resolve(Locations p, AgentPlan plan, Func<string, string, IEnumerable<string>> folders)
    {
        List<Rule> rules = [];
        void Add(string title, string root, Category kind, string hint, string pattern = ".*") =>
            rules.Add(new(title, Path.GetFullPath(root), kind, hint, pattern));
        void Logs(string app, string root, string pattern = LogFiles) => Add(app + " 运行日志", root, Category.Log, LogHelp, pattern);
        void Cache(string app, string root, bool temporary = false)
        {
            foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache", "DawnGraphiteCache", "DawnWebGPUCache",
                         "GraphiteDawnCache", "GrShaderCache", "ShaderCache", "GPUPersistentCache" })
                Add(app + (temporary ? " 临时缓存" : " 应用缓存"), Path.Combine(root, sub),
                    temporary ? Category.Temporary : Category.Application, temporary ? "自动化浏览器临时配置中的渲染缓存，不含下载、凭据和浏览记录。" : AppHelp);
        }
        foreach (var agent in plan.Locations)
        {
            string app=agent.Name, root=agent.Path;
            int start=rules.Count;
            if(app=="豆包" && !agent.Custom)
            {
                rules.Add(new("豆包 沙箱下载副本",Path.Combine(root,@"sandbox_runtime\downloads"),Category.Shared,
                    "同名运行环境已就绪，清理后重新安装时可能需要再次下载。保留已解压的运行环境。",RelativePattern:"^[a-f0-9]{32}$",ReviewOnly:true,SandboxDownload:true));
                plan.Updates.Add((app,Path.Combine(root,@"update\update_download")));
            }
            void Profile(string folder)
            {
                if (!Directory.Exists(folder)) return;
                Cache(app,folder);
                if (!agent.Custom)
                {
                    foreach(var kind in new[]{"component_crx_cache","extensions_crx_cache"})
                        rules.Add(new(app+" 组件下载缓存",Path.Combine(folder,kind),Category.Shared,"仅限浏览器组件的哈希命名下载副本，保留已安装的组件。",RelativePattern:"^[a-f0-9]{64}$",ReviewOnly:true));
                    foreach(var sub in new[]{@"Crashpad\reports",@"Crashpad\completed",@"Crashpad\archive"})
                        rules.Add(new(app+" 崩溃转储",Path.Combine(folder,sub),Category.Log,"崩溃诊断转储可能包含内存数据。仅在不再需要排查故障时清理。",RelativePattern:@"^[a-f0-9-]{32,36}\.(?:dmp|minidump)$",ReviewOnly:true));
                }
            }
            foreach(var host in new[]{root,Path.Combine(root,"session"),Path.Combine(root,@"web\Codex")})
            {
                if(!Directory.Exists(host)) continue;
                Profile(host);
                Profile(Path.Combine(host,"Default"));
                if (app=="Codex") Profile(Path.Combine(host,"codex-browser-app"));
                foreach(var sub in folders(host,"Profile *"))
                    if (Regex.IsMatch(Path.GetFileName(sub),"^Profile [0-9]+$")) Profile(sub);
                foreach(var sub in folders(Path.Combine(host,"Partitions"),"*")) Profile(sub);
            }
            if(!agent.Custom)
            {
                Logs(app,Path.Combine(root,"logs"));
                if (agent.Store) Logs(app,Path.GetFullPath(Path.Combine(root,"..","..","Local",app,"Logs")));
            }
            for(int i=start;i<rules.Count;i++)
            {
                var entry=rules[i] with {Agent=agent};
                if(agent.Custom) entry=entry with { ReviewOnly=true, RelativePattern=@"^(?:(?:Cache_Data|js|wasm)/)?(?:[0-9a-f]{16}_[0-9]+|data_[0-3]|f_[0-9a-f]{6,8}|index-dir/the-real-index)$" };
                rules[i]=entry;
            }
        }
        void Residue(string app,string name,string root,string pattern,string hint)
        {
            if(!Directory.Exists(root)) return;
            var agent=new AgentLocation(app,root,"专项规则");
            plan.Locations.Add(agent);
            rules.Add(new(app+" "+name,root,Category.Log,hint,RelativePattern:pattern,ReviewOnly:true,Agent:agent));
        }
        Residue("ZCode","桌面日志",Path.Combine(p.Home,@".zcode\v2\logs"),@"^\d{4}-\d\d-\d\d\.log$",LogHelp);
        Residue("ZCode","命令行日志",Path.Combine(p.Home,@".zcode\cli\log"),@"^zcode-\d{4}-\d\d-\d\d\.jsonl$",LogHelp);
        foreach(var editor in new[]{"Code","Code - Insiders","Cursor","Windsurf","Trae","Kiro"})
            Residue(editor,"AI 扩展下载包",Path.Combine(p.Roaming,editor,"CachedExtensionVSIXs"),@"^(?:openai\.(?:codex-audio|chatgpt)|github\.copilot(?:-chat)?|anthropic\.claude-code|saoudrizwan\.claude-dev|rooveterinaryinc\.roo-cline|tencent-cloud\.coding-copilot|google\.geminicodeassist)-\d+[\d.]+(?:-win32-(?:arm64|x64))?(?:\.vsix)?$","编辑器下载的 AI 插件安装副本。不会清理已安装的插件，离线重装时可能需要重新下载。");
        Residue("Agent","系统崩溃转储",Path.Combine(p.Local,"CrashDumps"),@"^(?:codex|cursor|claude|zcode|deepseek harness|qoder|windsurf|trae|kiro|chatgpt|qwen)\.exe\.\d+\.dmp$","仅识别已知 AI 应用的旧故障转储。保留其他程序的诊断文件。");
        Logs("Codex", Path.Combine(p.Codex, "log"));
        Logs("Codex", Path.Combine(p.Local, "Codex", "Logs"));
        Logs("Claude Code", Path.Combine(p.Claude, "debug"), @"\.(?:txt|log)$");
        Logs("GitHub Copilot", Path.Combine(p.Home, ".copilot", "logs"));
        Logs("Gemini CLI", Path.Combine(p.Home, ".gemini", "logs"));
        Logs("OpenCode", Path.Combine(p.Home, ".local", "share", "opencode", "log"));
        Logs("Kiro CLI", Path.Combine(p.Temp, "kiro-log"));
        foreach (var dir in folders(p.Temp, "playwright_chromiumdev_profile-*"))
        {
            if (!Regex.IsMatch(Path.GetFileName(dir), "^playwright_chromiumdev_profile-[a-zA-Z0-9]{6,16}$")) continue;
            Cache("Playwright", dir, true);
            Cache("Playwright", Path.Combine(dir, "Default"), true);
        }
        foreach (var dir in folders(p.Temp, "zcode-bash-*"))
        {
            if (Regex.IsMatch(Path.GetFileName(dir), "^zcode-bash-[a-zA-Z0-9]{6}$"))
                Add("ZCode 命令临时日志", dir, Category.Temporary,
                    "命令调用产生的旧输出日志。清理后无法再从这些临时文件回看命令输出。", @"^call_[a-f0-9]{16,64}-(?:stdout|stderr)\.log$");
        }
        Add("OpenAI 文档临时缓存", Path.Combine(p.Temp, "openai-docs-cache"), Category.Temporary,
            "工具检索的临时文档副本，下次查询可能需要联网。", @"\.(json|html|md|txt|gz)$");
        return rules;
    }
}
