using System.IO;
using WpfApp1.Models;
using WpfApp1.Services;

namespace WpfApp1.Tests;

public sealed class DataStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "QuickDock.Tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Save_FirstTime_CreatesPrimaryFileWithoutTemporaryFiles()
    {
        var store = new DataStore(_directory);

        var result = store.Save(CreateData("first"));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(File.Exists(store.DataFilePath));
        Assert.False(File.Exists(store.BackupFilePath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void Save_ExistingFile_RotatesPreviousDataToBackup()
    {
        var store = new DataStore(_directory);
        Assert.True(store.Save(CreateData("first")).Success);

        var result = store.Save(CreateData("second"));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("second", store.Load().Items.Single().Name);
        Assert.Contains("first", File.ReadAllText(store.BackupFilePath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public void Load_CorruptPrimary_RecoversBackupAndPreservesCorruptFile()
    {
        var store = new DataStore(_directory);
        Assert.True(store.Save(CreateData("backup-item")).Success);
        Assert.True(store.Save(CreateData("current-item")).Success);
        File.WriteAllText(store.DataFilePath, "{ this is not json");

        var recovered = store.Load();

        Assert.Equal("backup-item", recovered.Items.Single().Name);
        var corruptFile = Assert.Single(Directory.GetFiles(_directory, "data.json.corrupt-*"));
        Assert.Contains("not json", File.ReadAllText(corruptFile));

        Assert.True(store.Save(CreateData("replacement")).Success);
        Assert.Contains("backup-item", File.ReadAllText(store.BackupFilePath));
        Assert.Equal("replacement", store.Load().Items.Single().Name);
    }

    [Fact]
    public void Save_WhenCorruptPrimaryCannotBeMoved_DoesNotOverwriteValidBackup()
    {
        var store = new DataStore(_directory);
        Assert.True(store.Save(CreateData("backup-item")).Success);
        Assert.True(store.Save(CreateData("current-item")).Success);
        File.WriteAllText(store.DataFilePath, "{ corrupt");

        using (File.Open(store.DataFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal("backup-item", store.Load().Items.Single().Name);
        }

        var result = store.Save(CreateData("replacement"));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Contains("backup-item", File.ReadAllText(store.BackupFilePath));
        Assert.Equal("replacement", store.Load().Items.Single().Name);
    }

    [Theory]
    [InlineData("top")]
    [InlineData("bottom")]
    public void Load_LegacySnapEdgeValues_MapsToRight(string legacyValue)
    {
        var store = new DataStore(_directory);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            store.DataFilePath,
            $$"""
            {
              "settings": {
                "snapEdge": "{{legacyValue}}"
              }
            }
            """);

        var data = store.Load();

        Assert.Equal(SnapEdge.Right, data.Settings.SnapEdge);
    }

    [Fact]
    public void Load_NullCollectionsAndSettings_AreNormalized()
    {
        var store = new DataStore(_directory);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            store.DataFilePath,
            """
            {
              "categories": null,
              "items": null,
              "settings": null
            }
            """);

        var data = store.Load();

        var category = Assert.Single(data.Categories);
        Assert.Equal(CategoryType.Shortcut, category.Type);
        Assert.Empty(data.Items);
        Assert.NotNull(data.Settings);
    }

    [Fact]
    public void Load_InvalidData_IsClampedAndOrphanItemsAreAssignedToShortcutCategory()
    {
        var store = new DataStore(_directory);
        Directory.CreateDirectory(_directory);
        File.WriteAllText(
            store.DataFilePath,
            """
            {
              "categories": [
                { "id": "cat-1", "name": "   ", "type": 0, "sortOrder": 7 }
              ],
              "items": [
                {
                  "id": "item-1",
                  "name": "   ",
                  "path": "  C:\\apps\\one.exe  ",
                  "categoryId": "missing",
                  "itemType": 99,
                  "sortOrder": 9
                },
                {
                  "id": "item-1",
                  "name": "second",
                  "path": "C:\\apps\\two.exe",
                  "categoryId": "cat-1",
                  "itemType": 2,
                  "sortOrder": 1
                }
              ],
              "settings": {
                "expandedWidth": 9999,
                "expandedHeight": -5,
                "proximityThreshold": 100,
                "snapEdge": "top",
                "summonMode": 99
              }
            }
            """);

        var data = store.Load();

        var category = Assert.Single(data.Categories);
        Assert.Equal("默认", category.Name);
        Assert.Equal(0, category.SortOrder);

        Assert.Equal(2, data.Items.Count);
        Assert.All(data.Items, item => Assert.Equal(category.Id, item.CategoryId));
        Assert.NotEqual(data.Items[0].Id, data.Items[1].Id);
        Assert.Equal("未命名项目", data.Items.Single(item => item.Path.EndsWith("one.exe")).Name);
        Assert.Equal(LaunchItemType.Application, data.Items.Single(item => item.Path.EndsWith("one.exe")).ItemType);
        Assert.Equal("C:\\apps\\one.exe", data.Items.Single(item => item.Path.EndsWith("one.exe")).Path);

        Assert.Equal(800, data.Settings.ExpandedWidth);
        Assert.Equal(360, data.Settings.ExpandedHeight);
        Assert.Equal(30, data.Settings.ProximityThreshold);
        Assert.Equal(SnapEdge.Right, data.Settings.SnapEdge);
        Assert.Equal(SummonMode.Proximity, data.Settings.SummonMode);
    }

    [Fact]
    public void Save_WhenDirectoryCannotBeCreated_ReturnsFailure()
    {
        Directory.CreateDirectory(_directory);
        var blockingPath = Path.Combine(_directory, "not-a-directory");
        File.WriteAllText(blockingPath, "blocked");
        var store = new DataStore(blockingPath);

        var result = store.Save(CreateData("cannot-save"));

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    private static AppData CreateData(string itemName)
    {
        var category = new Category { Name = "默认", Type = CategoryType.Shortcut };
        return new AppData
        {
            Categories = [category],
            Items =
            [
                new LaunchItem
                {
                    Name = itemName,
                    Path = @"C:\apps\sample.exe",
                    ItemType = LaunchItemType.Application,
                    CategoryId = category.Id
                }
            ],
            Settings = new AppSettings()
        };
    }
}
