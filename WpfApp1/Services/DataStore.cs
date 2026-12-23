using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using WpfApp1.Models;

namespace WpfApp1.Services;

public sealed record DataSaveResult(bool Success, string? ErrorMessage = null)
{
    public static DataSaveResult Ok { get; } = new(true);

    public static DataSaveResult Failure(string message) => new(false, message);
}

public sealed class SnapEdgeJsonConverter : JsonConverter<SnapEdge>
{
    public override SnapEdge Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var value))
        {
            return value switch
            {
                0 => SnapEdge.None,
                1 => SnapEdge.Left,
                2 => SnapEdge.Right,
                _ => SnapEdge.Right
            };
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            return reader.GetString()?.Trim().ToLowerInvariant() switch
            {
                "none" => SnapEdge.None,
                "left" => SnapEdge.Left,
                "right" => SnapEdge.Right,
                // Older builds stored top/bottom edges that are no longer supported.
                "top" or "bottom" => SnapEdge.Right,
                _ => SnapEdge.Right
            };
        }

        reader.Skip();
        return SnapEdge.Right;
    }

    public override void Write(Utf8JsonWriter writer, SnapEdge value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value switch
        {
            SnapEdge.None => "none",
            SnapEdge.Left => "left",
            SnapEdge.Right => "right",
            _ => "right"
        });
    }
}

