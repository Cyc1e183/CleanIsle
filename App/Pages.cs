using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Jingyu;
public partial class MainWindow
{
    private record Entry(string Name, string Note, string Value, string Caption, string Location, object? Source = null, long Eligible = 0);
    private string page = "Clean";
    private Snapshot[] snapshots = [];
    private SpaceNode? inventory;
    private readonly List<Entry> entries = [];
    private bool recoveryBusy;
    private int revision;
    private bool candidatesOnly,withFiles;
    private CancellationTokenSource? overviewScan;
    private void InitPages()
    {
        string[] icons = ["\uE74D","\uE9D2","\uECA5","\uE71D","\uE8C8","\uE8B7","\uE896","\uE950","\uE943","\uE8CE","\uE7B8","\uE7F8","\uE777","\uE9D5","\uE713"];
        int i = 0;
        foreach (var b in Navigation.Children.OfType<Button>())
        {
            var label = b.Content.ToString()!;
            b.ToolTip = label;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0,2,0,2);
            b.Padding = new Thickness(13,7,8,7);
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(new TextBlock { Text=icons[i++],Style=(Style)FindResource("Symbol"),Margin=new Thickness(0,0,11,0) });
            panel.Children.Add(new TextBlock { Text=label }); b.Content = panel;
        }
        SetNav();
    }
    private void SetNav()
    {
        foreach(var b in Navigation.Children.OfType<Button>())
        {
            bool active = (string?)b.Tag == page;
            b.Background = active ? Display.Color("#E1F4ED") : Brushes.Transparent;
            b.Foreground = (Brush)FindResource(active ? "Green" : "Dim");
            b.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
        CleanPage.Visibility = page=="Clean" ? Visibility.Visible : Visibility.Collapsed;
        Explore.Visibility = page=="Clean" ? Visibility.Collapsed : Visibility.Visible;
    }
    private void NavigatePage(object sender,RoutedEventArgs e) => ShowPage((string)((Button)sender).Tag);
    private Button ActionButton(Panel panel,string text,Action click, bool primary=false)
    {
        var b = new Button { Content=text,Margin=new Thickness(7,0,0,0),Padding=new Thickness(13,9,13,9) };
        if (primary) b.Style=(Style)FindResource("Primary");
        else { b.Background=Brushes.White; b.BorderBrush=(Brush)FindResource("Line"); }
        b.Click += (_,_)=>click(); panel.Children.Add(b); return b;
    }
    private async void ShowPage(string target)
    {
        int current = ++revision;
        overviewScan?.Cancel(); overviewScan=null;
        candidatesOnly=withFiles=false;
        page=target; SetNav();
        if (page=="Clean") return;
        PageTitle.Text=Navigation.Children.OfType<Button>().First(b=>(string?)b.Tag==page).ToolTip.ToString();
        Query.Clear(); PageActions.Children.Clear(); RowActions.Children.Clear(); entries.Clear(); Entries.ItemsSource=null;
        PageSummary.Text=PathLabel.Text=PageHint.Text="";
        NoEntries.Text="正在统计…";
        RefreshPage.Visibility=target is "Settings" or "Vault" or "Rules" ? Visibility.Collapsed : Visibility.Visible;
        try
        {
            if(target=="Rules") RuleActions();
            else if (target=="Settings")
            {
                PageHint.Text="添加项目或项目父目录，最多向下查找 8 层。保护目录将从扫描和清理中排除。修改后立即保存在本机并重新扫描。";
                ActionButton(PageActions,"添加项目目录",()=>AddRoot(false),true);
                ActionButton(PageActions,"保护目录",()=>AddRoot(true));
                foreach(var root in cleaner.Settings.Projects) entries.Add(new("项目扫描目录",root,"项目",Directory.Exists(root)?"已配置":"目录不可用",root,false));
                foreach(var root in cleaner.Settings.Protected) entries.Add(new("永久保护目录",root,"已排除","包括子目录",root,true));
                PageSummary.Text=$"默认保留最近 {days} 天 · 可在智能清理页调整";
            }
            else if (target=="Vault")
            {
                PageHint.Text="清理前创建的本地压缩包。还原只写回缺失文件，现有文件不会被覆盖。还原后仍保留备份，移除备份才能释放这部分空间。";
                var batches=cleaner.Backups();
                foreach(var b in batches) entries.Add(new($"{b.Time:yyyy-MM-dd HH:mm:ss}    ·    {b.Count:N0} 个文件",b.Summary,Display.Size(b.Stored),"原始大小  "+Display.Size(b.Original),b.Summary,b));
                PageSummary.Text=$"{batches.Length} 份备份  ·  占用 {Display.Size(batches.Sum(b=>b.Stored))}";
            }
            else if (report==null)
            {
                PageHint.Text="请完成一次扫描后再查看。";
            }
            else if(target=="Agents") ShowCoverage(report);
            else if(target=="Duplicates")
            {
                await ShowAudit(report,current);
                if (current!=revision) return;
            }
            else if (target=="Overview")
            {
                PageHint.Text="正在统计应用占用和磁盘剩余空间…";
                var data=report;
                using var source=new CancellationTokenSource();
                overviewScan=source;
                SpaceNode overview;
                try { overview=inventory ?? await Task.Run(()=>cleaner.Inventory(data,source.Token)); }
                finally { if (overviewScan==source) overviewScan=null; }
                if (current!=revision || data!=report) return;
                inventory=overview;
                PageHint.Text=$"已识别目录占用 {Display.Size(overview.Bytes)}    ·    可清理 {Display.Size(data.Files.Sum(f=>f.Size))}    ·    推荐 {Display.Size(data.Files.Where(f=>f.Recommended).Sum(f=>f.Size))}    ·    按文件长度估算";
                var tools=overview.Children.OrderByDescending(x=>x.Bytes).Select(n=>new Entry(n.Name,$"{n.Files:N0} 个文件    ·    跳过 {n.Skipped} 项",Display.Size(n.Bytes),"可清理  "+Display.Size(n.Eligible),n.Path,n)).ToArray();
                var disks=new List<Entry>();
                foreach(var d in DriveInfo.GetDrives().Where(x=>x.DriveType==DriveType.Fixed && x.IsReady))
                {
                    try { disks.Add(new(d.Name + "    "+d.VolumeLabel,$"容量 {Display.Size(d.TotalSize)}   ·   可用 {Display.Size(d.AvailableFreeSpace)}",$"{1-(double)d.AvailableFreeSpace/d.TotalSize:P1}","已使用",d.Name)); }
                    catch (IOException) { }
                }
                void Tab(IEnumerable<Entry> data,string summary="")
                {
                    entries.Clear();entries.AddRange(data);Query.Clear();FilterEntries(); PageSummary.Text=summary;
                }
                ActionButton(PageActions,"工具占用",()=>Tab(tools));
                ActionButton(PageActions,"本机磁盘",()=>Tab(disks));
                ActionButton(PageActions,"扫描趋势",()=>{
                    string summary="";
                    if (snapshots.Length>=2)
                    {
                        long delta=snapshots[0].Total-snapshots[1].Total;
                        summary=delta==0 ? "与上次相比，候选文件总大小未变" : $"候选文件总大小比上次{(delta<0?"减少":"增加")} {Display.Size(Math.Abs(delta))}";
                    }
                    Tab(snapshots.Select(s=>new Entry($"{s.Time:yyyy-MM-dd HH:mm:ss}",$"同一范围 · 保留 {s.Days} 天 · {s.Files:N0} 个文件",Display.Size(s.Total),"推荐  "+Display.Size(s.Recommended),"")),summary);
                });
                entries.AddRange(tools);
            }
            else if (target=="Updates")
            {
                PageHint.Text=$"核对安装包和已安装版本。保留最近 {days} 天的文件，已核实的近期副本可单独处理。待安装包和更新记录仅供查看。";
                foreach(var u in report.Updates)
                {
                    string installed=u.Installed==null ? "未确认已安装版本" : "已安装 "+u.Installed;
                    string label=u.Metadata ? u.App : $"{u.App}    {u.Version}";
                    string note=installed+"    ·    "+(u.Metadata ? "未发现完整安装包" : Path.GetFileName(u.Path));
                    entries.Add(new(label,note,Display.Size(u.Bytes),u.Status,u.Path,u,u.File!=null && !u.Recent ? u.Bytes : 0));
                }
                Button? toggle=null;
                toggle=ActionButton(PageActions,"只看可清理项",()=>{ candidatesOnly=!candidatesOnly; toggle!.Content=candidatesOnly?"显示全部":"只看可清理项"; FilterEntries(); });
            }
            else if (Enum.TryParse<Area>(target,out var area))
            {
                PageHint.Text=area switch {
                    Area.Tasks=>"按工具目录名定位任务残留，包含临时浏览器、命令输出和文档处理目录。仅明确识别的旧缓存与日志可进入清理。",
                    Area.Developer=>"按工具区分构建产物、下载包和索引。请先结束构建和安装任务。清理后可能需要重新编译或联网下载，共用依赖仅统计。",
                    Area.Projects=>"按项目列出依赖、环境、构建输出和开发缓存。只有匹配规则的旧缓存和通过 Git、锁文件检查的整包依赖可在确认后清理。",
                    Area.Worktrees=>"识别 Codex 工作树与项目目录中的 Git 工作树。默认只统计，手动检查分支、已修改和未跟踪文件。",
                    Area.Models=>"统计常见模型目录。多个模型可能共享权重，建议通过原工具卸载。",
                    _=>"浏览器、工具运行时和依赖存储可能供多个项目使用。这里只读统计，不从磁盘直接删除。" };
                if(area==Area.Developer)
                {
                    Button? ageButton=null;
                    ageButton=ActionButton(PageActions,$"保留最近 {days} 天",()=>AgeClick(ageButton!,new RoutedEventArgs()));
                    ageButton.ToolTip="修改全局保留天数并重新扫描";
                }
                if (area is Area.Projects or Area.Worktrees) ActionButton(PageActions,"添加项目目录",()=>AddRoot(false),true);
                if (area is Area.Projects or Area.Tasks or Area.Developer)
                {
                    Button? filterButton=null;
                    filterButton=ActionButton(PageActions,"只看可清理项",()=>{
                        candidatesOnly=!candidatesOnly; filterButton!.Content=candidatesOnly ? "显示全部" : "只看可清理项"; FilterEntries();
                    });
                }
                if (area==Area.Tasks)
                {
                    Button? hideButton=null;
                    hideButton=ActionButton(PageActions,"隐藏空目录",()=>{withFiles=!withFiles; hideButton!.Content=withFiles?"显示空目录":"隐藏空目录"; FilterEntries();});
                }
                var list=report.Findings.Where(f=>f.Area==area).ToArray();
                var totals = new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
                var targets = list.Select(f=>f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach(var candidate in report.Files)
                {
                    for(var dir=Path.GetDirectoryName(candidate.Path);dir!=null;dir=Path.GetDirectoryName(dir))
                        if (targets.Contains(dir)) { totals[dir]=totals.GetValueOrDefault(dir)+candidate.Size; break; }
                }
                foreach (var f in list)
                {
                    var eligible=totals.GetValueOrDefault(f.Path);
                    var item=report.IncompleteBundles.Contains(f.Path) ? f with { Advice="存在链接、受保护项或无法完整检查的文件，已保留整包。硬链接可能导致占用统计偏大。" } : f;
                    string age = f.Modified==DateTime.MinValue ? "时间未知" : f.Modified.ToString("yyyy-MM-dd");
                    entries.Add(new(f.Name,$"{age}    ·    {f.Files:N0} 个文件    ·    {item.Advice}",Display.Size(f.Bytes),eligible>0 ? "可复核  "+Display.Size(eligible) : report.RecentRoots.Contains(f.Path) ? "保留期内" : "仅统计",f.Path,item,eligible));
                }
            }
            FilterEntries();
        }
        catch (Exception e) { if (current==revision) NoEntries.Text="读取失败  ·  "+e.Message; }
    }
    private void QueryChanged(object sender,TextChangedEventArgs e) { if (Entries!=null) FilterEntries(); }
    private void FilterEntries()
    {
        QueryHint.Visibility=Query.Text.Length==0 ? Visibility.Visible:Visibility.Hidden;
        var values=entries.Where(x=>(!candidatesOnly || x.Eligible>0) && (!withFiles || x.Source is not Finding {Files:0}) &&
            (x.Name+x.Location+x.Note).Contains(Query.Text,StringComparison.OrdinalIgnoreCase)).ToArray();
        if (Enum.TryParse<Area>(page,out _))
        {
            long total=values.Sum(x=>(x.Source as Finding)?.Bytes ?? 0), eligible=values.Sum(x=>x.Eligible);
            PageSummary.Text=$"{values.Length:N0} 项  ·  占用 {Display.Size(total)}"+(eligible>0?$"  ·  可复核 {Display.Size(eligible)}  ·  保留 {Display.Size(Math.Max(0,total-eligible))}":"  ·  仅统计");
        }
        if(page=="Agents")
        {
            var matching=values.Select(v=>v.Source).OfType<Coverage>().ToArray();
            PageSummary.Text=$"{matching.Select(x=>x.Name).Distinct().Count()} 个来源   ·   {matching.Length} 个位置   ·   可复核 {Display.Size(matching.Sum(x=>x.Eligible))}";
        }
        if(page=="Updates")
        {
            var packages=values.Select(x=>x.Source).OfType<UpdateItem>().Where(x=>!x.Metadata).ToArray();
            PageSummary.Text=$"{packages.Length} 个安装包  ·  占用 {Display.Size(packages.Sum(x=>x.Bytes))}  ·  保留期外可复核 {Display.Size(values.Sum(x=>x.Eligible))}";
        }
        Entries.ItemsSource=values;
        NoEntries.Text=values.Length>0 ? "" : Query.Text!="" || candidatesOnly || withFiles ? "没有匹配项" : page switch { "Duplicates"=>"未发现至少 1 MiB 的重复内容或多路径硬链接", "Rules"=>"还没有自定义规则。可添加便携版应用的数据目录。", "Settings"=>"尚未添加自定义目录", "Projects"=>"未发现项目缓存，点击右上方添加项目目录", "Vault"=>"暂无恢复包", "Updates"=>"未在已知更新目录中发现安装包或记录", _=>"本次扫描未发现相关目录" };
        if (values.Length>0) { Entries.SelectedIndex=0; Entries.ScrollIntoView(values[0]); }
    }
    private void EntryChanged(object sender,SelectionChangedEventArgs e)
    {
        RowActions.Children.Clear(); PathLabel.Text="";
        if (Entries.SelectedItem is not Entry entry) return;
        PathLabel.Text=entry.Location;
        if(entry.Source is Coverage coverage)
        {
            PathLabel.Text=coverage.Path+"\n"+coverage.Detail;
            if(coverage.Eligible>0)ActionButton(RowActions,"核对缓存",()=>ReviewAgent(coverage),true);
        }
        if(entry.Source is CopySet copies)
        {
            ActionButton(RowActions,"核对路径",()=>Dialog(copies.Linked?"同一文件的多个路径":"相同内容的独立副本",string.Join("\n\n",copies.Paths)+(copies.Linked?"":"\n\nSHA-256  "+copies.Digest)),true);
        }
        if(entry.Source is ProfileRule profile) ActionButton(RowActions,"移除规则",()=>RemoveProfile(profile));
        if(entry.Source is UpdateItem u)
        {
            PathLabel.Text=u.Path+"\n"+u.Reason;
            ActionButton(RowActions,"打开目录",()=>{
                try { Process.Start(new ProcessStartInfo("explorer.exe"){UseShellExecute=false,ArgumentList={u.Metadata?u.Path:Path.GetDirectoryName(u.Path)!}}); }
                catch(Exception ex) { Dialog("无法打开目录",ex.Message); }
            });
            if (u.File is {} package && report is {} scan)
                ActionButton(RowActions,u.Recent?"单独核对近期包":"核对安装包",async ()=>{
                    if(cleaning || report!=scan) return;
                    var single=u.Recent ? scan with { Files=[package] } : scan;
                    await CleanSelection(single,[package],u.Recent);
                },true);
        }
        if (entry.Source is bool protect)
            ActionButton(RowActions,protect?"取消保护":"移除扫描目录",async ()=>{
                var settings=cleaner.Settings;
                if (protect && MessageBox.Show(this,"取消此目录的扫描保护？","净屿",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                await Configure(protect?settings with { Protected=settings.Protected.Except([entry.Location]).ToArray() }:settings with { Projects=settings.Projects.Except([entry.Location]).ToArray() });
            });
        if (entry.Source is RecoveryBatch batch)
        {
            ActionButton(RowActions,"查看文件",async ()=>{
                try
                {
                    var preview=await Task.Run(()=>cleaner.Preview(batch.Id));
                    if (page=="Vault" && IsVisible) new DetailsWindow(preview){ Owner=this }.ShowDialog();
                }
                catch (Exception ex) { if (IsVisible) Dialog("无法查看备份",ex.Message); }
            });
            ActionButton(RowActions,"移除备份",()=>Recover(batch,false));
            ActionButton(RowActions,"还原文件",()=>Recover(batch,true),true);
        }
        if (entry.Source is SpaceNode) ActionButton(RowActions,"打开空间地图",()=>ShowMap(this,new RoutedEventArgs()));
        if (entry.Source is Finding f)
        {
            PathLabel.Text=f.Path+"\n"+f.Advice+(f.Skipped>0?$" 跳过 {f.Skipped} 项。":"");
            if (Directory.Exists(f.Path)) ActionButton(RowActions,"打开目录",()=>{
                try { Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute=false,ArgumentList={f.Path} }); }
                catch(Exception ex) { Dialog("无法打开目录",ex.Message); }
            });
            if (f.Area==Area.Worktrees) ActionButton(RowActions,"检查 Git 状态",async ()=>{
                if (MessageBox.Show(this,"仅对信任的项目运行本机 Git。继续检查此工作树？","检查 Git 状态",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                try { string status=await Cleaner.CheckWorktree(f); if (ReferenceEquals(Entries.SelectedItem,entry)) PathLabel.Text=f.Path+"\n"+status; }
                catch(Exception ex){Dialog("检查失败",ex.Message);}
            },true);
            if (report!=null && entry.Eligible>0) ActionButton(RowActions,"核对缓存",()=>ReviewFolder(f),true);
        }
    }
    private void ReviewFolder(Finding folder)
    {
        var files=report!.Files.Where(f=>Cleaner.Inside(f.Path,folder.Path) && (!f.Bundle || StringComparer.OrdinalIgnoreCase.Equals(f.GroupRoot,folder.Path))).OrderByDescending(f=>f.Size).ToArray();
        if (files.Length==0) return;
        var details=new DetailsWindow(new GroupRow(files),chosen){Owner=this};
        if (details.ShowDialog()!=true) return;
        chosen.ExceptWith(files); chosen.UnionWith(details.Selection); UpdateSelection(); ChooseFilter(0); ShowPage("Clean");
    }
    private async void AddRoot(bool protect)
    {
        var dialog = new OpenFolderDialog { Title=protect?"选择保护目录":"选择项目或项目父目录",Multiselect=true };
        if (!protect)
        {
            for (var d=new DirectoryInfo(AppContext.BaseDirectory);d!=null;d=d.Parent)
                if (d.Name is "Development" or "Projects" or "Workspace" or "Code") { dialog.InitialDirectory=d.FullName; break; }
        }
        if (dialog.ShowDialog(this)!=true) return;
        var settings=cleaner.Settings;
        await Configure(protect?settings with {Protected=[..settings.Protected,..dialog.FolderNames]}:settings with {Projects=[..settings.Projects,..dialog.FolderNames]});
    }
    private async Task Configure(ScanSettings settings)
    {
        try { cleaner.Configure(settings); await Scan(); }
        catch(Exception ex) { Dialog("无法保存扫描范围",ex.Message); }
    }
    private async void Recover(RecoveryBatch batch, bool restore)
    {
        string prompt=restore?"将缺失文件恢复到原位置，已有文件保持不变。继续还原？":"永久移除此压缩备份？此操作无法撤销。";
        if (MessageBox.Show(this,prompt+"\n\n"+batch.Summary,"恢复中心",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
        recoveryBusy=true; Navigation.IsEnabled=Explore.IsEnabled=false;
        try
        {
            if (restore)
            {
                var r=await Task.Run(()=>cleaner.Restore(batch.Id));
                Dialog("还原完成",$"已还原 {r.Removed:N0} 个文件，跳过 {r.Skipped:N0} 个已有或无法写入的文件。备份仍保留在恢复中心。");
            }
            else await Task.Run(()=>cleaner.Purge(batch.Id));
        }
        catch (Exception e) { Dialog("操作未完成",e.Message); }
        finally { recoveryBusy=false; Navigation.IsEnabled=Explore.IsEnabled=true; }
        if (restore) await Scan(); else ShowPage("Vault");
    }
}
