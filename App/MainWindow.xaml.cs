using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Jingyu;

public partial class MainWindow : Window
{
    private readonly Cleaner cleaner;
    private int days = 7, filter;
    private bool cleaning;
    private CancellationTokenSource? operation;
    private CancellationTokenSource? scanning;
    private ScanResult? report;
    private readonly List<GroupRow> rows = [];
    private readonly HashSet<Candidate> chosen = [];
    private readonly string HistoryFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Jingyu", "history.txt");

    public MainWindow() : this(new Cleaner(), null) { }
    internal MainWindow(Cleaner engine, string? historyFile)
    {
        cleaner = engine;
        if (historyFile != null) HistoryFile = historyFile;
        InitializeComponent();
        InitPages();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 16);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 16);
    }
    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try { cleaner.LoadSettings(); days=cleaner.Settings.Days; Age.Text=$"保留最近 {days} 天"; }
        catch(Exception ex) { Dialog("扫描设置读取失败",ex.Message+"\n为保留原有保护范围，已暂停扫描。请检查设置文件。"); Close(); return; }
        await Scan();
    }
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (cleaning || recoveryBusy) { e.Cancel = true; return; }
        scanning?.Cancel(); overviewScan?.Cancel();
    }
    private async void RescanClick(object sender, RoutedEventArgs e)
    {
        if (operation!=null)
        {
            operation.Cancel();
            Rescan.IsEnabled=false;
            RescanLabel.Text="正在停止";
            Status.Text="正在完成当前文件或工具包，剩余文件将保留。";
            return;
        }
        if (scanning != null) scanning.Cancel();
        else await Scan();
    }
    private void AgeClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Bottom, PlacementTarget = (Button)sender };
        foreach (int age in new[] { 1, 3, 7, 14, 30, 60, 90 })
        {
            var item = new MenuItem { Header = $"保留最近 {age} 天", IsChecked = days == age, Padding = new Thickness(9,6,9,6) };
            item.Click += async (_, _) => { if (days != age) { try { cleaner.Configure(cleaner.Settings with {Days=age}); days = age; Age.Text = $"保留最近 {days} 天"; await Scan(); } catch (Exception ex) { Dialog("无法保存设置",ex.Message); } } };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }
    private async Task Scan()
    {
        if (scanning != null || cleaning) return;
        using var source = new CancellationTokenSource();
        scanning = source;
        var previous=page; inventory=null; audit=null;
        ShowPage("Clean"); Navigation.IsEnabled=false;
        report = null;
        rows.Clear(); Rows.Children.Clear(); chosen.Clear();
        Chart.Children.Clear(); Chart.ColumnDefinitions.Clear(); Legend.Children.Clear();
        Amount.Text = "—"; Unit.Text = FileCount.Text = "";
        Spinner.Visibility = Visibility.Visible;
        Spinner.IsIndeterminate=true; Spinner.Value=0;
        Headline.Text = "正在扫描本机"; RescanLabel.Text = "停止扫描";
        Map.IsEnabled = AgeButton.IsEnabled = Filters.IsEnabled = false;
        Empty.Text = "正在查找旧缓存和临时文件…";
        Empty.Visibility = Visibility.Visible;
        Status.Text = "仅在本机扫描，不上传文件";
        ChooseFilter(0); UpdateSelection();
        var progress = new Progress<string>(s => { if (scanning == source) Empty.Text = $"正在扫描  ·  {s}"; });
        try
        {
            report = await Task.Run(() => cleaner.Scan(days, source.Token, progress));
            source.Token.ThrowIfCancellationRequested();
            foreach (var g in report.Files.GroupBy(x => (x.Name,Root:x.Bundle || x.Category==Category.Project ? x.GroupRoot : x.NeedsConsent ? x.AgentRoot??"" : "")).OrderByDescending(x => x.Sum(f => f.Size)))
            {
                var row = new GroupRow(g.OrderByDescending(x => x.Size).ToArray());
                row.Toggle.Click += (_, _) =>
                {
                    if (row.Toggle.IsChecked == true) chosen.UnionWith(row.Files); else chosen.ExceptWith(row.Files);
                    UpdateSelection();
                };
                row.Details.Click += (_, _) =>
                {
                    var details = new DetailsWindow(row, chosen) { Owner = this };
                    if (details.ShowDialog() != true) return;
                    chosen.ExceptWith(row.Files); chosen.UnionWith(details.Selection); UpdateSelection();
                };
                Rows.Children.Add(row); rows.Add(row);
            }
            Headline.Text = "清理候选";
            var size = Display.Size(report.Files.Sum(x => x.Size)).Split(' ');
            Amount.Text = size[0]; Unit.Text = size[1]; FileCount.Text = $"共 {report.Files.Count:N0} 个文件";
            DrawChart(report);
            try
            {
                snapshots=cleaner.SaveSnapshot(report,days);
            }
            catch (Exception) { snapshots=[]; }
            Status.Text = $"已扫描 {report.Roots:N0} 个目录  ·  已跳过 {report.Skipped:N0} 项  ·  仅本机处理";
            ChooseFilter(0);
        }
        catch (OperationCanceledException) { Failed("已停止扫描", "可随时重新扫描"); }
        catch (Exception error) { Failed("扫描未完成", error.Message); }
        finally
        {
            scanning = null; Map.IsEnabled = report != null; RescanLabel.Text = "重新扫描"; Spinner.Visibility = Visibility.Collapsed;
            Navigation.IsEnabled=true; AgeButton.IsEnabled = Filters.IsEnabled = true; UpdateSelection();
            if(previous!="Clean" && !source.IsCancellationRequested) ShowPage(previous);
        }
        void Failed(string title, string reason)
        {
            report = null; rows.Clear(); Rows.Children.Clear();
            Headline.Text = title; Status.Text = "未清理任何文件"; Empty.Text = reason; Empty.Visibility = Visibility.Visible;
        }
    }
    private void DrawChart(ScanResult data)
    {
        foreach (var (category, name, color) in new[] { (Category.Application,"应用缓存","#62E0BB"), (Category.Log,"运行日志","#C9A8FF"),
                     (Category.Temporary,"临时文件","#80CEFF"), (Category.Shared,"工具缓存","#FFD18C"), (Category.Project,"项目缓存","#F0A6B3"), (Category.Update,"更新包","#F4A995") })
        {
            long bytes = data.Files.Where(z => z.Category == category).Sum(z => z.Size);
            if (bytes == 0) continue;
            var brush = Display.Color(color);
            Chart.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(bytes, GridUnitType.Star), MinWidth = 4 });
            string label = $"{name}  {Display.Size(bytes)}";
            var bar = new Border { Background = brush, Margin = new Thickness(0,0,2,0), CornerRadius = new CornerRadius(3), ToolTip = label };
            Grid.SetColumn(bar, Chart.ColumnDefinitions.Count - 1); Chart.Children.Add(bar);
            Legend.Children.Add(new Border { Background = brush, CornerRadius = new CornerRadius(5), Height = 8, Width = 8, ToolTip = label });
            Legend.Children.Add(new TextBlock { Text = name, ToolTip = label, FontSize = 13, Foreground = Brushes.White, Margin = new Thickness(6,0,12,0), VerticalAlignment = VerticalAlignment.Center });
        }
    }
    private void FilterClick(object sender, RoutedEventArgs e) => ChooseFilter(int.Parse((string)((Button)sender).Tag));
    private void ChooseFilter(int index)
    {
        filter = index;
        foreach (Button b in Filters.Children)
        {
            bool active = (string)b.Tag == index.ToString();
            b.Background = active ? Display.Color("#D9F0EA") : Brushes.Transparent;
            b.Foreground = (Brush)FindResource(active ? "Green" : "Dim");
        }
        foreach (var r in rows) r.Visibility = filter == 0 || r.Review == (filter == 2) ? Visibility.Visible : Visibility.Collapsed;
        Scroll.ScrollToTop();
        if (report == null) return;
        Empty.Visibility = rows.Any(x => x.Visibility == Visibility.Visible) ? Visibility.Collapsed : Visibility.Visible;
        Empty.Text = rows.Count > 0 ? "此分类下没有可清理的文件" : $"没有找到超过 {days} 天的可清理文件\n可以更改保留天数后重新扫描";
    }
    private void RecommendClick(object sender, RoutedEventArgs e)
    {
        chosen.Clear(); chosen.UnionWith(report!.Files.Where(x => x.Recommended));
        ChooseFilter(0); UpdateSelection();
    }
    private void ClearClick(object sender, RoutedEventArgs e) { chosen.Clear(); UpdateSelection(); }
    private void UpdateSelection()
    {
        foreach (var row in rows) row.Update(chosen);
        Selected.Text = $"已选 {chosen.Count:N0} 个文件  ·  {Display.Size(chosen.Sum(x => x.Size))}";
        Recommend.IsEnabled = !cleaning && rows.Any(r => !r.Review);
        ClearButton.IsEnabled = CleanButton.IsEnabled = !cleaning && chosen.Count > 0;
    }
    private async void CleanClick(object sender, RoutedEventArgs e)
    {
        if (cleaning || chosen.Count == 0 || report == null) return;
        await CleanSelection(report,chosen.ToArray());
    }
    private async Task CleanSelection(ScanResult scan,Candidate[] selection,bool recentPackage=false)
    {
        var review = new DetailsWindow(selection,recentPackage) { Owner = this };
        if (review.ShowDialog() != true) return;
        int retained=selection.Length;
        selection=review.Selection.ToArray();
        retained-=selection.Length;
        if (selection.Length==0) return;
        bool includeSensitive=review.IncludeSensitive;
        using var source=new CancellationTokenSource();
        operation=source;
        var previousPage=page;
        ShowPage("Clean");
        cleaning = true; Navigation.IsEnabled=Explore.IsEnabled=false;
        UpdateSelection();
        Map.IsEnabled = AgeButton.IsEnabled = Filters.IsEnabled = Scroll.IsEnabled = false;
        RescanLabel.Text="停止清理";
        var trace=new CleanupTrace();
        var plannedSize=Display.Size(selection.Sum(x=>x.Size)).Split(' ');
        Amount.Text=plannedSize[0]; Unit.Text=plannedSize[1];
        FileCount.Text=$"共 {selection.Length:N0} 个文件";
        Selected.Text=$"本次清理 {selection.Length:N0} 个文件  ·  保留 {retained:N0} 个";
        Spinner.Visibility = Visibility.Visible; Headline.Text = "正在清理";
        Status.Text = "正在检查文件是否仍可安全清理…";
        var progress = new Progress<int>(n =>
        {
            if(operation!=source || source.IsCancellationRequested) return;
            if(n>0) Headline.Text="正在清理";
            Status.Text=$"{(n<0?"已备份":"已处理")} {Math.Abs(n):N0} / {selection.Length:N0} 个文件";
            Spinner.IsIndeterminate=false;
            Spinner.Maximum=selection.Length;
            Spinner.Value=Math.Abs(n);
        });
        try
        {
            bool backup = review.Backup;
            var disks = selection.Select(f=>Path.GetPathRoot(f.Path)!);
            if (backup) disks=disks.Append(Path.GetPathRoot(cleaner.DataFolder)!);
            var volumes=disks.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            static long Free(string disk) { try { return new DriveInfo(disk).AvailableFreeSpace; } catch { return -1; } }
            var before=volumes.ToDictionary(d=>d,Free);
            Headline.Text=backup ? "正在备份并校验" : "正在清理";
            var outcome = await Task.Run(() => backup ? cleaner.BackupAndClean(scan,selection,progress,includeSensitive,trace,source.Token) : new BackupResult(cleaner.Clean(scan,selection,progress,includeSensitive,trace,source.Token),null));
            var result=outcome.Result;
            string line = $"{(backup?"备份清理":"永久删除")} {result.Removed:N0} 个文件  ·  {Display.Size(result.Bytes)}  ·  跳过 {result.Skipped:N0} 个";
            if (retained>0) line+=$"  ·  保留 {retained:N0} 个";
            string details = "";
            if(trace.Stopped) line="已停止  ·  "+line;
            var deltas=volumes.Select(d=>(disk:d,after:Free(d))).Where(x=>x.after>=0 && before[x.disk]>=0)
                .Select(x=>(x.disk,change:x.after-before[x.disk]))
                .Select(x=>x.change==0 ? $"{x.disk} 可用空间未变" : $"{x.disk} 可用空间{(x.change>0?"增加":"减少")} {Display.Size(Math.Abs(x.change))}").ToArray();
            details+="\n\n"+string.Join("\n",deltas)+"\n磁盘变化可能包含其他程序同时写入的数据。";
            if(outcome.Batch is {} batch) details+=$"\n\n本机备份占用 {Display.Size(batch.Stored)}，可从恢复中心还原。删除文件大小不等于磁盘净释放量。";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(HistoryFile)!);
                string storage=string.Join("  ·  ",deltas);
                string recovery=outcome.Batch==null ? "" : $"  ·  恢复包 {Display.Size(outcome.Batch.Stored)}";
                File.AppendAllText(HistoryFile, $"{DateTime.Now:yyyy-MM-dd HH:mm}    {line}    {storage}{recovery}{Environment.NewLine}");
            }
            catch (Exception) { details += "\n本次记录未能保存。"; }
            if(trace.Skipped.Count>0) new CleanupReportWindow(trace,line,details){Owner=this}.ShowDialog();
            else Dialog("清理完成", line + details);
        }
        catch (OperationCanceledException) when(source.IsCancellationRequested)
        {
            Dialog("备份已停止","尚未开始删除，原文件已保留。");
        }
        catch (Exception error) { Dialog("清理中断", "部分文件可能已经删除。\n" + error.Message); }
        finally
        {
            operation=null;
            cleaning = false; Navigation.IsEnabled=Explore.IsEnabled=true; Rescan.IsEnabled = Map.IsEnabled = AgeButton.IsEnabled = Filters.IsEnabled = Scroll.IsEnabled = true;
            await Scan();
            if(previousPage!="Clean" && report!=null) ShowPage(previousPage);
        }
    }
    private void ShowMap(object sender, RoutedEventArgs e)
    {
        if (report != null) new MapWindow(cleaner, report) { Owner = this }.ShowDialog();
    }
    private void ShowScope(object sender, RoutedEventArgs e) => Dialog("扫描范围", $"仅扫描当前账户下已知的本地目录，保留最近 {days} 天创建或修改的文件。\n\n" +
        "应用缓存与日志\nCodex、Claude、ChatGPT、Cursor、Windsurf、Qwen、DeepSeek、Kiro、Trae、Antigravity、Chatbox、Cherry Studio 等应用的网页、图形缓存和旧日志，以及 Copilot、OpenCode、Gemini CLI 等工具的运行日志。\n\n" +
        "临时文件\nPlaywright 临时浏览器的渲染缓存、ZCode 命令日志、OpenAI 文档工具临时副本。\n\n" +
        "更多残留\n检查应用内嵌浏览器、AI 插件下载副本、崩溃转储、ZCode 日志及已就绪的豆包沙箱下载副本。通过应用识别页核对来源，目录规则页可添加便携版数据位置。\n\n" +
        "更新包 · 需确认\n检查 ZCode、DeepSeek Harness、Codex、Qoder 等工具的更新缓存。保留待安装包、更新记录和未核实的文件。\n\n" +
        "共用工具缓存 · 需确认\nGo、npm、pnpm、pip、NuGet、Gradle、Cargo、Yarn 等工具的构建或下载缓存，以及 npx 临时工具包。可能也被非 AI 项目使用。\n\n" +
        "保护范围\n项目仅匹配非 Git 目录中的指定开发缓存，或通过 Git 忽略与跟踪检查的依赖目录。清理列表不收录模型库、对话、附件和账号配置。空间地图会只读统计已知目录的占用。跳过链接和不安全路径。容量按文件长度估算，磁盘可用空间的实际变化可能不同。");
    private void ShowHistory(object sender, RoutedEventArgs e)
    {
        try
        {
            string[] lines = File.Exists(HistoryFile) ? File.ReadLines(HistoryFile).TakeLast(50).Reverse().ToArray() : [];
            Dialog("清理记录", (lines.Length == 0 ? "暂无清理记录" : string.Join("\n\n", lines)) + "\n\n仅显示最近 50 次清理。磁盘变化也可能包含其他程序的读写。记录保存在本机，不含文件名和路径。");
        }
        catch (Exception error) { Dialog("无法读取记录", error.Message); }
    }
    private void Dialog(string title, string body)
    {
        var w = new Window { Title = "净屿", Owner = this, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 540, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Background = Brushes.White };
        var panel = new StackPanel { Margin = new Thickness(28,22,28,24) };
        panel.Children.Add(new TextBlock { Text = title, FontSize = 21, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new ScrollViewer { MaxHeight = Math.Min(380, Height - 205), Margin = new Thickness(0,16,0,24), VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = body, Foreground = (Brush)FindResource("Dim"), TextWrapping = TextWrapping.Wrap, LineHeight = 24 } });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var close = new Button { Content = "关闭", IsCancel = true, MinWidth = 80, Margin = new Thickness(0,0,6,0) };
        actions.Children.Add(close);
        panel.Children.Add(actions); w.Content = panel;
        w.ShowDialog();
    }
}
