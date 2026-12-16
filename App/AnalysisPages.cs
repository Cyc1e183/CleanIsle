using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Jingyu;
public partial class MainWindow
{
    private DiskAudit? audit;
    private async Task ShowAudit(ScanResult data,int current)
    {
        PageHint.Text="先按磁盘卷和文件标识合并硬链接，再对大小相同且至少 1 MiB 的文件核对 SHA-256。仅分析扫描范围内的缓存和安装包。";
        NoEntries.Text="正在核对占用和重复内容…";
        using var source=new CancellationTokenSource();
        overviewScan=source;
        try
        {
            var progress=new Progress<string>(s=>{if(overviewScan==source) NoEntries.Text=s;});
            var result=audit ?? await Task.Run(()=>cleaner.Audit(data,source.Token,progress));
            if(current!=revision || source.IsCancellationRequested) return;
            audit=result;
            PageHint.Text=$"缓存和安装包中核对了 {result.Paths:N0} 个路径，合并硬链接后有 {result.PhysicalFiles:N0} 个文件。文件长度合计 {Display.Size(result.Logical)}，磁盘分配 {Display.Size(result.Allocated)}。跳过 {result.Skipped:N0} 项。";
            foreach(var set in result.Copies)
            {
                string name=Path.GetFileName(set.Paths[0]);
                var summary=set.Linked ? "共用一份磁盘数据，移除单个路径通常不会释放空间。" : "独立副本的 SHA-256 相同，可能仍被不同应用使用。";
                entries.Add(new(name,$"{set.Paths.Length} 个路径   ·   单份 {Display.Size(set.FileBytes)}   ·   {summary}",Display.Size(set.Allocated),set.Linked?"硬链接":"内容相同",string.Join("\n",set.Paths),set));
            }
            PageSummary.Text=$"内容比对 ≥ 1 MiB  ·  候选分配 {Display.Size(result.Eligible)}  ·  未扣除恢复包";
        }
        finally { if(overviewScan==source) overviewScan=null; }
    }
    private void ShowCoverage(ScanResult data)
    {
        PageHint.Text="查看各应用的缓存位置和识别依据。容量只统计命中规则的文件，包括保留期内的文件。便携版可手动添加数据目录。";
        ActionButton(PageActions,"添加数据目录",AddProfile,true);
        Button? toggle=null;
        toggle=ActionButton(PageActions,"只看可清理项",()=>{ candidatesOnly=!candidatesOnly; toggle!.Content=candidatesOnly?"显示全部":"只看可清理项";FilterEntries(); });
        foreach(var c in data.Coverage)
        {
            string caption=c.Eligible>0 ? (c.Status=="部分跳过" ? "部分可复核  " : "可复核  ")+Display.Size(c.Eligible) : c.Status;
            entries.Add(new(c.Name,$"{c.Source}   ·   {c.Path}",Display.Size(c.Bytes),caption,c.Path,c,c.Eligible));
        }
    }
    private void ReviewAgent(Coverage c)
    {
        var files=report!.Files.Where(f=>f.AgentRoot==c.Path).OrderByDescending(f=>f.Size).ToArray();
        if(files.Length==0) return;
        var dialog=new DetailsWindow(new GroupRow(files),chosen) {Owner=this,Title=c.Name+" · 核对缓存"};
        dialog.NameLabel.Text=c.Name+" · 核对缓存";
        dialog.Hint.Text="请按路径核对缓存和日志。勾选项目将合并到当前清单，特殊来源的文件需要单独确认。";
        if(dialog.ShowDialog()!=true) return;
        chosen.ExceptWith(files); chosen.UnionWith(dialog.Selection); UpdateSelection(); ChooseFilter(0); ShowPage("Clean");
    }
    private async Task ApplyProfiles(IEnumerable<ProfileRule> profiles)
    {
        cleaner.SetProfiles(profiles);await Scan();
    }
    private async void AddProfile()
    {
        var dialog=new OpenFolderDialog {Title="选择含 Cache、Code Cache 或 Default 的应用数据目录",Multiselect=true};
        if(dialog.ShowDialog(this)!=true)return;
        try { await ApplyProfiles(cleaner.Profiles.Concat(dialog.FolderNames.Select(cleaner.CreateProfile))); }
        catch(Exception e) { Dialog("添加失败",e.Message); }
    }
    private async void ImportProfiles()
    {
        var dialog=new OpenFileDialog{Title="导入应用数据目录规则",Filter="净屿目录规则 (*.json)|*.json"};
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            var profiles=Cleaner.ReadProfiles(dialog.FileName);
            string lines=string.Join("\n",profiles.Take(8).Select(x=>$"{x.Name}   {x.Directory}"));
            if(MessageBox.Show(this,$"合并 {profiles.Length} 条自定义规则并重新扫描？\n\n{lines}"+(profiles.Length>8?"\n…":""),"导入规则",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes)
                await ApplyProfiles(cleaner.Profiles.Concat(profiles));
        }
        catch(Exception e) {Dialog("无法导入规则",e.Message);}
    }
    private void ExportProfiles()
    {
        var dialog=new SaveFileDialog{Title="仅导出自定义应用目录",Filter="净屿目录规则 (*.json)|*.json",FileName="jingyu-profiles.json"};
        if(dialog.ShowDialog(this)!=true)return;
        try { cleaner.ExportProfiles(dialog.FileName); }
        catch(Exception e){Dialog("导出失败",e.Message);}
    }
    private void RuleActions()
    {
        PageHint.Text="应用目录规则仅匹配已知格式的缓存。导入时合并现有规则，移除规则不会删除应用文件。跨电脑使用时请核对自定义盘符。";
        ActionButton(PageActions,"添加目录",AddProfile,true);
        ActionButton(PageActions,"导入规则",ImportProfiles);
        ActionButton(PageActions,"导出规则",ExportProfiles).IsEnabled=cleaner.Profiles.Length>0;
        foreach(var r in cleaner.Profiles) entries.Add(new(r.Name,r.Directory,"应用目录","单独确认",r.Directory,r));
        PageSummary.Text="自定义规则支持 %APPDATA%、%LOCALAPPDATA% 和 %USERPROFILE%";
    }
    private async void RemoveProfile(ProfileRule profile)
    {
        try{await ApplyProfiles(cleaner.Profiles.Except([profile]));}
        catch(Exception e){Dialog("无法移除规则",e.Message);}
    }
}
