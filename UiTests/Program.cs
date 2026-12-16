using Jingyu;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

class Program
{
    static void Capture(Window window, string name)
    {
        window.UpdateLayout();
        var view = (FrameworkElement)window.Content;
        var image = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96,96,PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen()) context.DrawRectangle(new VisualBrush(view), null, new Rect(0, 0, view.ActualWidth, view.ActualHeight));
        image.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        Directory.CreateDirectory("artifacts");
        using var fs = File.Create("artifacts/" + name + ".png");
        encoder.Save(fs);
    }
    static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    static void Assert(bool value, string msg) { if (!value) throw new Exception(msg); Console.WriteLine("PASS  " + msg); }
    static async Task CheckCleanup(Window owner)
    {
        var fixtureRoot = Directory.CreateTempSubdirectory("Jingyu-ui-");
        string root = fixtureRoot.FullName;
        string At(string name) => Path.Combine(root, name);
        var engine = new Cleaner(new(At("home"), At("local"), At("roaming"), At("temp"), At("codex"), At("claude")));
        var fixture = At(@"roaming\Qwen\Cache\test.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(fixture)!);
        File.WriteAllText(fixture, "temporary");
        File.SetCreationTimeUtc(fixture, DateTime.UtcNow.AddDays(-12));
        File.SetLastWriteTimeUtc(fixture, DateTime.UtcNow.AddDays(-12));
        var pyc=At(@"projects\example\__pycache__\main.cpython-312.pyc");
        Directory.CreateDirectory(Path.GetDirectoryName(pyc)!);
        File.WriteAllText(pyc,"temporary");
        File.SetCreationTimeUtc(pyc,DateTime.UtcNow.AddDays(-20)); File.SetLastWriteTimeUtc(pyc,DateTime.UtcNow.AddDays(-20));
        Directory.CreateDirectory(At(@"projects\example\dist"));
        File.WriteAllText(At(@"projects\example\dist\deliverable.txt"),"protected");
        engine.Configure(new([At("projects")],[]));
        string history = At("history.txt");
        var win = new MainWindow(engine, history) { Owner = owner, WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000, ShowInTaskbar = false, ShowActivated = false };
        win.Show();
        var pick = (Button)win.FindName("Recommend");
        var go = (Button)win.FindName("CleanButton");
        for (int i = 0; i < 200 && !pick.IsEnabled; i++) await Task.Delay(50);
        Assert(pick.IsEnabled, "fixture ready"); Click(pick);
        _ = win.Dispatcher.InvokeAsync(() =>
        {
            var review = win.OwnedWindows.OfType<DetailsWindow>().Single();
            var search = (TextBox)review.FindName("Search");
            search.Text = "missing";
            Assert(!((Button)review.FindName("Apply")).IsEnabled, "cannot approve a filtered list");
            review.Close();
        }, DispatcherPriority.ContextIdle);
        Click(go);
        Assert(File.Exists(fixture) && !File.Exists(history), "cancel preserves files and history");
        var projectRow=((Panel)win.FindName("Rows")).Children.OfType<GroupRow>().Single(r=>r.Kind==Category.Project);
        var projectToggle=(CheckBox)projectRow.FindName("Toggle");
        projectToggle.IsChecked=true; Click(projectToggle);
        _ = win.Dispatcher.InvokeAsync(() =>
        {
            var review = win.OwnedWindows.OfType<DetailsWindow>().Single();
            var consent=(CheckBox)review.FindName("Consent");
            var mode=(ComboBox)review.FindName("Method");
            Assert(!review.Backup && mode.IsEnabled && !review.IncludeSensitive && review.Selection.Single().Path==fixture,"mixed review defaults to direct cleanup and keeps project files");
            var filter=(ComboBox)review.FindName("SourceFilter");
            filter.SelectedIndex=Enumerable.Range(1,filter.Items.Count-1).Single(i=>filter.Items[i].ToString()!.Contains("Qwen"));
            Assert(!review.Apply.IsEnabled && !consent.IsEnabled && review.Table.Items.Count==1,"source filter blocks approval");
            Click(review.ToggleSource);
            Click(review.ResetFilter);
            Assert(!review.Selection.Any() && !review.Apply.IsEnabled,"source exclusion survives reset");
            filter.SelectedIndex=Enumerable.Range(1,filter.Items.Count-1).Single(i=>filter.Items[i].ToString()!.Contains("Qwen"));
            Click(review.ToggleSource); Click(review.ResetFilter);
            review.Table.SelectedItem=review.Table.Items.Cast<DetailsWindow.Item>().First(x=>x.File.Path==fixture);
            Assert(review.Selection.Single().Path==fixture,"undo source hold without changing consent");
            Click(review.ToggleFile);
            filter.SelectedIndex=Enumerable.Range(1,filter.Items.Count-1).Single(i=>filter.Items[i].ToString()!.Contains("Qwen"));
            Click(review.ToggleSource);
            Click(review.ToggleSource);
            Assert(!review.Selection.Any(),"undo source hold preserves prior individual hold");
            Click(review.ToggleFile); Click(review.ResetFilter);
            Assert(review.Selection.Single().Path==fixture,"restore individual file for cleaning");
            Capture(review, "confirm");
            consent.IsChecked=true;
            Assert(review.Selection.Count()==2,"opt-in includes sensitive item");
            consent.IsChecked=false;
            mode.SelectedIndex=1;
            Assert(review.Backup && review.Selection.Single().Path==fixture,"changing backup preference does not change scope");
            mode.SelectedIndex=0;
            Click((Button)review.FindName("Apply"));
        }, DispatcherPriority.ContextIdle);
        Click(go);
        for (int i = 0; i < 200 && !File.Exists(history); i++) await Task.Delay(50);
        foreach (Window popup in win.OwnedWindows.Cast<Window>().ToArray()) popup.Close();
        for (int i = 0; i < 200 && !((Button)win.FindName("AgeButton")).IsEnabled; i++) await Task.Delay(50);
        Assert(!File.Exists(fixture) && File.ReadAllText(history).Contains("9 B") && !go.IsEnabled && !pick.IsEnabled, "confirm, delete only fixture, log and refresh");
        Assert(engine.Backups().Length==0 && File.Exists(pyc) && File.ReadAllText(history).Contains("永久删除"),"direct cleanup creates no backup or deleted project file");
        var protectedRows=((Panel)win.FindName("Rows")).Children.OfType<GroupRow>().Single(r=>r.Kind==Category.Project);
        var onlyProject=new DetailsWindow(protectedRows.Files);
        Assert(!((Button)onlyProject.FindName("Apply")).IsEnabled && !onlyProject.Selection.Any(),"all-sensitive review requires consent before confirming");
        onlyProject.Close();
        File.WriteAllText(fixture,"temporary");
        File.SetCreationTimeUtc(fixture,DateTime.UtcNow.AddDays(-12));File.SetLastWriteTimeUtc(fixture,DateTime.UtcNow.AddDays(-12));
        Click((Button)win.FindName("Rescan"));
        for(int i=0;i<200&&!pick.IsEnabled;i++) await Task.Delay(50);
        Click(pick);
        _=win.Dispatcher.InvokeAsync(()=>{
            var review=win.OwnedWindows.OfType<DetailsWindow>().Single();
            Assert(!review.Backup,"new review defaults to no backup");
            ((ComboBox)review.FindName("Method")).SelectedIndex=1;
            Capture(review,"confirm-backup");
            Click((Button)review.FindName("Apply"));
        },DispatcherPriority.ContextIdle);
        Click(go);
        for(int i=0;i<200&&!File.ReadAllText(history).Contains("备份清理");i++) await Task.Delay(50);
        foreach(Window popup in win.OwnedWindows.Cast<Window>().ToArray()) popup.Close();
        for (int i=0;i<200 && !((Button)win.FindName("AgeButton")).IsEnabled;i++) await Task.Delay(50);
        Assert(engine.Backups().Length==1 && !File.Exists(fixture),"explicit backup creates a recovery archive");
        var historyText=File.ReadAllText(history);
        Assert(historyText.Contains("恢复包") && historyText.Contains("可用空间") && !historyText.Contains(fixture) && !historyText.Contains("test.bin"),"disk changes and backup size logged without private file names");
        ChangePage(win,"Vault"); await Task.Delay(100); Capture(win,"vault");
        var preview=new DetailsWindow(engine.Preview(engine.Backups()[0].Id)){Owner=win,WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,ShowActivated=false};
        preview.Show(); await Task.Delay(70);
        Assert(((TextBox)preview.FindName("FullPath")).Text==fixture,"preview archive path before restoring");
        preview.Close();
        Assert(engine.Restore(engine.Backups()[0].Id).Removed==1 && File.ReadAllText(fixture)=="temporary","UI backup can restore original bytes");
        ChangePage(win,"Projects"); await Task.Delay(100);
        var list=(ListBox)win.FindName("Entries");
        Assert(list.Items.Count==2,"project inventory includes protected output");
        Click(((Panel)win.FindName("PageActions")).Children.OfType<Button>().Single(b=>(string)b.Content=="只看可清理项"));
        Assert(list.Items.Count==1,"filter leaves only eligible project items");
        Capture(win,"projects");
        File.SetCreationTimeUtc(fixture,DateTime.UtcNow.AddDays(-12));
        var reportTrace=new CleanupTrace();
        var demo=engine.Scan(7);
        Assert(demo.Files.Any(x=>x.Path==fixture),"aged fixture available to trace");
        using(File.Open(fixture,FileMode.Open,FileAccess.Read,FileShare.None))
            engine.Clean(demo,demo.Files,trace:reportTrace);
        var result=new CleanupReportWindow(reportTrace,"永久删除 0 个文件  ·  跳过 2 个","本次没有文件被删除。")
            { Owner=win,WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,ShowActivated=false };
        result.Show(); await Task.Delay(80); Capture(result,"cleanup-report");
        Assert(result.List.Items.Count==2 && result.Reasons.Items.Count==3,"skip report groups original reasons");
        result.Reasons.SelectedIndex=1;
        Assert(result.List.Items.Count==1,"reason filter works");
        result.Reasons.SelectedIndex=0; result.Search.Text="test.bin";
        Assert(result.List.Items.Count==1 && result.Location.Text.Contains(fixture),"report path filter works");
        result.Close();
        win.Close();
        if (Path.GetDirectoryName(root) == Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) &&
        Path.GetFileName(root).StartsWith("Jingyu-ui-") && !fixtureRoot.Attributes.HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(root,true);
    }
    static void ChangePage(Window window,string page)
    {
        var buttons=((Panel)window.FindName("Navigation")).Children.OfType<Button>();
        Click(buttons.First(b=>(string?)b.Tag==page));
    }
    [STAThread]
    static void Main()
    {
        var app = new App();
        app.InitializeComponent();

        var window = new MainWindow { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000, ShowActivated = false };
        window.Loaded += async (_,_) =>
        {
            try
            {
                for (int i = 0; i < 600 && !((Button)window.FindName("AgeButton")).IsEnabled; i++) await Task.Delay(100);
                Capture(window, "main");
                await CheckCleanup(window);
                foreach(string section in new[]{"Agents","Duplicates","Rules","Tasks","Updates","Developer","Runtime","Settings","Projects","Worktrees","Models","Overview"})
                {
                    ChangePage(window,section); await Task.Delay(80);
                    var entries=(ListBox)window.FindName("Entries");
                    for (int j=0;j<300&&entries.ItemsSource==null;j++) await Task.Delay(100);
                    Assert(entries.ItemsSource!=null,section+" page rendered");
                    if(section is "Agents" or "Duplicates" or "Developer" or "Updates" or "Tasks" or "Overview" or "Runtime") Capture(window,section);
                }
                ChangePage(window,"Clean");
                var overview = new MapWindow(new Cleaner(), new ScanResult(((Panel)window.FindName("Rows")).Children.OfType<GroupRow>().SelectMany(r => r.Files).ToArray(),0,0,0))
                    { Owner = window, WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000, ShowActivated = false };
                overview.Show();
                var list = (ListBox)overview.FindName("Listing");
                for (int i = 0; i < 600 && list.ItemsSource == null; i++) await Task.Delay(100);
                Capture(overview, "map");
                Assert(list.ItemsSource != null, "inventory rendered");
                if (list.Items.OfType<MapWindow.Tile>().FirstOrDefault(t => t.Node.Children.Count > 0) is {} tile)
                {
                    list.SelectedItem = tile;
                    var back = (Button)overview.FindName("Back");
                    Assert(back.IsEnabled, "map drill down"); Click(back); Assert(!back.IsEnabled, "map back");
                }
                overview.Close();
                var rows = ((Panel)window.FindName("Rows")).Children.OfType<GroupRow>().ToArray();
                var allFiles=rows.SelectMany(r=>r.Files).ToArray();
                if(allFiles.Length>0)
                {
                    var dryReview=new DetailsWindow(allFiles) {Owner=window,WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,ShowActivated=false};
                    dryReview.Show(); await Task.Delay(100); Capture(dryReview,"review-large");
                    var package=allFiles.FirstOrDefault(f=>f.Bundle && !f.NeedsConsent);
                    if(package!=null)
                    {
                        dryReview.Table.SelectedItem=dryReview.Table.Items.Cast<DetailsWindow.Item>().First(i=>i.File==package);
                        int prev=dryReview.Selection.Count();
                        Click(dryReview.ToggleFile);
                        Assert(prev-dryReview.Selection.Count()==allFiles.Count(f=>f.GroupRoot==package.GroupRoot),"hold one bundle member preserves entire package");
                        dryReview.Method.SelectedIndex=1;
                        Assert(!dryReview.Selection.Any(f=>f.GroupRoot==package.GroupRoot),"mode switch respects bundle exclusions");
                    }
                    dryReview.Close();
                }
                var clean = (Button)window.FindName("CleanButton");
                Assert(!clean.IsEnabled, "starts with nothing selected");
                if (!rows.Any(r => !r.Review)) return;
                Click((Button)window.FindName("Recommend"));
                Assert(clean.IsEnabled && rows.All(r => ((CheckBox)r.FindName("Toggle")).IsChecked == !r.Review), "recommended excludes logs and shared caches");
                window.Width = window.MinWidth; window.Height = window.MinHeight;
                await Task.Delay(100);
                Capture(window, "compact");
                var detail = new DetailsWindow(rows.First(r => !r.Review), []) { Owner = window, WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000, ShowActivated = false };
                detail.Show();
                await Task.Delay(100);
                Capture(detail, "detail");
                var input = (TextBox)detail.FindName("Search");
                input.Text = "?invalid";
                Click((Button)detail.FindName("Pick"));
                Assert(!detail.Selection.Any(), "empty filter does not select hidden files");
                input.Text = ""; Click((Button)detail.FindName("Pick"));
                Assert(detail.Selection.Count() == rows.First(r => !r.Review).Files.Length, "select visible files");
                detail.Close();
                Click((Button)window.FindName("ClearButton"));
                Assert(!clean.IsEnabled, "clearing selection disables cleanup");
            }
            finally { window.Close(); }
        };
        app.Run(window);
    }
}