public class DataStore
{
    private const int CurrentDataVersion = 1;
    private const double MinExpandedWidth = 310;
    private const double MaxExpandedWidth = 800;
    private const double DefaultReplacementWidth = 360;
    private const double MinExpandedHeight = 360;
    private const double MaxExpandedHeight = 900;
    private const int MinProximityThreshold = 3;
    private const int MaxProximityThreshold = 30;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters =
        {
            new SnapEdgeJsonConverter(),
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)
        }
    };

    private readonly object _syncRoot = new();
    private readonly string _dataDirectory;
    private readonly string _dataPath;
    private readonly string _backupPath;
    private bool _mainFileNeedsRecovery;

    public DataStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "QuickDock"))
    {
    }

    public DataStore(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);

        _dataDirectory = Path.GetFullPath(dataDirectory);
        _dataPath = Path.Combine(_dataDirectory, "data.json");
        _backupPath = Path.Combine(_dataDirectory, "data.json.bak");
    }

    public string DataDirectory => _dataDirectory;

    public string DataFilePath => _dataPath;

    public string BackupFilePath => _backupPath;

    public AppData Load()
    {
        lock (_syncRoot)
        {
            if (TryLoadFile(_dataPath, out var data))
            {
                return data;
            }

            if (File.Exists(_dataPath))
            {
                _mainFileNeedsRecovery = !TryPreserveCorruptFile();
            }

            if (TryLoadFile(_backupPath, out var backup))
            {
                return backup;
            }

            return CreateDefault();
        }
    }

    public DataSaveResult Save(AppData data)
    {
        ArgumentNullException.ThrowIfNull(data);

        lock (_syncRoot)
        {
            var temporaryPath = Path.Combine(
                _dataDirectory,
                $"data.json.{Guid.NewGuid():N}.tmp");

            try
            {
                Directory.CreateDirectory(_dataDirectory);

                using (var stream = new FileStream(
                    temporaryPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 16 * 1024,
                    FileOptions.WriteThrough))
                {
                    JsonSerializer.Serialize(stream, Normalize(data), JsonOptions);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(_dataPath))
                {
                    // Do not turn an already-corrupt primary file into the new backup.
                    var backupPath = _mainFileNeedsRecovery ? null : _backupPath;
                    File.Replace(temporaryPath, _dataPath, backupPath, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(temporaryPath, _dataPath);
                }

                _mainFileNeedsRecovery = false;
                return DataSaveResult.Ok;
            }
            catch (Exception ex)
            {
                TryDeleteFile(temporaryPath);
                return DataSaveResult.Failure(ex.Message);
            }
        }
    }

    private bool TryLoadFile(string path, out AppData data)
    {
        data = null!;

        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            var loaded = JsonSerializer.Deserialize<AppData>(stream, JsonOptions);
            if (loaded == null)
            {
                return false;
            }

            data = Normalize(loaded);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private bool TryPreserveCorruptFile()
    {
        try
        {
            var timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture);
            var corruptPath = Path.Combine(_dataDirectory, $"data.json.corrupt-{timestamp}");
            var suffix = 1;

            while (File.Exists(corruptPath))
            {
                corruptPath = Path.Combine(
                    _dataDirectory,
                    $"data.json.corrupt-{timestamp}-{suffix++}");
            }

            File.Move(_dataPath, corruptPath);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static AppData Normalize(AppData data)
    {
        if (data.Settings is null)
        {
            data.Settings = new AppSettings();
        }

        var categories = data.Categories ?? [];
        categories.RemoveAll(category => category is null);
        data.Categories = categories;

        var seenCategoryIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var category in categories)
        {
            var id = category.Id?.Trim();
            category.Id = !string.IsNullOrEmpty(id) && seenCategoryIds.Add(id)
                ? id
                : Guid.NewGuid().ToString();
            seenCategoryIds.Add(category.Id);

            if (!Enum.IsDefined(category.Type))
            {
                category.Type = CategoryType.Shortcut;
            }

            category.Name = string.IsNullOrWhiteSpace(category.Name)
                ? category.Type == CategoryType.Shortcut ? "默认" : "备注"
                : category.Name.Trim();
            category.NoteText ??= string.Empty;
        }

        if (categories.Count == 0)
        {
            categories.Add(new Category
            {
                Name = "默认",
                Type = CategoryType.Shortcut,
                SortOrder = 0
            });
        }

        categories.Sort((left, right) => left.SortOrder.CompareTo(right.SortOrder));
        for (var i = 0; i < categories.Count; i++)
        {
            categories[i].SortOrder = i;
        }

        var items = data.Items ?? [];
        items.RemoveAll(item => item is null);
        data.Items = items;

        var seenItemIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var categoryById = categories.ToDictionary(
            category => category.Id,
            StringComparer.OrdinalIgnoreCase);
        var shortcutCategory = categories.FirstOrDefault(category => category.Type == CategoryType.Shortcut);

        foreach (var item in items)
        {
            var id = item.Id?.Trim();
            item.Id = !string.IsNullOrEmpty(id) && seenItemIds.Add(id)
                ? id
                : Guid.NewGuid().ToString();
            seenItemIds.Add(item.Id);

            item.Path = item.Path?.Trim() ?? string.Empty;
            item.Name = string.IsNullOrWhiteSpace(item.Name)
                ? "未命名项目"
                : item.Name.Trim();
            item.CustomIconPath = string.IsNullOrWhiteSpace(item.CustomIconPath)
                ? null
                : item.CustomIconPath.Trim();

            if (!Enum.IsDefined(item.ItemType))
            {
                item.ItemType = LaunchItemType.Application;
            }

            if (!categoryById.TryGetValue(item.CategoryId?.Trim() ?? string.Empty, out var category)
                || category.Type != CategoryType.Shortcut)
            {
                shortcutCategory ??= AddShortcutCategory(categories);
                category = shortcutCategory;
            }

            item.CategoryId = category.Id;
        }

        var categoryOrderCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items.OrderBy(item => item.SortOrder))
        {
            categoryOrderCounts.TryGetValue(item.CategoryId, out var order);
            item.SortOrder = order;
            categoryOrderCounts[item.CategoryId] = order + 1;
        }

        data.Version = CurrentDataVersion;
        SanitizeSettings(data.Settings);
        return data;
    }

    private static Category AddShortcutCategory(List<Category> categories)
    {
        var category = new Category
        {
            Name = "快捷启动",
            Type = CategoryType.Shortcut,
            SortOrder = categories.Count
        };
        categories.Add(category);
        return category;
    }

    private static void SanitizeSettings(AppSettings settings)
    {
        settings.ExpandedWidth = SanitizeDimension(
            settings.ExpandedWidth,
            MinExpandedWidth,
            MaxExpandedWidth,
            DefaultReplacementWidth);
        if (settings.ExpandedWidth <= 320)
        {
            settings.ExpandedWidth = DefaultReplacementWidth;
        }

        settings.ExpandedHeight = SanitizeDimension(
            settings.ExpandedHeight,
            MinExpandedHeight,
            MaxExpandedHeight,
            480);
        settings.ProximityThreshold = Math.Clamp(
            settings.ProximityThreshold,
            MinProximityThreshold,
            MaxProximityThreshold);

        if (!Enum.IsDefined(settings.SnapEdge))
        {
            settings.SnapEdge = SnapEdge.Right;
        }

        if (!Enum.IsDefined(settings.SummonMode))
        {
            settings.SummonMode = SummonMode.Proximity;
        }

        if (settings.WindowLeft is double left && !double.IsFinite(left))
        {
            settings.WindowLeft = null;
        }

        if (settings.WindowTop is double top && !double.IsFinite(top))
        {
            settings.WindowTop = null;
        }
    }

    private static double SanitizeDimension(
        double value,
        double minimum,
        double maximum,
        double fallback)
    {
        return double.IsFinite(value)
            ? Math.Clamp(value, minimum, maximum)
            : fallback;
    }

    private static AppData CreateDefault()
    {
        var defaultCategory = new Category
        {
            Name = "默认",
            Type = CategoryType.Shortcut,
            SortOrder = 0
        };

        return new AppData
        {
            Version = CurrentDataVersion,
            Categories = [defaultCategory],
            Items = [],
            Settings = new AppSettings()
        };
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup only.
        }
    }
}
