using QuickMacro.Models;
using QuickMacro.Services;

namespace QuickMacro.Tests;

public sealed class ReviewRegressionTests
{
    [Fact]
    public void Adding_an_app_uses_free_space_without_moving_existing_tiles()
    {
        var existing = new WorkspaceItem { Width = 65, Height = 100 };
        var added = new WorkspaceItem();
        List<WorkspaceItem> items = [existing];
        WorkspaceLayout.Add(items, added);
        Assert.Equal((0, 0, 65, 100), Bounds(existing));
        Assert.Equal((65, 0, 35, 100), Bounds(added));
    }

    [Fact]
    public void Full_layout_splits_only_one_tile()
    {
        var first = new WorkspaceItem { Width = 70 };
        var second = new WorkspaceItem { X = 70, Width = 30 };
        var added = new WorkspaceItem();
        List<WorkspaceItem> items = [first, second];
        WorkspaceLayout.Add(items, added);
        Assert.Equal((70, 0, 30, 100), Bounds(second));
        Assert.Equal((0, 0, 70, 50), Bounds(first));
        Assert.Equal((0, 50, 70, 50), Bounds(added));
    }

    [Fact]
    public void Auto_layout_has_no_gaps_or_overlaps_for_supported_counts()
    {
        var items = new List<WorkspaceItem>();
        for (int count = 1; count <= 144; count++)
        {
            items.Add(new WorkspaceItem());
            WorkspaceLayout.Arrange(items);
            Assert.Equal(10000, items.Sum(item => item.Width * item.Height));
            for (int i = 0; i < items.Count; i++)
            {
                var tile = items[i];
                Assert.InRange(tile.Width, 8, 100 - tile.X);
                Assert.InRange(tile.Height, 8, 100 - tile.Y);
                var rect = new Rectangle(tile.X, tile.Y, tile.Width, tile.Height);
                for (int j = 0; j < i; j++)
                {
                    var other = items[j];
                    Assert.False(rect.IntersectsWith(new Rectangle(other.X, other.Y, other.Width, other.Height)));
                }
            }
        }
    }

    [Fact]
    public void Failed_save_restores_entries_settings_and_workspace_state()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var repo = new Repository(dir);
        try
        {
            var config = repo.Load().Configuration;
            config.Entries.Add(new LauncherEntry { Name = "Editor", TargetPath = "editor.exe" });
            repo.Save(config);
            config.Entries.Clear();
            config.Settings.EnableAllShortcuts = false;
            config.Workspaces.Add(new Workspace());
            repo.Fail = true;
            Assert.ThrowsAny<IOException>(() => repo.Save(config));
            Assert.Equal("Editor", Assert.Single(config.Entries).Name);
            Assert.True(config.Settings.EnableAllShortcuts);
            Assert.Empty(config.Workspaces);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Future_schema_survives_a_save_attempt()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var repo = new Repository(dir.FullName);
            const string json = "{\"SchemaVersion\":999}";
            File.WriteAllText(repo.FilePath, json);
            var result = repo.Load();
            Assert.NotNull(result.Warning);
            Assert.Throws<InvalidDataException>(() => repo.Save(result.Configuration));
            Assert.Equal(json, File.ReadAllText(repo.FilePath));
        }
        finally { dir.Delete(true); }
    }

    private static (int, int, int, int) Bounds(WorkspaceItem item)
        => (item.X, item.Y, item.Width, item.Height);

    private sealed class Repository(string directory) : ConfigurationRepository
    {
        public bool Fail { get; set; }
        public override string DirectoryPath => directory;
        public override string FilePath => Fail ? Path.Combine(directory, "missing", "config.json") : base.FilePath;
    }
}
