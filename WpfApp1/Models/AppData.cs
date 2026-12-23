namespace WpfApp1.Models;

public class AppData
{
    public int Version { get; set; } = 1;
    public List<Category> Categories { get; set; } = [];
    public List<LaunchItem> Items { get; set; } = [];
    public AppSettings Settings { get; set; } = new();
}
