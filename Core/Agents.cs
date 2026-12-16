using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Jingyu;

internal sealed record AgentDefinition(string Name,string[] Roots,string[]? Store=null,string[]? Aliases=null);
public sealed record ProfileRule(string Name,string Directory);
public sealed record AgentLocation(string Name,string Path,string Source,bool Custom=false,bool Store=false,string? Install=null);
public sealed record Coverage(string Name,string Path,string Source,string Status,string Detail,long Bytes,long Eligible,int Matched=0);
internal sealed record AgentPlan(List<AgentLocation> Locations,List<Coverage> Unavailable,List<(string App,string Root)> Updates);

public sealed partial class Cleaner
{
    private static readonly AgentDefinition[] Definitions=LoadDefinitions();
    private static AgentDefinition[] LoadDefinitions()
    {
        using var stream=typeof(Cleaner).Assembly.GetManifestResourceStream("Jingyu.agents.json")!;
        return JsonSerializer.Deserialize<AgentDefinition[]>(stream)!;
    }
    internal bool UseWindowsDiscovery {get;set;}
    public ProfileRule[] Profiles {get;private set;}=[];
    private static readonly JsonSerializerOptions ProfileJson=new(){ WriteIndented=true, UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow };
    private string ProfileFile=>Path.Combine(DataFolder,"profiles.json");
    private string ResolveProfile(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) throw new InvalidDataException("数据目录不能为空");
        var text=input.Replace("%APPDATA%",locations.Roaming,StringComparison.OrdinalIgnoreCase)
            .Replace("%LOCALAPPDATA%",locations.Local,StringComparison.OrdinalIgnoreCase)
            .Replace("%USERPROFILE%",locations.Home,StringComparison.OrdinalIgnoreCase).Replace('/','\\');
        if(text.Split('\\').Any(s=>s is ".." or ".") || text.Contains('%') || text.IndexOfAny(['*','?','"','|','<','>'])>=0 || text.Skip(2).Contains(':')) throw new InvalidDataException("无效路径或通配符");
        if(text.Length<4 || !char.IsAsciiLetter(text[0]) || text[1]!=':') throw new InvalidDataException("请选择本地固定磁盘中的目录");
        var path=LocalPath(text) ?? throw new InvalidDataException("需指定本地应用数据目录");
        if(new[]{locations.Home,locations.Local,locations.Roaming,locations.Temp,DataFolder,Environment.SystemDirectory}.Any(p=>Inside(p,path)))
            throw new InvalidDataException("请指定具体应用目录，不能使用系统、用户或数据根目录");
        return path;
    }
    public ProfileRule CreateProfile(string path)
    {
        var full=ResolveProfile(path);
        foreach(var (dir,key) in new[]{(locations.Roaming,"%APPDATA%"),(locations.Local,"%LOCALAPPDATA%"),(locations.Home,"%USERPROFILE%")})
            if(Inside(full,dir)) return new(Path.GetFileName(full),key+full[dir.Length..]);
        return new(Path.GetFileName(full),full);
    }
    public void SetProfiles(IEnumerable<ProfileRule> rules,bool save=true)
    {
        var entries=rules.ToArray();
        if(entries.Length>100) throw new InvalidDataException("最多支持 100 条扩展规则");
        foreach(var p in entries)
        {
            if (p==null || string.IsNullOrWhiteSpace(p.Name) || p.Name.Length>80 || p.Name.Any(char.IsControl)) throw new InvalidDataException("应用名称无效");
            ResolveProfile(p.Directory);
        }
        entries=entries.DistinctBy(p=>ResolveProfile(p.Directory),Paths).ToArray();
        if(save)
        {
            EnsureLocal(DataFolder);
            var temp=ProfileFile+Guid.NewGuid().ToString("N");
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(entries,ProfileJson));File.Move(temp,ProfileFile,true);
        }
        Profiles=entries;
    }
    public static ProfileRule[] ReadProfiles(string path)
    {
        if(new FileInfo(path).Length>131072) throw new InvalidDataException("扩展规则文件超过 128 KiB");
        return JsonSerializer.Deserialize<ProfileRule[]>(File.ReadAllBytes(path),ProfileJson) ?? throw new InvalidDataException("无效的扩展规则");
    }
    public void ExportProfiles(string path)=>File.WriteAllBytes(path,JsonSerializer.SerializeToUtf8Bytes(Profiles,ProfileJson));

    private static string? KnownName(string label)
    {
        foreach (var d in Definitions)
            foreach(var name in (d.Aliases??[]).Prepend(d.Name))
                if(Paths.Equals(label,name) || (label.StartsWith(name+" ",StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(label[(name.Length+1)..],@"^v?\d+[\d.\-a-z]+$",RegexOptions.IgnoreCase))) return d.Name;
        return null;
    }
    private Dictionary<string,string> InstallLocations(CancellationToken token)
    {
        var found=new Dictionary<string,string>(Paths);
        if(!UseWindowsDiscovery) return found;
        foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine})
        foreach(var sub in new[]{@"Software\Microsoft\Windows\CurrentVersion\Uninstall",@"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"})
        try
        {
            using var uninstall=hive.OpenSubKey(sub);
            if(uninstall==null) continue;
            foreach(var key in uninstall.GetSubKeyNames())
            {
                token.ThrowIfCancellationRequested();
                using var entry=uninstall.OpenSubKey(key);
                if(entry?.GetValue("DisplayName") is not string label || KnownName(label) is not {} name) continue;
                if(LocalPath(entry.GetValue("InstallLocation") as string) is {} dir) found[name]=dir;
            }
        }
        catch(Exception e) when(IoError(e)) { }
        foreach(var proc in Process.GetProcesses())
        using(proc)
        {
            try
            {
                if(KnownName(proc.ProcessName) is not {} app || found.ContainsKey(app)) continue;
                if(proc.MainModule?.FileName is {} file && LocalPath(Path.GetDirectoryName(file)) is {} dir) found[app]=dir;
            }
            catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException || IoError(e)) { }
        }
        return found;
    }
    private static bool ChromiumProfile(string path) =>
        (Directory.Exists(Path.Combine(path,"Code Cache")) || Directory.Exists(Path.Combine(path,"GPUCache"))) &&
        (Directory.Exists(Path.Combine(path,"Cache")) || File.Exists(Path.Combine(path,"Preferences")) || File.Exists(Path.Combine(path,"Local State")));

    private AgentPlan DetectAgents(Func<string,string,IEnumerable<string>> children,CancellationToken token)
    {
        var plan=new AgentPlan([],[],[]);
        var installed=InstallLocations(token);
        HashSet<string> seen=new(Paths);
        void Probe(string name,string path,string source,bool custom=false,bool store=false,bool required=false)
        {
            token.ThrowIfCancellationRequested();
            string? install=installed.GetValueOrDefault(name);
            void Missing(string status,string detail)=>plan.Unavailable.Add(new(name,path,source,status,detail,0,0));
            try
            {
                if (!seen.Add(path)) return;
                if(Protected(path)) { if(required || Directory.Exists(path)) Missing("受保护","目录在保护范围内，已跳过。"); return; }
                if (!Directory.Exists(path)) { if(required) Missing("目录不可用","未找到目录或无权访问。");return; }
                if(!SafeDirectory(path)) { Missing("已跳过","目录含链接或不在本地固定磁盘。"); return; }
                if(custom && !ChromiumProfile(path) && !ChromiumProfile(Path.Combine(path,"Default")) && !ChromiumProfile(Path.Combine(path,"session")))
                { if(required) Missing("待核实","缺少可识别的应用缓存结构，未授予清理权限。");return; }
                plan.Locations.Add(new(name,path,source,custom,store,install));
            }
            catch(Exception ex) when(IoError(ex)) { Missing("无法访问","检查权限或重定向设置。"); }
        }
        foreach(var d in Definitions)
        {
            foreach(var root in d.Roots)
            {
                var parts=root.Split('/',2);
                Probe(d.Name,Path.Combine(parts[0]=="Local"?locations.Local:locations.Roaming,parts[1].Replace('/','\\')),"应用规则");
            }
            foreach(var prefix in d.Store??[])
            foreach(var dir in children(Path.Combine(locations.Local,"Packages"),prefix+"*"))
            {
                var cache=Path.Combine(dir,"LocalCache");
                Probe(d.Name,Path.Combine(cache,"Roaming",d.Name),"商店应用",store:true);
                if(d.Name=="Codex")
                    foreach(var sub in new[]{"primary-download",@"Roaming\Codex\web\Codex\windows-updates",@"Local\Codex\updates"}) plan.Updates.Add((d.Name,Path.Combine(cache,sub)));
            }
        }
        foreach(var (app,dir) in installed)
        {
            try
            {
                if (Protected(dir) || !Directory.Exists(dir) || !SafeDirectory(dir)) continue;
                foreach(var sub in new[]{"User Data",@"data\user-data",@"data\User Data", "profile"})
                    Probe(app,Path.Combine(dir,sub),"安装位置",custom:true);
                string config=Path.Combine(dir,@"resources\app-update.yml");
                if(File.Exists(config) && !Protected(config) && SafeDirectory(Path.GetDirectoryName(config)!) && (File.GetAttributes(config)&NativeFile.Unsafe)==0 && new FileInfo(config).Length<=65536)
                {
                    foreach(string line in File.ReadLines(config))
                    {
                        var m=Regex.Match(line,"^\\s*updaterCacheDirName:\\s*[\"']?([@a-zA-Z0-9_.-]{2,100}-updater)[\"']?\\s*$");
                        if (m.Success) plan.Updates.Add((app,Path.Combine(locations.Local,m.Groups[1].Value)));
                    }
                }
            }
            catch(Exception e) when(IoError(e)) { }
        }
        foreach(var p in Profiles) Probe(p.Name,ResolveProfile(p.Directory),"自定义规则",custom:true,required:true);
        // Limit speculative discovery to direct AppData children with both name and profile evidence.
        foreach(var root in new[]{locations.Local,locations.Roaming})
        foreach(var dir in children(root,"*"))
        {
            string name=Path.GetFileName(dir);
            if (!Regex.IsMatch(name,@"(?i)(?:codex|deepseek|qoder|zcode|claude|chatgpt|copilot|cursor|windsurf|(?:^|[._ -])(?:ai|llm|agent|chatbot)(?:[._ -]|$))")) continue;
            if(Protected(dir)) continue;
            string agent=KnownName(name)??name;
            Probe(agent,dir,"目录特征",custom:true);
            Probe(agent,Path.Combine(dir,"User Data"),"目录特征",custom:true);
        }
        foreach(var (app,path) in installed)
            if (!plan.Locations.Any(x=>x.Name==app) && !plan.Unavailable.Any(x=>x.Name==app))
                plan.Unavailable.Add(new(app,path,"安装位置","未找到缓存","发现程序，未匹配已知的数据目录。可添加应用数据目录。",0,0));
        return plan;
    }
}
