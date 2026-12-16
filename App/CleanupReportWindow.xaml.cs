using System.Windows;
using System.Windows.Controls;

namespace Jingyu;
public partial class CleanupReportWindow : Window
{
    private sealed record Row(SkippedFile Detail)
    {
        public string Source=>Detail.Source;
        public string Reason=>Detail.Reason;
        public string FileName=>System.IO.Path.GetFileName(Detail.Path);
        public long Size=>Detail.Size;
        public string SizeText=>Display.Size(Size);
    }
    private record ReasonOption(string? Value,int Count)
    {
        public override string ToString()=>$"{Value??"全部跳过项"}  ·  {Count:N0}";
    }
    private readonly Row[] rows;
    public CleanupReportWindow(CleanupTrace trace,string totals,string space)
    {
        InitializeComponent();
        Heading.Text=trace.Stopped?"已停止清理":"清理完成";
        Totals.Text=totals;
        Space.Text=space.Trim().Replace("\n\n","\n");
        rows=trace.Skipped.Select(f=>new Row(f)).ToArray();
        Reasons.Items.Add(new ReasonOption(null,rows.Length));
        foreach (var group in rows.GroupBy(x=>x.Reason).OrderByDescending(g=>g.Count()))
            Reasons.Items.Add(new ReasonOption(group.Key,group.Count()));
        Reasons.SelectedIndex=0;
    }
    private void ReasonChanged(object sender,SelectionChangedEventArgs e)=>Filter();
    private void SearchChanged(object sender,TextChangedEventArgs e)=>Filter();
    private void Filter()
    {
        if(rows==null || Reasons.SelectedItem is not ReasonOption option) return;
        var query=Search.Text.Trim();
        Prompt.Visibility=Search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        var matches=rows.Where(x=>(option.Value==null||x.Reason==option.Value) &&
            (x.Source.Contains(query,StringComparison.OrdinalIgnoreCase)||x.Detail.Path.Contains(query,StringComparison.OrdinalIgnoreCase))).ToArray();
        List.ItemsSource=matches;
        List.SelectedIndex=matches.Length>0?0:-1;
        Count.Text=$"{matches.Length:N0} 个文件  ·  {Display.Size(matches.Sum(x=>x.Size))}  ·  明细仅在本次显示";
    }
    private void Selected(object sender,SelectionChangedEventArgs e)=>Location.Text=List.SelectedItem is Row row?
        row.Detail.Path+"\n"+row.Reason:"没有匹配的文件";
}
