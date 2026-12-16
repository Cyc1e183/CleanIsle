using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Win32;

namespace Jingyu;

public record UpdateItem(string App,string Path,string? Installed,string? Version,long Bytes,string Status,string Reason,
    Candidate? File=null,bool Recent=false,bool Metadata=false);
internal record UpdateIdentity(string App,string Version);

public sealed partial class Cleaner
{
    private static readonly Dictionary<string,string> Updaters = new(Paths)
    {
        ["@zcodedesktop-updater"]="ZCode", ["zcode-updater"]="ZCode",
        ["@deepseek-aidsh-desktop-updater"]="DeepSeek Harness", ["dsh-desktop-updater"]="DeepSeek Harness",
        ["deepseek-harness-updater"]="DeepSeek Harness", ["codex-updater"]="Codex", ["@openaicodex-updater"]="Codex",
        ["qoder-cn-updater"]="Qoder CN", ["qoder-updater"]="Qoder", ["qwen-updater"]="Qwen",
        ["anythingllm-desktop-updater"]="AnythingLLM", ["xyz.chatboxapp.app-updater"]="Chatbox",
        ["cherry-studio-updater"]="Cherry Studio", ["claude-updater"]="Claude", ["cursor-updater"]="Cursor",
        ["windsurf-updater"]="Windsurf", ["trae-updater"]="Trae", ["kiro-updater"]="Kiro"
    };
    private const string VersionText=@"\d+\.\d+\.\d+(?:\.\d+)?(?:-[a-zA-Z0-9.]+)?";
    internal Func<Dictionary<string,string>> InstalledApps {get;set;}=ReadInstalled;
    internal Func<string,string,string?> PackageVersion {get;set;}=ReadPackageVersion;

    private static Dictionary<string,string> ReadInstalled()
    {
        var versions=new Dictionary<string,string>(Paths);
        var ambiguous=new HashSet<string>(Paths);
        void Remember(string app,string? version)
        {
            if (version==null || !Regex.IsMatch(version,"^"+VersionText+"$")) return;
            if (versions.TryGetValue(app,out var previous) && previous!=version) ambiguous.Add(app);
            versions[app]=version;
        }
        var apps=Updaters.Values.Distinct(Paths).OrderByDescending(x=>x.Length).ToArray();
        foreach (var hive in new[]{Registry.CurrentUser,Registry.LocalMachine})
        foreach (string path in new[]{@"Software\Microsoft\Windows\CurrentVersion\Uninstall",@"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"})
        {
            try
            {
                using var uninstall=hive.OpenSubKey(path);
                if(uninstall==null) continue;
                foreach(string key in uninstall.GetSubKeyNames())
                {
                    using var app=uninstall.OpenSubKey(key);
                    if (app?.GetValue("DisplayName") is not string label || app.GetValue("DisplayVersion") is not string version) continue;
                    string? product=apps.FirstOrDefault(name=>Paths.Equals(label,name) || Paths.Equals(label,name+" "+version));
                    if (product!=null) Remember(product,version);
                }
            }
            catch (Exception e) when (IoError(e)) { }
        }
        try
        {
            using var packages=Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages");
            foreach (var key in packages?.GetSubKeyNames() ?? [])
            {
                var m=Regex.Match(key,@"^OpenAI\.Codex_(\d+\.\d+\.\d+\.\d+)_(x64|arm64|x86|neutral)__[a-z0-9]{13}$", RegexOptions.IgnoreCase);
                if (m.Success) Remember("Codex",m.Groups[1].Value);
            }
        }
        catch (Exception e) when (IoError(e)) { }
        foreach(var app in ambiguous) versions.Remove(app);
        return versions;
    }

