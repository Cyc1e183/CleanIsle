using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Jingyu;
public partial class DetailsWindow : Window
{
    public class Item(Candidate file, bool chosen)
    {
        public Candidate File { get; } = file;
        public bool Chosen { get; set; } = chosen;
        public string Operation {get;set;} = "";
        public string FileName => Path.GetFileName(File.Path);
        public string SizeText => Display.Size(File.Size);
    }
    private readonly Item[] items=[];
    private readonly bool preview;
    public class Archived(Cleaner.PreviewItem file)
    {
        public Cleaner.PreviewItem File {get;}=file;
        public string SizeText=>Display.Size(File.Size);
        public string FileName=>Path.GetFileName(File.Path);
    }
    public DetailsWindow(Cleaner.PreviewItem[] contents)
    {
        InitializeComponent(); preview=true;
        Title="恢复包清单";NameLabel.Text=$"共 {contents.Length:N0} 个文件  ·  {Display.Size(contents.Sum(x=>x.Size))}";
        Hint.Text="选择文件查看原始路径。恢复时会跳过已存在或受保护的文件。";
        Apply.Visibility=Pick.Visibility=Unpick.Visibility=Checks.Visibility=Visibility.Collapsed;
        CloseButton.Content="关闭";
        Table.ItemsSource=contents.OrderByDescending(f=>f.Size).Select(f=>new Archived(f)).ToArray();
        Table.SelectedIndex=0; Refresh();
    }
    private readonly bool bundle;
    public IEnumerable<Candidate> Selection => items.Where(x => x.Chosen).Select(x => x.File);
    public DetailsWindow(GroupRow row, HashSet<Candidate> selection)
    {
        InitializeComponent();
        NameLabel.Text = row.Title;
        Hint.Text = row.Description;
        bundle = row.Files[0].Bundle;
        if (bundle)
        {
            Checks.Visibility = Visibility.Collapsed;
            Pick.Content = "选择整包";
            Unpick.Content = "取消整包";
        }
        items = row.Files.Select(f => new Item(f, selection.Contains(f))).ToArray();
        Table.ItemsSource = items;
        Table.SelectedIndex = 0;
        Refresh();
    }
    private readonly bool review;
    public bool Backup => Method.SelectedIndex == 1;
    public bool IncludeSensitive => Consent.IsChecked==true;
    private readonly bool recentPackage;
    private int plannedCount;
    private readonly HashSet<Candidate> excluded=[];
    private readonly HashSet<string> heldSources=new(StringComparer.Ordinal);
    private bool IsHeld(Item row)=>excluded.Contains(row.File) || heldSources.Contains(row.File.Name);
    private sealed record SourceChoice(string Label, Item[] Files)
    {
        public override string ToString()=>Label;
    }
    private SourceChoice? CurrentSource=>SourceFilter.SelectedItem as SourceChoice;
    private bool Filtered=>Search.Text.Length>0 || SourceFilter.SelectedIndex>0;
    private void ToggleFiles(Item[] group)
    {
        if(group.Length==0) return;
        bool retain=group.Any(i=>!excluded.Contains(i.File));
        foreach(var item in group)
        {
            if(retain) excluded.Add(item.File); else excluded.Remove(item.File);
        }
        UpdatePlan();
    }
    private void ToggleSourceClick(object sender,RoutedEventArgs e)
    {
        if(CurrentSource is not {} source || SourceFilter.SelectedIndex<=0 || Search.Text.Length!=0) return;
        string name=source.Files[0].File.Name;
        if(!heldSources.Add(name)) heldSources.Remove(name);
        UpdatePlan();
    }
    private void ToggleFileClick(object sender,RoutedEventArgs e)
    {
        if(Table.SelectedItem is not Item row || heldSources.Contains(row.File.Name)) return;
        ToggleFiles(row.File.Bundle ? items.Where(i=>i.File.GroupRoot==row.File.GroupRoot && i.File.Bundle).ToArray() : [row]);
    }
    private void ResetClick(object sender,RoutedEventArgs e)
    {
        Search.Clear(); SourceFilter.SelectedIndex=0;
    }
    private void FilterChanged(object sender,SelectionChangedEventArgs e)
    {
        if(review && Table.ItemsSource!=null) Filter();
    }
    private void UpdateActions()
    {
        if(!review) return;
        bool showSource=SourceFilter.SelectedIndex>0 && Search.Text.Length==0;
        ToggleSource.Visibility=showSource ? Visibility.Visible : Visibility.Collapsed;
        if(showSource && CurrentSource is {} source)
            ToggleSource.Content=heldSources.Contains(source.Files[0].File.Name) ? "撤销整组保留" : "保留此来源";
        ResetFilter.Visibility=Filtered ? Visibility.Visible : Visibility.Collapsed;
        ToggleFile.Visibility=Table.SelectedItem is Item ? Visibility.Visible : Visibility.Collapsed;
        if(Table.SelectedItem is Item row)
        {
            if (heldSources.Contains(row.File.Name))
            {
                ToggleFile.Content="已保留此来源";
                ToggleFile.IsEnabled=false;
                ToggleFile.ToolTip="选择此来源后，可撤销整组保留。";
                return;
            }
            ToggleFile.Content=(excluded.Contains(row.File)?"撤销保留":"保留")+(row.File.Bundle?"整包":"此文件");
            ToggleFile.IsEnabled=row.Chosen || excluded.Contains(row.File);
            ToggleFile.ToolTip=row.File.Bundle ? "工具包内的文件会一起处理" : row.File.Description;
        }
    }
    private void MethodChanged(object sender,SelectionChangedEventArgs e) => UpdatePlan();
    private void ConsentChanged(object sender,RoutedEventArgs e) => UpdatePlan();
    private void UpdatePlan()
    {
        if (!review || Method.SelectedIndex<0) return;
        bool include=IncludeSensitive, backup=Backup;
        long bytes=0;
        plannedCount=0;
        bool download=false, logs=false, task=false;
        foreach (var item in items)
        {
            var file=item.File;
            item.Chosen=(!file.NeedsConsent || include) && !IsHeld(item);
            item.Operation=!item.Chosen ? "保留" : backup ? "备份后清理" : "永久删除";
            if (!item.Chosen) continue;
            plannedCount++; bytes+=file.Size;
            download |= file.Category is Category.Shared or Category.Update;
            logs |= file.Category==Category.Log || file.Name.Contains("日志");
            task |= file.NeedsConsent;
        }
        if(ConsentPanel.Visibility==Visibility.Visible)
        {
            var sensitive=items.Where(i=>i.File.NeedsConsent && !IsHeld(i)).Select(i=>i.File).ToArray();
            var names=sensitive.Select(f=>f.Category==Category.Project ? (f.Bundle ? "项目依赖" : "项目缓存") : f.AgentRoot!=null ? "自定义或推断目录" : "来源不明的临时文件").Distinct();
            ConsentText.Text=sensitive.Length==0 ? "需要单独确认的文件均已保留。" : $"我已核对，清理{string.Join("、",names)}中的 {sensitive.Length:N0} 个文件（{Display.Size(sensitive.Sum(f=>f.Size))}）";
        }
        NameLabel.Text=$"本次清理 {plannedCount:N0} 个文件  ·  {Display.Size(bytes)}";
        if (items.Length!=plannedCount) NameLabel.Text+=$"    保留 {items.Length-plannedCount:N0} 个";
        string message=backup ? "先压缩到本机，校验后再删除。恢复包会占用空间。" : "不创建备份，不经过回收站，删除后无法还原。";
        if (backup && items.Any(i=>i.Chosen && i.File.Category==Category.Update)) message+=" 安装包压缩后可能几乎不释放空间。";
        if (recentPackage) message+=" 本次仅对此安装包忽略保留天数。";
        if (download) message+=" 下次使用可能需要重新下载。";
        if (logs && !backup) message+=" 删除的日志无法回看。";
        if (task) message+=" 请先确认没有需要保留的本地修改。";
        Hint.Text=plannedCount==0 ? "本次没有待清理的文件。可撤销保留，或核对需要单独确认的项目。" : message;
        Apply.Content=backup ? "备份后清理" : "确认永久删除";
        Apply.Background=backup ? (System.Windows.Media.Brush)FindResource("Green") : Display.Color("#B83434");
        var selectedItem=Table.SelectedItem;
        Table.Items.Refresh();
        if(selectedItem!=null) Table.SelectedItem=selectedItem;
        Refresh();
    }
    public DetailsWindow(Candidate[] selection, bool recentPackage=false)
    {
        InitializeComponent();
        review=true;
        Width=Math.Min(1050,SystemParameters.WorkArea.Width-16);
        Height=Math.Min(690,SystemParameters.WorkArea.Height-16);
        MinWidth=790; MinHeight=500;
        this.recentPackage=recentPackage;
        Title="核对清理清单";
        if(selection.Any(f=>f.NeedsConsent)) ConsentPanel.Visibility=Visibility.Visible;
        Pick.Visibility=Unpick.Visibility=Checks.Visibility=Visibility.Collapsed;
        ActionColumn.Visibility=Visibility.Visible;
        OriginColumn.Visibility=Visibility.Visible;
        FileColumn.Header="文件名（选中查看路径）";
        items=selection.OrderByDescending(f=>f.Size).Select(f=>new Item(f,false)).ToArray();
        Table.ItemsSource=items;
        SourceFilter.Visibility=Visibility.Visible;
        SourceFilter.Items.Add(new SourceChoice($"全部来源  ·  {selection.Length:N0} 个文件",items));
        foreach(var group in items.GroupBy(i=>i.File.Name).OrderByDescending(g=>g.Sum(i=>i.File.Size)))
            SourceFilter.Items.Add(new SourceChoice($"{group.Key}  ·  {Display.Size(group.Sum(i=>i.File.Size))}",group.ToArray()));
        SourceFilter.SelectedIndex=0;
        Method.Visibility=Visibility.Visible;
        Method.SelectedIndex=0;
        Table.SelectedIndex=0;
    }
    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        Placeholder.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        Filter();
    }
    private void Filter()
    {
        var included=SourceFilter.SelectedIndex>0 ? CurrentSource?.Files.ToHashSet() : null;
        var query=Search.Text;
        Table.Items.Filter=x=> x is Item item
            ? (included==null || included.Contains(item)) && (item.File.Path.Contains(query,StringComparison.OrdinalIgnoreCase) || item.File.Name.Contains(query,StringComparison.OrdinalIgnoreCase))
            : ((Archived)x).File.Path.Contains(query,StringComparison.OrdinalIgnoreCase);
        Table.SelectedIndex = Table.Items.Count>0 ? 0 : -1;
        if (Table.SelectedItem!=null) Table.ScrollIntoView(Table.SelectedItem);
        Refresh();
    }
    private void Highlight(object sender, SelectionChangedEventArgs e)
    {
        FullPath.Text = (Table.SelectedItem as Item)?.File.Path ?? (Table.SelectedItem as Archived)?.File.Path ?? "没有匹配的文件";
        UpdateActions();
    }
    private void Refresh()
    {
        if(review)
        {
            UpdateActions();
            bool filtered=Filtered;
            Apply.IsEnabled=!filtered && plannedCount>0;
            Consent.IsEnabled=!filtered && items.Any(i=>i.File.NeedsConsent && !IsHeld(i));
            Summary.Text=filtered ? $"匹配 {Table.Items.Count:N0} 个，清除筛选后确认" : Backup ? "可从恢复中心还原" : "不保留副本";
            return;
        }
        Summary.Text=preview ? $"匹配 {Table.Items.Count:N0} 个文件" : $"匹配 {Table.Items.Count:N0} 个  ·  已选 {items.Count(x=>x.Chosen):N0} 个  /  {Display.Size(Selection.Sum(x=>x.Size))}";
    }
    private void Set(bool state)
    {
        foreach (var item in bundle ? (IEnumerable<Item>)items : Table.Items.Cast<Item>()) item.Chosen = state;
        Table.Items.Refresh();
        Refresh();
    }
    private void FileClick(object sender, RoutedEventArgs e) => Refresh();
    private void PickClick(object sender, RoutedEventArgs e) => Set(true);
    private void UnpickClick(object sender, RoutedEventArgs e) => Set(false);
    private void ApplyClick(object sender,RoutedEventArgs e)
    {
        if (Apply.IsEnabled && (!review || (!Filtered && plannedCount>0))) DialogResult=true;
    }
}
