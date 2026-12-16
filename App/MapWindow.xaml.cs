using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Jingyu;
public partial class MapWindow : Window
{
    private static readonly string[] Colors = ["#097D75", "#366B99", "#7860AB", "#A76033", "#497559", "#427C90", "#6A7299", "#9F5169"];
    public record Tile(SpaceNode Node, Brush Color) { public string Size => Display.Size(Node.Bytes); }
    private readonly Cleaner cleaner;
    private readonly ScanResult report;
    private readonly CancellationTokenSource cancel = new();
    private readonly Stack<SpaceNode> trail = new();
    private Tile[] nodes = [];
    public MapWindow(Cleaner cleaner, ScanResult report)
    {
        InitializeComponent();
        this.cleaner = cleaner; this.report = report;
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 16);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width - 16);
        Closed += (_, _) => { cancel.Cancel(); if (trail.Count != 0) cancel.Dispose(); };
    }
    private async void StartScan(object sender, RoutedEventArgs e)
    {
        var progress = new Progress<string>(s => { if (trail.Count == 0) Message.Text = "正在统计  ·  " + s; });
        try
        {
            var root = await Task.Run(() => cleaner.Inventory(report, cancel.Token, progress));
            if (cancel.IsCancellationRequested) return;
            trail.Push(root); RenderLevel();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Message.Text = ex.Message; }
        finally { if (cancel.IsCancellationRequested && trail.Count == 0) cancel.Dispose(); }
    }
    private void RenderLevel()
    {
        var parent = trail.Peek();
        Back.IsEnabled = trail.Count > 1;
        Route.Text = string.Join("   /   ", trail.Reverse().Select(x => x.Name));
        Route.ToolTip = Route.Text;
        Total.Text = $"占用 {Display.Size(parent.Bytes)}    ·    清理候选 {Display.Size(parent.Eligible)}";
        nodes = parent.Children.OrderByDescending(n => n.Bytes).Select((n,i) => new Tile(n, Display.Color(Colors[i % Colors.Length]))).ToArray();
        Listing.ItemsSource = nodes;
        if (nodes.Length > 0) Listing.ScrollIntoView(nodes[0]);
        Message.Text = nodes.Length == 0 ? "没有可统计的目录" : "";
        Message.IsHitTestVisible = false;
        Describe(parent); Draw();
    }
    private void Describe(SpaceNode n) => Info.Text = $"{n.Files:N0} 个文件    ·    占用 {Display.Size(n.Bytes)}    ·    清理候选 {Display.Size(n.Eligible)}    ·    跳过 {n.Skipped:N0} 项\n" +
        (n.Path.Length == 0 ? "按文件长度估算，共用工具可能也服务于其他项目。此页面不会删除任何内容。" : n.Path);
    private void GoBack(object sender, RoutedEventArgs e) { if (trail.Count > 1) { trail.Pop(); RenderLevel(); } }
    private void PickNode(object sender, SelectionChangedEventArgs e)
    {
        if (Listing.SelectedItem is Tile tile) Navigate(tile.Node);
    }
    private void Navigate(SpaceNode node)
    {
        if (node.Children.Count > 0) { trail.Push(node); RenderLevel(); }
        else Describe(node);
    }
    private void ResizeChart(object sender, SizeChangedEventArgs e) => Draw();
    private void Draw()
    {
        Canvas.Children.Clear();
        Tile[] tiles = nodes.Take(300).Where(t => t.Node.Bytes > 0).ToArray();
        if (tiles.Length == 0) return;
        Partition(0, tiles.Length, 0, 0, Canvas.ActualWidth, Canvas.ActualHeight);
        void Partition(int first, int end, double x, double y, double w, double h)
        {
            if (w < 4 || h < 4) return;
            if (first + 1 == end)
            {
                var tile = tiles[first]; var child = tile.Node;
                var button = new Button { Background = tile.Color, Width = w-3, Height = h-3, Foreground = Brushes.White,
                    ToolTip = $"{child.Name}  ·  {tile.Size}\n清理候选 {Display.Size(child.Eligible)}\n{child.Path}", Padding = new Thickness(0), ClipToBounds = true };
                if (w > 70 && h > 30)
                {
                    var label = new StackPanel { Width = w-16 };
                    label.Children.Add(new TextBlock { Text = child.Name, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold,
                        FontSize = w > 160 && h > 90 ? 19 : 13, TextAlignment = TextAlignment.Center });
                    if (h > 58) label.Children.Add(new TextBlock { Text = tile.Size, Margin = new Thickness(0,4,0,0), TextAlignment = TextAlignment.Center });
                    button.Content = label;
                }
                button.Click += (_,_) => Navigate(child);
                System.Windows.Controls.Canvas.SetLeft(button,x); System.Windows.Controls.Canvas.SetTop(button,y);
                Canvas.Children.Add(button); return;
            }
            double sum = 0;
            for (int i=first; i<end; i++) sum += tiles[i].Node.Bytes;
            double part = tiles[first].Node.Bytes;
            int split = first + 1;
            while (split < end-1 && part + tiles[split].Node.Bytes / 2.0 < sum/2) part += tiles[split++].Node.Bytes;
            double fraction = part / sum;
            if (w > h)
            {
                Partition(first,split,x,y,w*fraction,h);
                Partition(split,end,x+w*fraction,y,w*(1-fraction),h);
            }
            else
            {
                Partition(first,split,x,y,w,h*fraction);
                Partition(split,end,x,y+h*fraction,w,h*(1-fraction));
            }
        }
    }
}
