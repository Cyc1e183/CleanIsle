using Jingyu;
using System.Diagnostics;
using System.Runtime.InteropServices;

if (args is ["--scan", var days, ..])
{
    var watch = Stopwatch.StartNew();
    var reader = new Cleaner();
    if (args.Length==3) reader.Configure(new([Path.GetFullPath(args[2])],[]),false);
    var summary = reader.Scan(int.Parse(days));
    foreach (var g in summary.Files.GroupBy(x => x.Name).OrderByDescending(g => g.Sum(x => x.Size)))
        Console.WriteLine($"{g.Key,-30} {g.Count(),7} {g.Sum(x => x.Size),13:N0} B");
    Console.WriteLine($"Total {summary.Files.Sum(f => f.Size):N0}, recommended {summary.Files.Where(f => f.Recommended).Sum(f => f.Size):N0}, {summary.Files.Count} files, {summary.Roots} roots, {summary.Skipped} skipped, {summary.Recent} recent, {watch.ElapsedMilliseconds} ms");
    foreach(var item in summary.Updates) Console.WriteLine($"{item.App} {item.Version} / installed {item.Installed} {item.Status} {item.Bytes:N0}");
    foreach(var area in summary.Findings.GroupBy(f=>f.Area)) Console.WriteLine($"{area.Key} {area.Count()} locations, {area.Sum(f=>f.Bytes):N0} B");
    var usage=reader.Audit(summary);
    Console.WriteLine($"Disk: {usage.Allocated:N0} allocated, {usage.Eligible:N0} eligible, {usage.Copies.Length} matches");
    var map = reader.Inventory(summary, default);
    Console.WriteLine($"Inventory: {map.Bytes:N0}, {map.Files} files, {map.Eligible:N0} eligible, {watch.ElapsedMilliseconds} ms total");
    foreach(var app in map.Children.OrderByDescending(x=>x.Bytes).Take(8)) Console.WriteLine($"{app.Name} {app.Bytes:N0}");
    return;
}