    private static string? ReadPackageVersion(string app,string path)
    {
        try
        {
            string ext=Path.GetExtension(path).ToLowerInvariant();
            if (ext==".exe")
            {
                var info=FileVersionInfo.GetVersionInfo(path);
                if (!Paths.Equals(info.ProductName,app)) return null;
                return info.ProductVersion?.Trim();
            }
            if (app!="Codex" || ext is not (".msix" or ".appx" or ".msixbundle" or ".appxbundle")) return null;
            using var zip=ZipFile.OpenRead(path);
            var xml=zip.GetEntry(ext.EndsWith("bundle") ? "AppxMetadata/AppxBundleManifest.xml" : "AppxManifest.xml");
            if(xml==null || xml.Length>1024*1024) return null;
            using var stream=xml.Open();
            using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=1024*1024});
            while(reader.Read())
                if (reader.NodeType==XmlNodeType.Element && reader.LocalName=="Identity" && reader.Depth==1)
                    return Paths.Equals(reader.GetAttribute("Name"),"OpenAI.Codex") ? reader.GetAttribute("Version") : null;
        }
        catch(Exception e) when (IoError(e) || e is InvalidDataException or XmlException or ArgumentException or System.ComponentModel.Win32Exception) { }
        return null;
    }
    private static bool Applied(string? package,string? installed)
    {
        if (package==null || installed==null || !Regex.IsMatch(package,"^"+VersionText+"$")) return false;
        if (package==installed) return true;
        // Pre-release labels are only accepted on an exact match.
        return Version.TryParse(package,out var a) && Version.TryParse(installed,out var b) && a<=b;
    }
    private bool StillApplied(Candidate candidate,Dictionary<string,string> versions)
    {
        var update=candidate.Rule.Update!;
        return versions.TryGetValue(update.App,out var installed) && Applied(update.Version,installed)
            && PackageVersion(update.App,candidate.Path)==update.Version;
    }
    private IEnumerable<(string App,string Root)> UpdateRoots(AgentPlan? plan)
    {
        foreach(var pair in Updaters) yield return (pair.Value,Path.Combine(locations.Local,pair.Key));
        foreach (var path in new[]{@"Codex\updates",@"OpenAI\Codex\updates",@"Codex\primary-download"})
            yield return ("Codex",Path.Combine(locations.Local,path));
        yield return ("Codex",Path.Combine(locations.Roaming,@"Codex\web\Codex\windows-updates"));
        yield return ("Codex",Path.Combine(locations.Codex,"updates"));
        yield return ("ZCode",Path.Combine(locations.Home,@".zcode\v2\updates"));
        yield return ("DeepSeek Harness",Path.Combine(locations.Home,@".dsh\updates"));
        if(plan!=null) foreach (var root in plan.Updates) yield return root;
    }
    private List<UpdateItem> ScanUpdates(AgentPlan plan,long cutoff,List<Candidate> files,CancellationToken token,ref int roots,ref int skipped,ref int recent)
    {
        var installed=InstalledApps();
        var items=new List<UpdateItem>();
        var metadata=new Dictionary<string,(string Path,long Bytes)>(Paths);
        foreach(var (app,root) in UpdateRoots(plan).DistinctBy(u=>u.Root,Paths))
        {
            token.ThrowIfCancellationRequested();
            if (!Directory.Exists(root) || Protected(root)) continue;
            string? current=installed.GetValueOrDefault(app);
            try
            {
                if(!SafeDirectory(root)) {skipped++;continue;}
                roots++;
                var todo=new Stack<(DirectoryInfo Dir,int Depth,bool Reserved)>();
                todo.Push((new(root),0,false));
                while(todo.TryPop(out var state))
                {
                    foreach(var entry in state.Dir.EnumerateFileSystemInfos())
                    {
                        token.ThrowIfCancellationRequested();
                        if (Protected(entry.FullName) || (entry.Attributes & NativeFile.Unsafe)!=0) {skipped++;continue;}
                        if (entry is DirectoryInfo child)
                        {
                            if (state.Depth>=4) continue;
                            bool pending=Regex.IsMatch(child.Name,"^(pending|staging|stage|downloading|in-progress|temp|tmp)$",RegexOptions.IgnoreCase);
                            if (pending || (app=="Codex" && (child.Name=="attempts" || child.Name.StartsWith("OpenAI.Codex_",StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(child.Name,@"^(?:[a-fA-F0-9]{64}|\d+(?:\.\d+){2,3})$"))))
                                todo.Push((child,state.Depth+1,state.Reserved || pending));
                            continue;
                        }
                        if(entry is not FileInfo file || file.Length==0) continue;
                        if(app=="豆包" && file.Name.EndsWith("-package",StringComparison.OrdinalIgnoreCase))
                        {
                            items.Add(new(app,file.FullName,current,null,file.Length,"更新器保留","无法从此更新包核实版本，保留给更新器处理。"));
                            continue;
                        }
                        if(!Regex.IsMatch(file.Name,@"\.(exe|msix|msixbundle|appx|appxbundle|nupkg|msi|zip|7z|partial|part|crdownload)$",RegexOptions.IgnoreCase))
                        {
                            if (file.Name=="validator" || file.Extension is ".blockmap" or ".json")
                                metadata[app]=(root,metadata.GetValueOrDefault(app).Bytes+file.Length);
                            continue;
                        }
                        using var h=NativeFile.Open(file.FullName);
                        var stamp=NativeFile.Inspect(h,file.FullName);
                        string? version=stamp==null ? null : PackageVersion(app,file.FullName);
                        bool reserved=state.Reserved || Regex.IsMatch(file.Name,@"^(?:temp-|pending-|uninstall|update\.exe$)|\.(?:partial|part|crdownload)$",RegexOptions.IgnoreCase);
                        bool knownName=Paths.Equals(file.Name,"installer.exe") || file.Name.StartsWith(app,StringComparison.OrdinalIgnoreCase) ||
                            (app=="Codex" && file.Extension.ToLowerInvariant() is ".msix" or ".appx" or ".msixbundle" or ".appxbundle") ||
                            (app=="DeepSeek Harness" && file.Name.StartsWith("dsh-",StringComparison.OrdinalIgnoreCase));
                        string status,reason;
                        Candidate? candidate=null;
                        bool fresh=false;
                        if (reserved) {status="更新器保留"; reason="位于待安装或下载区，保留给更新器处理。";}
                        else if (stamp==null || !knownName || current==null || version==null)
                        {status="未核实";reason="无法确认包身份、已安装版本或文件状态，仅统计。";}
                        else if (!Applied(version,current)) {status="版本待确认";reason="版本较新或预发布标识不一致，保留该包。";}
                        else
                        {
                            fresh=stamp.Value.Created>cutoff || stamp.Value.Modified>cutoff;
                            status=fresh ? "保留期内" : "可复核";
                            reason="安装包版本与已安装版本相同或更早。移除后，后续更新可能需要重新下载完整安装包。";
                            var rule=new Rule(app+" 更新包",state.Dir.FullName,Category.Update,reason,Update:new(app,version));
                            candidate=new(rule,file.FullName,stamp.Value);
                            if(fresh) recent++; else files.Add(candidate);
                        }
                        items.Add(new(app,file.FullName,current,version,file.Length,status,reason,candidate,fresh));
                    }
                }
            }
            catch(Exception e) when (IoError(e)) { skipped++; }
        }
        foreach(var (app,info) in metadata)
            if (!items.Any(x=>x.App==app)) items.Add(new(app,info.Path,installed.GetValueOrDefault(app),null,info.Bytes,"仅更新记录","仅发现校验数据或更新记录，没有完整安装包。",Metadata:true));
        return items.OrderByDescending(i=>i.File!=null).ThenByDescending(i=>i.Bytes).ToList();
    }
}
