using System.Text.RegularExpressions;

namespace Jingyu;

public sealed partial class Cleaner
{
    internal Func<string,string?> CacheVariable { get; set; } = _=>null;
    private static string? LocalPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            string path=Environment.ExpandEnvironmentVariables(value.Trim().Trim('"','\''));
            if (!Path.IsPathFullyQualified(path) || path.Length<4 || path[1]!=':') return null;
            path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return path.Length>3 ? path : null;
        }
        catch (Exception e) when (IoError(e) || e is ArgumentException or NotSupportedException) {return null;}
    }
    private string? ReadSetting(string path,string key)
    {
        try
        {
            var file=new FileInfo(path);
            if (!file.Exists || Protected(path) || !SafeDirectory(file.DirectoryName!) || (file.Attributes & NativeFile.Unsafe)!=0 || file.Length>1048576) return null;
            string? found=null;
            foreach(string line in File.ReadLines(path))
            {
                int pos=line.IndexOf('=');
                if (pos>0 && Paths.Equals(line[..pos].Trim(),key)) found=line[(pos+1)..].Trim();
            }
            return found;
        }
        catch(Exception ex) when (IoError(ex)) {return null;}
    }

    private List<Rule> DeveloperRules(Func<string,string,IEnumerable<string>> folders)
    {
        var p=locations;
        var rules = new List<Rule>();
        const string Download="下载缓存与其他项目共用。清理后可能需要联网重新下载，离线构建前请保留。";
        const string Build="构建工具生成的缓存，清理后下次构建会花更多时间。请先结束构建任务。";
        const string Registry="软件包索引和元数据。清理后，包管理器可能需要重新联网查询。";
        string Local(string sub) => Path.Combine(p.Local,sub);
        string Home(string sub) => Path.Combine(p.Home,sub);
        string? Env(string key) => LocalPath(CacheVariable(key));
        void Add(string name,string path,string description,string relativePattern) =>
            rules.Add(new(name,path,Category.Shared,description,RelativePattern:relativePattern));
        var goEnv=CacheVariable("GOENV");
        string? Go(string name) => CacheVariable(name) ?? (goEnv=="off" ? null : ReadSetting(LocalPath(goEnv) ?? Path.Combine(p.Roaming,@"go\env"),name));
        string goHome=LocalPath(Go("GOPATH")?.Split(';')[0]) ?? Home("go");
        string goMod=LocalPath(Go("GOMODCACHE")) ?? Path.Combine(goHome,@"pkg\mod");
        string goBuild=LocalPath(Go("GOCACHE")) ?? Local("go-build");
        if (Go("GOCACHE")!="off") Add("Go 编译缓存",goBuild,Build,@"^([a-f0-9]{2})/\1[a-f0-9]{62}-[ad]$");
        Add("Go 模块下载",Path.Combine(goMod,@"cache\download"),Download+" 保留解压后的源码、校验信息和锁文件。",
            @"^(?!sumdb/)(?:[^/]+/)+@v/v\d+\.\d+\.\d+[a-z0-9.+_-]*\.zip$");

        string? npmConfig=ReadSetting(Env("NPM_CONFIG_USERCONFIG") ?? Home(".npmrc"),"cache");
        if(npmConfig!=null) npmConfig=npmConfig.Replace("${LOCALAPPDATA}",p.Local,StringComparison.OrdinalIgnoreCase).Replace("${USERPROFILE}",p.Home,StringComparison.OrdinalIgnoreCase);
        var npm=Env("NPM_CONFIG_CACHE") ?? LocalPath(npmConfig) ?? Local("npm-cache");
        Add("npm 下载缓存",Path.Combine(npm,@"_cacache\content-v2"),Download,@"^sha(?:1|256|384|512)/[a-f0-9]{2}/[a-f0-9]{2}/[a-f0-9]{36,124}$");
        Add("npm 索引缓存",Path.Combine(npm,@"_cacache\index-v5"),Registry,@"^[a-f0-9]{2}/[a-f0-9]{2}/[a-f0-9]{60}$");
        Add("npm 安装日志",Path.Combine(npm,"_logs"),"旧安装日志，删除后无法回看对应的排错信息。",@"^[^/]+\.log(?:\.\d+)?$");
        foreach (var dir in folders(Path.Combine(npm,"_npx"),"*"))
        {
            string id=Path.GetFileName(dir);
            if (Regex.IsMatch(id,"^[0-9a-f]{16}$") && File.Exists(Path.Combine(dir,"package.json")) && Directory.Exists(Path.Combine(dir,"node_modules")))
                rules.Add(new("npx 工具包 · "+id[..8],dir,Category.Shared,"MCP 或其他项目可能共用此临时工具包。请先退出工具，整包清理后需联网重装。",Bundle:true));
        }
        Add("pnpm 索引缓存",Env("PNPM_CACHE_DIR") ?? Local("pnpm-cache"),Registry,
            @"^(?:v\d+/)?metadata(?:-full)?/[^/]+/(?:[^/]+/)*[^/]+\.jsonl?$");
        Add("Yarn 下载缓存",Env("YARN_CACHE_FOLDER") ?? Home(@".yarn\berry\cache"),Download,@"^[^/]+-(?:npm|patch)-[^/]+-[a-z0-9]{8,}\.zip$");
        Add("Electron 下载缓存",Env("ELECTRON_CACHE") ?? Local(@"electron\Cache"),Download,@"^(?:[a-f0-9]{32,64}/)?electron-v[\d.]+-win32-(?:x64|arm64|ia32)\.zip$");
        string pip=Env("PIP_CACHE_DIR") ?? Local(@"pip\cache");
        foreach (string sub in new[]{"http-v2","http"})
            Add("pip 下载缓存",Path.Combine(pip,sub),Download,@"^(?:[a-f0-9]/){5}[a-f0-9]{56,64}(?:\.body)?$");
        Add("pip 构建的 wheel",Path.Combine(pip,"wheels"),Build,@"^(?:[a-f0-9]{2}/){3}[a-f0-9]{32,64}/[^/]+\.whl$");
        Add("Poetry 下载缓存",Path.Combine(Env("POETRY_CACHE_DIR") ?? Local(@"pypoetry\Cache"),"artifacts"),Download,@"^(?:[a-f0-9]{2}/){3}[a-f0-9]+/[^/]+\.(?:whl|tar\.gz|zip)$");
        Add("Cargo 下载缓存",Path.Combine(Env("CARGO_HOME") ?? Home(".cargo"),@"registry\cache"),Download,@"^[^/]+-[0-9a-f]{16}/[^/]+-\d+\.\d+\.\d+[^/]*\.crate$");
        Add("NuGet 下载缓存",Env("NUGET_HTTP_CACHE_PATH") ?? Local(@"NuGet\v3-cache"),Download,@"^[^/]+/(?:list_|nupkg_|vuln_|repository_signatures_)[^/]+\.dat$");
        string gradle=Env("GRADLE_USER_HOME") ?? Home(".gradle");
        foreach (var dir in folders(Path.Combine(gradle,"caches"),"build-cache-*"))
            if (Regex.IsMatch(Path.GetFileName(dir),@"^build-cache-\d+$")) Add("Gradle 构建缓存",dir,Build,@"^[a-f0-9]{32,64}$");
        Add("Gradle 分发包",Path.Combine(gradle,@"wrapper\dists"),Download,@"^gradle-[\d.]+-(?:bin|all)/[0-9a-z]+/gradle-[\d.]+-(?:bin|all)\.zip$");
        return rules;
    }
}
