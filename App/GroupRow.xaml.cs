using System.IO;
using System.Windows.Controls;
using System.Windows.Media;

namespace Jingyu;

public static class Display
{
    public static string Size(long value)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        double size = value;
        int index = 0;
        while (size >= 1024 && index < units.Length - 1) { size /= 1024; index++; }
        return $"{size:0.##} {units[index]}";
    }
    public static Brush Color(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;
}

public partial class GroupRow : UserControl
{
    public Candidate[] Files { get; }
    public string Title => Files[0].Name;
    public string Description => Files[0].Description;
    public Category Kind => Files[0].Category;
    public bool Review => !Files[0].Recommended;
    public string Safety => Review ? "需确认" : "推荐";
    public string Badge => Review ? "#FFF2DC" : "#E3F6EE";
    public string BadgeText => Review ? "#935309" : "#076F56";
    public string Size => Display.Size(Files.Sum(x => x.Size));
    public string Glyph => Kind switch { Category.Update => "\uE896", Category.Log => "\uE8A5", Category.Temporary => "\uE8B7", Category.Shared => "\uE7B8", _ => "\uE74C" };
    public string Tile => Kind switch { Category.Update => "#FFECE4", Category.Log => "#F1ECFF", Category.Temporary => "#E7F2FF", Category.Shared => "#FFF2E1", _ => "#DCF6F2" };
    public string Accent => Kind switch { Category.Update => "#AC4922", Category.Log => "#7852C1", Category.Temporary => "#346DB4", Category.Shared => "#AD6018", _ => "#09796F" };
    public string Hint { get; }
    public GroupRow(Candidate[] files)
    {
        Files = files;
        Hint = Kind switch
        {
            Category.Update => "已安装版本的缓存副本，后续更新可能需要重新下载",
            Category.Project => files[0].GroupRoot,
            Category.Log => "历史运行与调试日志",
            Category.Application => "网页资源、脚本与图形缓存",
            Category.Shared when files[0].Bundle => Commands(files),
            _ => Description
        };
        InitializeComponent();
        DataContext = this;
    }
    private static string Commands(Candidate[] files)
    {
        var names = files.Where(f => f.Path.Contains(@"\node_modules\.bin\") && f.Path.EndsWith(".cmd"))
            .Select(f => Path.GetFileNameWithoutExtension(f.Path)).OrderByDescending(s => s.Contains("mcp")).Distinct().Take(3);
        return "共用命令行工具  " + string.Join("、", names);
    }
    public void Update(HashSet<Candidate> chosen)
    {
        int count = Files.Count(chosen.Contains);
        Toggle.IsChecked = count == 0 ? false : count == Files.Length ? true : null;
        CountText.Text = (Toggle.IsChecked == null ? $"{count:N0} / " : "") + $"{Files.Length:N0} 个文件";
    }
}