var fixtureRoot = Directory.CreateTempSubdirectory("Jingyu-test-");
string root = fixtureRoot.FullName;
string At(string relative) => Path.GetFullPath(Path.Combine(root, relative));
var cleaner = new Cleaner(new(At("home"), At("local"), At("roaming"), At("temp"), At("codex"), At("claude")));
var old = DateTime.UtcNow.AddDays(-20);
string Write(string path, bool age = true)
{
    var p = At(path);
    Directory.CreateDirectory(Path.GetDirectoryName(p)!);
    File.WriteAllText(p, "test");
    if (age) { File.SetCreationTimeUtc(p, old); File.SetLastWriteTimeUtc(p, old); }
    return p;
}
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS  " + name);
}
[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
static extern bool CreateHardLinkW(string name, string target, IntPtr reserved);

var log = Write("codex/log/old.log");
var changed = Write("codex/log/changed.log");
var replaced = Write("codex/log/replaced.log");
var locked = Write("codex/log/locked.log");
var keep = Write("codex/log/keep.log");
var recent = Write("codex/log/recent.log", false);
var sensitive = new[] { "codex/log/private.json", "codex/sessions/history.jsonl", "claude/projects/chat.jsonl", "roaming/Qwen/Network/Cookies",
    "temp/codex-agent-draft/notes.txt", "temp/playwright_chromiumdev_profile-Abc123/Default/History", "local/Packages/OpenAI.Codex_Test/LocalCache/Roaming/Codex/web/Codex/artifact-sessions/exports/design.png" }.Select(x => Write(x)).ToList();
var qwen = Write("roaming/Qwen/Code Cache/js/ab");
var pw = Write("temp/playwright_chromiumdev_profile-Abc123/Default/Cache/data");
var output = Write("temp/zcode-bash-XZ233Y/sess_01/call_1234567812345678-stdout.log");
sensitive.Add(Write("temp/zcode-bash-XZ233Y/sess_01/notes.log"));
var store = Write("local/Packages/OpenAI.Codex_Test/LocalCache/Roaming/Codex/web/Codex/Default/GPUCache/cache");
var external = Write("protected/report.log");
Check(CreateHardLinkW(At("codex/log/link.log"), external, IntPtr.Zero), "hard link fixture");
var junction = At("roaming/Qwen/Cache");
try { Directory.CreateSymbolicLink(junction, At("protected")); }
catch (Exception e) when (e is IOException or UnauthorizedAccessException)
{
    var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
    start.Environment["TEST_LINK"] = junction;
    start.Environment["TEST_TARGET"] = At("protected");
    start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-Command");
    start.ArgumentList.Add("New-Item -ItemType Junction -Path $env:TEST_LINK -Target $env:TEST_TARGET -ErrorAction Stop | Out-Null");
    using var process = Process.Start(start)!; process.WaitForExit();
    Check(process.ExitCode == 0 && Directory.Exists(junction), "directory junction fixture");
}
var scan = cleaner.Scan(7);
Check(scan.Files.Select(x => x.Path).ToHashSet().SetEquals([log, changed, replaced, locked, keep, qwen, pw, store, output]), "allowlist, retention, Store app, no links or personal data");
var inventory = cleaner.Inventory(scan, default);
Check(inventory.Eligible == scan.Files.Sum(f => f.Size) && inventory.Bytes > inventory.Eligible, "map separates protected space and candidates");
Check(scan.Files.Where(f => f.Recommended).Select(f => f.Path).ToHashSet().SetEquals([qwen, pw, store]), "recommendations exclude log output");
Check(cleaner.Scan(30).Files.Count == 0, "30-day cutoff");
File.AppendAllText(changed, "+new");
File.Move(replaced, At("previous.log")); Write("codex/log/replaced.log");
using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
{
    var trace=new CleanupTrace();
    var report = cleaner.Clean(scan, scan.Files.Where(x => x.Path != keep),trace:trace);
    Check(trace.Skipped.Count==3 && trace.Skipped.Single(x=>x.Path==locked).Reason=="文件正在使用" && trace.Skipped.Single(x=>x.Path==changed).Reason.Contains("复核"),"skip detail distinguishes busy files from changed identity");
    Check(report == new CleanResult(5, 20, 3), "only selected, unchanged, unlocked files removed");
}
Check(sensitive.Concat([recent,changed,replaced,locked,keep,external]).All(File.Exists) && new[] {log, qwen, pw, store, output}.All(p => !File.Exists(p)), "protected data remains");
if (Directory.Exists(junction)) Directory.Delete(junction);
var npx = "local/npm-cache/_npx/0123456789abcdef";
string manifest = Write(npx + "/package.json");
string dep = Write(npx + "/node_modules/demo/index.js");
void AgeDirs() { foreach (var d in Directory.GetDirectories(At(npx), "*", SearchOption.AllDirectories).Append(At(npx))) Directory.SetLastWriteTimeUtc(d, old); }
Check(!cleaner.Scan(7).Files.Any(x => x.Bundle), "recent package excluded");
AgeDirs();
scan = cleaner.Scan(7);
var bundle = scan.Files.Where(x => x.Bundle).ToArray();
Check(bundle.Length == 2 && cleaner.Clean(scan, bundle.Take(1)).Removed == 0, "partial package refused");
using (File.Open(dep, FileMode.Open, FileAccess.Read, FileShare.None)) Check(cleaner.Clean(scan, bundle).Removed == 0 && File.Exists(manifest), "busy dependency protects whole package");
var added = Write(npx + "/node_modules/added.txt");
Check(cleaner.Clean(scan, bundle).Removed == 0, "changed package membership refused");
File.Delete(added); AgeDirs();
Check(cleaner.Clean(scan, bundle).Removed == 2 && !Directory.Exists(At(npx)), "remove idle package and empty folders");
var pyc=Write("dev/demo/__pycache__/demo.cpython-312.pyc");
var projectFile=Write("dev/demo/__pycache__/personal.py");
var deliverable=Write("dev/demo/dist/output.exe");
var gitPyc=Write("dev/protected/__pycache__/safe.cpython-312.pyc");
Write("dev/protected/.git/HEAD");
var model=Write("home/.ollama/models/blobs/abc");
var session=Write("codex/worktrees/01/demo/notes.txt");
var unknown=Write("temp/.tmp001122/0123456789abcdef.cache");
var mixed=Write("temp/.tmp123456/debug.log");
Write("temp/.tmp123456/user.txt");
var task=Write("temp/codex-agent-old/debug.log");
var photo=Write("temp/codex-agent-old/output.png");
cleaner.Configure(new([At("dev")],[At("dev/demo/dist")]));
cleaner.LoadSettings();
scan = cleaner.Scan(7);
Check(scan.Findings.Any(x=>x.Area==Area.Models) && scan.Findings.Any(x=>x.Area==Area.Worktrees) && !scan.Findings.Any(x=>x.Path==At("dev/demo/dist")),"model and worktree inventory, persisted exclusions");
Check(!scan.Files.Any(f=>new[]{gitPyc,model,session,photo,projectFile,deliverable,mixed}.Contains(f.Path)),"mixed temp directory, Git, project outputs and personal files protected");
Check(scan.Files.Count(x=>new[]{pyc,task,unknown}.Contains(x.Path) && !x.Recommended)==3,"old task output, scratch and project files need review");
Check(cleaner.Clean(scan,scan.Files.Where(x=>x.Path==pyc || x.Path==unknown)).Removed==0,"sensitive files kept without consent even outside UI");
var toSave=scan.Files.Where(x=>x.Path==pyc || x.Path==unknown || x.Path==task).ToArray();
var backup=cleaner.BackupAndClean(scan,toSave,includeSensitive:true);
Check(backup.Result.Removed==3 && backup.Batch!=null && toSave.All(x=>!File.Exists(x.Path)),"archive, verify and clean");
var batchId=backup.Batch!.Id;
File.WriteAllText(task,"new task");
var restored=cleaner.Restore(batchId);
Check(restored.Removed==2 && restored.Skipped==1 && File.ReadAllText(task)=="new task" && File.ReadAllText(pyc)=="test" && File.ReadAllText(unknown)=="test","restore missing files without overwriting new content");
var archive=Path.Combine(cleaner.DataFolder,"Recovery",batchId+".zip");
File.AppendAllText(archive,"changed");
try {cleaner.Restore(batchId);throw new Exception("corruption accepted");}
catch (InvalidDataException) { Console.WriteLine("PASS  corrupted archive rejected"); }
cleaner.Purge(batchId);
Check(!cleaner.Backups().Any() && !File.Exists(archive),"purge chosen backup only");
var newPyc=Write("dev/new/__pycache__/a.cpython-311.pyc");
scan=cleaner.Scan(7);
Write("dev/new/.git/HEAD");
Check(cleaner.BackupAndClean(scan,scan.Files.Where(f=>f.Path==newPyc),includeSensitive:true).Result.Removed==0 && File.Exists(newPyc),"new Git marker blocks stale cleanup");
var snap=cleaner.SaveSnapshot(scan,7);
Check(snap.Length==1 && cleaner.SaveSnapshot(scan,7).Length==2 && cleaner.SaveSnapshot(scan,30).Length==1,"snapshot scopes and retention");
var project=At("dev/git-app");
Write("dev/git-app/package.json");Write("dev/git-app/package-lock.json");
File.WriteAllText(Write("dev/git-app/.gitignore"),"node_modules/\n");
var module=Write("dev/git-app/node_modules/demo/index.js");
foreach(var dir in new[]{"dev/git-app/node_modules/demo","dev/git-app/node_modules"}) Directory.SetLastWriteTimeUtc(At(dir),old);
void Git(params string[] args)
{
    var start=new ProcessStartInfo("git.exe") { WorkingDirectory=project,UseShellExecute=false,CreateNoWindow=true };
    foreach(var a in new[]{"-c","core.hooksPath=NUL","-c","user.name=Fixture","-c","user.email=fixture@example.invalid","-c","commit.gpgsign=false"}.Concat(args)) start.ArgumentList.Add(a);
    using var process=Process.Start(start)!;process.WaitForExit();if(process.ExitCode!=0)throw new Exception("git fixture failed");
}
Git("init","-q");Git("add","package.json","package-lock.json",".gitignore");Git("commit","-qm","fixture");
scan=cleaner.Scan(7);
var modules=scan.Files.Where(f=>f.Path==module).ToArray();
Check(modules.Length==1 && modules[0].Bundle && modules[0].NeedsConsent,"verified ignored modules eligible as a complete package");
var wtStatus=await Cleaner.CheckWorktree(new Finding(Area.Worktrees,"fixture",project,0,0,DateTime.Now,""));
Check(wtStatus.Contains("未跟踪 0"),"trusted fixture Git status");
Git("add","-f","node_modules/demo/index.js");
Check(cleaner.BackupAndClean(scan,modules,includeSensitive:true).Result.Removed==0 && File.Exists(module) && !cleaner.Scan(7).Files.Any(f=>f.Path==module),"newly tracked dependency protected on recheck");

Git("reset","-q","HEAD","--","node_modules/demo/index.js");
scan=cleaner.Scan(7);
var cleanModules=cleaner.BackupAndClean(scan,scan.Files.Where(f=>f.Path==module),includeSensitive:true);
Check(cleanModules.Result.Removed==1 && !Directory.Exists(At("dev/git-app/node_modules")),"backed-up project package removed as one unit");
Check(cleaner.Restore(cleanModules.Batch!.Id).Removed==1 && File.ReadAllText(module)=="test","recover nested module after removal of empty directories");
var cause=Write("temp/.tmp103789/stderr.log");
scan=cleaner.Scan(7);
Write("temp/.tmp103789/project.docx");
Check(cleaner.BackupAndClean(scan,scan.Files.Where(f=>f.Path==cause),includeSensitive:true).Result.Removed==0 && File.Exists(cause),"new content blocks scratch removal");
var archivedFile=Write("codex/log/torestore.log");
scan=cleaner.Scan(7);
var undo=cleaner.BackupAndClean(scan,scan.Files.Where(f=>f.Path==archivedFile));
cleaner.Configure(new([], [At("codex/log")]),false);
Check(cleaner.Restore(undo.Batch!.Id).Removed==0 && !File.Exists(archivedFile),"newly protected parent blocks restore");
// Test each cache family with lookalike files that must stay outside the plan.
var fixtureLocations=new Locations(At("tools/home"),At("tools/local"),At("tools/roaming"),At("tools/temp"),At("tools/codex"),At("tools/claude"));
var tools=new Cleaner(fixtureLocations);
var goFile=Write($"tools/local/go-build/ab/ab{new string('2',62)}-d");
var goIndex=Write($"tools/local/go-build/72/72{new string('a',62)}-a");
var goDownload=Write("tools/home/go/pkg/mod/cache/download/example.org/mod/@v/v1.2.3.zip");
var npmCache=Write("tools/local/npm-cache/_cacache/content-v2/sha512/ab/cd/"+new string('a',124));
var npmIndex=Write("tools/local/npm-cache/_cacache/index-v5/12/34/"+new string('b',60));
var pnpm=Write("tools/local/pnpm-cache/v12/metadata-full/registry/@group/lib.jsonl");
var gradle=Write("tools/home/.gradle/caches/build-cache-1/"+new string('1',32));
var nuget=Write("tools/local/NuGet/v3-cache/registry/nupkg_sample.dat");
var cargo=Write("tools/home/.cargo/registry/cache/foo-0123456789abcdef/foo-1.0.1.crate");
var pip=Write("tools/local/pip/cache/http-v2/1/2/3/4/5/"+new string('b',56)+".body");
var otherFiles=new[]{"tools/local/go-build/ab/README","tools/local/go-build/ab/01"+new string('f',62)+"-a","tools/home/go/pkg/mod/cache/download/demo/@v/v1.2.3.ziphash","tools/home/go/pkg/mod/cache/download/demo/@v/v1.2.3.lock","tools/home/go/pkg/mod/src/project/main.go","tools/local/npm-cache/_cacache/content-v2/other/"+new string('b',124),"tools/home/.m2/repository/local.jar","tools/home/.gradle/caches/build-cache-1/cache.lock","tools/local/pnpm-cache/lockfile-verified.jsonl","tools/home/.bun/install/cache/project/main.ts"}.Select(x=>Write(x)).ToArray();
var toolScan=tools.Scan(7);
Check(toolScan.Files.Select(x=>x.Path).ToHashSet().SetEquals([goFile,goIndex,goDownload,npmCache,npmIndex,pnpm,gradle,nuget,cargo,pip]),"build and download candidates require matching cache layout");
Check(toolScan.Files.All(f=>!f.Recommended) && tools.Inventory(toolScan,default).Eligible==toolScan.Files.Sum(f=>f.Size),"shared developer caches need review and are counted once");
Check(tools.Scan(30).RecentRoots.Contains(At("tools/local/go-build")),"developer retention shown in UI");
var savedDev=tools.BackupAndClean(toolScan,toolScan.Files);
Check(savedDev.Result.Removed==10 && otherFiles.All(File.Exists) && tools.Restore(savedDev.Batch!.Id).Removed==10,"clear and restore developer caches without touching source, locks or local packages");
var localGo=At("tools/alternate/go");
var localNpm=At("tools/alternate/npm");
File.WriteAllText(Write("tools/roaming/go/env"),$"GOCACHE={localGo}\nGOMODCACHE={At("tools/alternate/mod")}\n");
File.WriteAllText(Write("tools/home/.npmrc"),$"cache={localNpm}\n");
var customGo=Write("tools/alternate/go/ff/"+new string('f',64)+"-a");
var customDownload=Write("tools/alternate/mod/cache/download/priv/pkg/@v/v0.1.0.zip");
var customNpm=Write("tools/alternate/npm/_cacache/index-v5/01/02/"+new string('c',60));
Check(tools.Scan(7).Files.Select(f=>f.Path).ToHashSet().IsSupersetOf([customGo,customDownload,customNpm]),"Go env file and user npmrc support relocated caches");
tools.CacheVariable=k=>k switch { "GOCACHE"=>"off","NPM_CONFIG_CACHE"=>At("tools/no-cache"), _=>null };
Check(!tools.Scan(7).Files.Any(f=>f.Path==customGo||f.Path==customNpm),"environment overrides and GOCACHE=off");
var installedVersions=new Dictionary<string,string>{{"ZCode","4.2.1"},{"DeepSeek Harness","0.2.2-rc.5"},{"Codex","26.1212.4238.0"}};
tools.InstalledApps=()=>installedVersions;
var readVersion=tools.PackageVersion;
tools.PackageVersion=(app,path)=>app switch { "ZCode"=>"4.2.1", "DeepSeek Harness"=>"0.2.2-rc.5", _=>readVersion(app,path) };
var update=Write("tools/local/@zcodedesktop-updater/installer.exe");
var reserved=Write("tools/local/@zcodedesktop-updater/pending/ZCode-4.2.1.exe");
var dsh=Write("tools/local/@deepseek-aidsh-desktop-updater/installer.exe",false);
var storeRoot="tools/local/Packages/OpenAI.Codex_2p2nqsd0c76g0/LocalCache/primary-download/";
string CreateMsix(string name,string identity,string version)
{
    string path=At(storeRoot+name);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    using(var zip=System.IO.Compression.ZipFile.Open(path,System.IO.Compression.ZipArchiveMode.Create))
    {
        using var writer=new StreamWriter(zip.CreateEntry("AppxManifest.xml").Open());
        writer.Write($"<Package><Identity Name='{identity}' Version='{version}'/></Package>");
    }
    File.SetCreationTimeUtc(path,old);File.SetLastWriteTimeUtc(path,old);return path;
}
var applied=CreateMsix("old.msix","OpenAI.Codex","26.1111.1234.0");
var future=CreateMsix("future.msix","OpenAI.Codex","27.1111.1234.0");
var unrelated=CreateMsix("other.msix","Unrelated","1.2.3.4");
toolScan=tools.Scan(7);
Check(toolScan.Files.Where(f=>f.Category==Category.Update).Select(f=>f.Path).ToHashSet().SetEquals([applied,update]),"Codex MSIX identity and version, ZCode cache and pending guards");
Check(toolScan.Updates.Single(i=>i.Path==dsh) is {Recent:true,File:not null} && toolScan.Updates.Single(i=>i.Path==reserved).File==null,"DeepSeek Harness prerelease and recent retention");
installedVersions.Remove("ZCode");
Check(tools.Clean(toolScan,toolScan.Files.Where(f=>f.Path==update)).Removed==0 && File.Exists(update),"version rechecked on cleanup");
var oldUpdate=tools.BackupAndClean(toolScan,toolScan.Files.Where(f=>f.Path==applied));
Check(oldUpdate.Result.Removed==1 && !File.Exists(applied) && File.Exists(reserved) && File.Exists(future) && File.Exists(unrelated) && tools.Restore(oldUpdate.Batch!.Id).Removed==1,"old package backup and restore, other packages untouched");

Write("tools/projects/site/package.json");
var webpack=Write("tools/projects/site/.next/cache/webpack/client-production/1.pack.gz");
var generated=Write("tools/projects/site/node_modules/.cache/webpack/default-development/index.pack");
var outputJs=Write("tools/projects/site/.next/server/index.js");
var dependencyJs=Write("tools/projects/site/node_modules/app/index.js");
tools.Configure(new([At("tools/projects")],[]),false);
var frontend=tools.Scan(7).Files.Where(f=>f.Category==Category.Project).ToArray();
Check(frontend.Select(f=>f.Path).ToHashSet().SetEquals([webpack,generated]) && frontend.All(f=>f.NeedsConsent),"frontend pack caches separated from deployed JS and dependencies");
var autoPaths=new Locations(At("auto/home"),At("auto/local"),At("auto/roaming"),At("auto/temp"),At("auto/codex"),At("auto/claude"));
var auto=new Cleaner(autoPaths);
var sessionCache=Write("auto/roaming/ZCode/session/Partitions/browser/Code Cache/js/1234567890abcdef_0");
var zLog=Write("auto/home/.zcode/cli/log/zcode-2025-10-22.jsonl");
var personal=Write("auto/home/.zcode/cli/log/messages.jsonl");
var dump=Write("auto/local/CrashDumps/ZCode.exe.178.dmp");
var otherDump=Write("auto/local/CrashDumps/explorer.exe.5.dmp");
var vsix=Write("auto/roaming/Code/CachedExtensionVSIXs/github.copilot-1.22.0");
var nonAi=Write("auto/roaming/Code/CachedExtensionVSIXs/user.custom-1.22.0");
var codeCache=Write("auto/local/Packages/OpenAI.Codex_newfamily/LocalCache/Roaming/Codex/web/Codex/Default/Cache/data_0");
var altApp=Write("auto/roaming/Sample-Agent/Cache/Cache_Data/f_00aabb");
Directory.CreateDirectory(At("auto/roaming/Sample-Agent/Code Cache"));
var altDoc=Write("auto/roaming/Sample-Agent/Cache/my-document.pdf");
var savedProfile=Write("auto/roaming/PortableX/Code Cache/js/1234567890abcdef_0");
Directory.CreateDirectory(At("auto/roaming/PortableX/Cache"));
var readyRoot="auto/local/Doubao/User Data/sandbox_runtime/";
string runtimeId=new string('a',32);
var ready=Write(readyRoot+"bases/"+runtimeId+"/.ready");Write(readyRoot+"bases/"+runtimeId+"/base.json");
var runtime=Write(readyRoot+"downloads/"+runtimeId);
var partial=Write(readyRoot+"downloads/"+new string('b',32));
var newAgent=auto.CreateProfile(At("auto/roaming/PortableX"));
Check(newAgent.Directory.StartsWith("%APPDATA%"),"portable user path tokens");
auto.SetProfiles([newAgent,newAgent]);
auto.ExportProfiles(At("portable.json"));
var secondPC=new Cleaner(autoPaths with{ Roaming=At("secondPC/roaming"),Local=At("secondPC/local") });
var otherPCFile=Write("secondPC/roaming/PortableX/Cache/Cache_Data/data_1");
Directory.CreateDirectory(At("secondPC/roaming/PortableX/GPUCache"));
secondPC.SetProfiles(Cleaner.ReadProfiles(At("portable.json")));
Check(secondPC.Scan(7).Files.Any(x=>x.Path==otherPCFile && x.NeedsConsent),"custom rules adapt to another account root");
try { auto.SetProfiles([new("bad",@"%APPDATA%\..\Desktop")]); throw new Exception("traversal accepted"); }
catch(InvalidDataException) { Console.WriteLine("PASS  unsafe rule rejected"); }
auto=new Cleaner(autoPaths);auto.LoadSettings();
var autoScan=auto.Scan(7);
Check(auto.Profiles.Length==1 && autoScan.Files.Select(x=>x.Path).ToHashSet().SetEquals([sessionCache,zLog,dump,vsix,codeCache,altApp,savedProfile,runtime]),"profile, Store family, AI extension, dump and ready runtime rules");
Check(autoScan.Files.Where(f=>f.NeedsConsent).Select(f=>f.Path).ToHashSet().SetEquals([savedProfile,altApp]),"manual and inferred paths require separate consent");
Check(autoScan.Files.Where(f=>f.Path==zLog || f.Path==dump || f.Path==vsix || f.Path==runtime).All(f=>!f.Recommended && !f.NeedsConsent),"known logs, dumps, extensions and ready downloads support direct removal");
File.Delete(ready);
Check(auto.BackupAndClean(autoScan,autoScan.Files.Where(f=>f.Path==runtime)).Result.Removed==0 && File.Exists(runtime),"removed runtime marker invalidates cached package plan");
auto.Configure(new([],[At("auto/roaming/PortableX")]),false);
Check(auto.Scan(7).Coverage.Any(c=>c.Status=="受保护") && auto.Scan(7).Files.All(f=>f.Path!=savedProfile),"excluded application reported without cleanup");
var firstCopy=Write("auto/roaming/ZCode/session/Cache/data_0");
var secondCopy=Write("auto/roaming/ZCode/session/Cache/data_1");
var thirdCopy=Write("auto/roaming/ZCode/session/Cache/data_2");
var bytesForTest=new byte[1048576];
File.WriteAllBytes(firstCopy,bytesForTest);File.WriteAllBytes(secondCopy,bytesForTest);bytesForTest[0]=7;File.WriteAllBytes(thirdCopy,bytesForTest);
var alias=At("auto/roaming/ZCode/session/Cache/data_3");
Check(CreateHardLinkW(alias,firstCopy,IntPtr.Zero),"audit hard link fixture");
var readOnly=auto.Scan(7);
var audit=auto.Audit(readOnly);
Check(audit.Copies.Count(g=>g.Linked)==1 && audit.Copies.Count(g=>!g.Linked)==1 && audit.Copies.All(g=>!g.Paths.Contains(thirdCopy)) && audit.Paths-audit.PhysicalFiles==1 && audit.Allocated>0,"allocation measured, separate content matches and shared hard links");
Check(new[]{personal,otherDump,nonAi,altDoc,partial,alias,firstCopy,secondCopy,thirdCopy}.All(File.Exists),"analysis keeps all unselected data");
var directCache=Write("direct/roaming/Qwen/Cache/data_0");
var special=Write("direct/temp/.tmp201101/debug.log");
var directEngine=new Cleaner(new(At("direct/home"),At("direct/local"),At("direct/roaming"),At("direct/temp"),At("direct/codex"),At("direct/claude")));
var directScan=directEngine.Scan(7);
Check(directScan.Files.Count==2 && directEngine.Clean(directScan,directScan.Files)==new CleanResult(1,4,1) && File.Exists(special) && !File.Exists(directCache) && !Directory.Exists(directEngine.DataFolder),"mixed direct cleanup keeps unconfirmed files and creates no archive");
Check(directEngine.BackupAndClean(directScan,directScan.Files.Where(f=>f.Path==special)).Batch==null && File.Exists(special),"backup mode does not bypass consent");
Check(directEngine.Clean(directScan,directScan.Files.Where(f=>f.Path==special),includeSensitive:true).Removed==1 && !File.Exists(special) && directEngine.Backups().Length==0,"explicit consent allows direct removal without backup");
var stopEngine=new Cleaner(new(At("stop/home"),At("stop/local"),At("stop/roaming"),At("stop/temp"),At("stop/codex"),At("stop/claude")));
var stopFiles=Enumerable.Range(0,260).Select(n=>Write($"stop/roaming/Qwen/Cache/cache-{n}.bin")).ToArray();
var stopScan=stopEngine.Scan(7);
using(var cancelBackup=new CancellationTokenSource())
{
    try { stopEngine.BackupAndClean(stopScan,stopScan.Files,new CancelOnProgress(cancelBackup),cancel:cancelBackup.Token); throw new Exception("backup did not stop"); }
    catch(OperationCanceledException){Check(stopFiles.All(File.Exists) && !stopEngine.Backups().Any() && !Directory.EnumerateFiles(Path.Combine(stopEngine.DataFolder,"Recovery")).Any(),"stopping backup keeps originals and removes partial ZIP");}
}
using(var stopNow=new CancellationTokenSource())
{
    var auditStop=new CleanupTrace();
    var r=stopEngine.Clean(stopScan,stopScan.Files,new CancelOnProgress(stopNow),trace:auditStop,cancel:stopNow.Token);
    Check(auditStop.Stopped && r.Removed==128 && r.Skipped==132 && auditStop.Skipped.Count==132 && stopFiles.Count(File.Exists)==132,"stopping direct cleanup accounts for every remaining path");
}
var cancellation = new CancellationToken(true);
try { cleaner.Scan(7, cancellation); throw new Exception("no cancellation"); }
catch (OperationCanceledException) { Console.WriteLine("PASS  cancel scan"); }
if (Path.GetDirectoryName(root) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
        Path.GetFileName(root).StartsWith("Jingyu-test-") && !fixtureRoot.Attributes.HasFlag(FileAttributes.ReparsePoint)) { foreach (var file in Directory.EnumerateFiles(At("dev/git-app/.git/objects"),"*",SearchOption.AllDirectories)) File.SetAttributes(file,FileAttributes.Normal); Directory.Delete(root, true); }






sealed class CancelOnProgress(CancellationTokenSource source):IProgress<int>
{
    public void Report(int value)=>source.Cancel();
}
