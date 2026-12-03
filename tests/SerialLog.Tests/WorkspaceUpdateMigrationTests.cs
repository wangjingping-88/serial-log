using System.Text.Json;
using SerialLog.App.ViewModels;
using SerialLog.Core.Commands;
using SerialLog.Core.Configuration;
using SerialLog.Update;

namespace SerialLog.Tests;

public sealed class WorkspaceUpdateMigrationTests
{
    [Fact]
    public async Task Unconfirmed_update_and_rollback_leave_v5_bytes_readable_by_the_old_application()
    {
        using var folder = new TemporaryDirectory();
        var (install, stage, backup, path) = SetUpUpdate(folder.Path);
        var originalBytes = File.ReadAllBytes(path);
        var transaction = new DirectorySwapTransaction(install, stage, backup);
        await transaction.ApplyAsync();

        var loaded = WorkspaceCatalogStore.Load(path, persistMigration: false);
        Assert.Equal(6, loaded.FormatVersion);
        Assert.Equal(new CommandEntry(CommandFormat.Text, "AA FF"),
            Assert.Single(Assert.Single(loaded.Workspaces).Configuration.GetCommandHistoryEntries()));
        using (var manager = new TestWorkspaceManager(path, startTimers: false, deferPersistence: true))
        {
            // 同时覆盖自动保存所用的经理回调以及退出前显式保存。
            manager.Rename(manager.Active, "试启动期间的修改");
            manager.Save();
            Assert.Equal(originalBytes, File.ReadAllBytes(path));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.bak"));
        }

        await transaction.RollbackAsync();
        Assert.Equal(5, ReadFormatVersion(path));
        Assert.Equal(originalBytes, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.bak"));
    }

    [Fact]
    public async Task Committed_update_preserves_exact_v5_backup_then_allows_v6_saves()
    {
        using var folder = new TemporaryDirectory();
        var (install, stage, backup, path) = SetUpUpdate(folder.Path);
        var originalBytes = File.ReadAllBytes(path);
        var transaction = new DirectorySwapTransaction(install, stage, backup);
        await transaction.ApplyAsync();
        using var manager = new TestWorkspaceManager(path, startTimers: false, deferPersistence: true);
        Assert.Equal(5, ReadFormatVersion(path));

        transaction.Commit();
        manager.EnablePersistenceAfterUpdate();
        manager.EnablePersistenceAfterUpdate();
        Assert.Equal(6, ReadFormatVersion(path));
        Assert.Equal(originalBytes, File.ReadAllBytes(
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!, "workspace.json.v5-*.bak"))));

        manager.Rename(manager.Active, "升级后工作区");
        var saved = Assert.Single(WorkspaceCatalogStore.Load(path).Workspaces);
        Assert.Equal("升级后工作区", saved.Name);
        Assert.Equal(new CommandEntry(CommandFormat.Text, "AA FF"),
            Assert.Single(saved.Configuration.GetCommandHistoryEntries()));
    }

    [Fact]
    public void Failed_migration_keeps_saves_deferred_even_after_the_file_is_unlocked()
    {
        using var folder = new TemporaryDirectory();
        var (_, _, _, path) = SetUpUpdate(folder.Path);
        var originalBytes = File.ReadAllBytes(path);
        using var manager = new TestWorkspaceManager(path, startTimers: false, deferPersistence: true);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => manager.EnablePersistenceAfterUpdate());

        manager.Rename(manager.Active, "迁移失败后尝试保存");
        manager.Save();
        Assert.Equal(5, ReadFormatVersion(path));
        Assert.Equal(originalBytes, File.ReadAllBytes(path));
    }

    private static (string Install, string Stage, string Backup, string Workspace) SetUpUpdate(string root)
    {
        var install = Path.Combine(root, "serial-log");
        var stage = Path.Combine(root, ".serial-log-stage-test");
        var backup = Path.Combine(root, ".serial-log-backup-test");
        var workspace = Path.Combine(install, "data", "workspace.json");
        Directory.CreateDirectory(stage);
        Directory.CreateDirectory(Path.GetDirectoryName(workspace)!);
        File.WriteAllText(workspace, """
            {
              "FormatVersion": 5,
              "CurrentWorkspaceId": "7a491f2cd9bd477bb88d55a3b4eedc95",
              "Workspaces": [
                {
                  "Id": "7a491f2cd9bd477bb88d55a3b4eedc95",
                  "Name": "原工作区",
                  "Configuration": {
                    "PageCount": 1,
                    "CommandHistory": [ "AA FF" ]
                  }
                }
              ]
            }
            """);
        return (install, stage, backup, workspace);
    }

    private static int ReadFormatVersion(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("FormatVersion").GetInt32();
    }
}
