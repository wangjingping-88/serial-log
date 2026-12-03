using System.Text.Json;
using SerialLog.Update;

namespace SerialLog.Tests;

public sealed class UpdateStartupGuardTests
{
    [Fact]
    public void RecognizesOnlyTheUpdaterSwitch_EvenWithoutItsPath()
    {
        Assert.False(UpdateStartupGuard.IsUpdateLaunch(["SerialLog.App.exe", "startup-confirmed.txt"]));
        Assert.True(UpdateStartupGuard.IsUpdateLaunch(["SerialLog.App.exe", "--UPDATE-CONFIRMATION-FILE"]));
    }

    [Fact]
    public async Task WaitsForV041BackupCommitWithoutChangingTheExistingWorkspace()
    {
        using var temp = new TemporaryDirectory();
        var fixture = CreateLegacyLaunch(temp.Path);
        UpdateStartupGuard.ValidateLaunch(fixture.Arguments, fixture.Install, fixture.UpdateRoot);
        Assert.False(File.Exists(fixture.Confirmation));
        Assert.True(UpdateStartupConfirmation.TryConfirmFromCommandLine(fixture.Arguments, fixture.UpdateRoot, out _));
        var originalJob = File.ReadAllText(fixture.JobFile);
        var originalConfirmation = File.ReadAllText(fixture.Confirmation);

        var wait = UpdateStartupGuard.WaitForCommitAsync(fixture.Arguments, fixture.Install + Path.DirectorySeparatorChar,
            fixture.UpdateRoot, TimeSpan.FromSeconds(5));
        Assert.False(wait.IsCompleted);
        Assert.Equal("v5 workspace", File.ReadAllText(fixture.Workspace));
        Assert.True(Directory.Exists(fixture.Backup));

        // 模拟已发布的 v0.4.1 助手：旧协议只有启动确认，提交时删去备份目录。
        Directory.Delete(fixture.Backup, recursive: true);
        await wait;
        Assert.Equal("v5 workspace", File.ReadAllText(fixture.Workspace));
        Assert.Equal(originalJob, File.ReadAllText(fixture.JobFile));
        Assert.Equal(originalConfirmation, File.ReadAllText(fixture.Confirmation));
    }

    [Fact]
    public async Task TimeoutLeavesWorkspaceAndBackupUntouched()
    {
        using var temp = new TemporaryDirectory();
        var fixture = CreateLegacyLaunch(temp.Path);
        File.WriteAllText(fixture.Confirmation, "legacy marker");
        await Assert.ThrowsAsync<TimeoutException>(() => UpdateStartupGuard.WaitForCommitAsync(
            fixture.Arguments, fixture.Install, fixture.UpdateRoot, TimeSpan.FromMilliseconds(20)));

        Assert.Equal("v5 workspace", File.ReadAllText(fixture.Workspace));
        Assert.True(Directory.Exists(fixture.Backup));
    }

    [Fact]
    public async Task AllowsAnAlreadyCommittedJobOnlyAfterLegacyStartupConfirmation()
    {
        using var temp = new TemporaryDirectory();
        var fixture = CreateLegacyLaunch(temp.Path);
        Directory.Delete(fixture.Backup);
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateStartupGuard.WaitForCommitAsync(
            fixture.Arguments, fixture.Install, fixture.UpdateRoot, TimeSpan.Zero));
        Assert.Throws<InvalidDataException>(() => UpdateStartupGuard.ValidateLaunch(
            fixture.Arguments, fixture.Install, fixture.UpdateRoot));

        File.WriteAllText(fixture.Confirmation, "legacy marker");
        await UpdateStartupGuard.WaitForCommitAsync(fixture.Arguments, fixture.Install, fixture.UpdateRoot, TimeSpan.Zero);
        Assert.Equal("v5 workspace", File.ReadAllText(fixture.Workspace));
    }

    [Theory]
    [InlineData("backup")]
    [InlineData("stage")]
    [InlineData("confirmation")]
    [InlineData("install")]
    [InlineData("root")]
    [InlineData("job")]
    [InlineData("missing-path")]
    [InlineData("duplicate-switch")]
    [InlineData("rolled-back")]
    public async Task InvalidOrRolledBackJobCannotBypassTheGuard(string fault)
    {
        using var temp = new TemporaryDirectory();
        var fixture = CreateLegacyLaunch(temp.Path);
        File.WriteAllText(fixture.Confirmation, "legacy marker");
        var arguments = fixture.Arguments;
        var updateRoot = fixture.UpdateRoot;
        switch (fault)
        {
            case "root": updateRoot = Path.Combine(temp.Path, "different-updates"); break;
            case "job": File.Delete(fixture.JobFile); break;
            case "missing-path": arguments = [UpdateStartupConfirmation.ArgumentName]; break;
            case "duplicate-switch": arguments = [.. arguments, .. arguments]; break;
            case "rolled-back":
                Directory.Delete(fixture.Backup);
                Directory.CreateDirectory(fixture.Stage);
                break;
            default:
                var job = UpdateJobStore.Load(fixture.JobFile);
                switch (fault)
                {
                    case "backup": job.BackupDirectory = Path.Combine(temp.Path, ".serial-log-backup-unrelated"); break;
                    case "stage": job.StagingDirectory = Path.Combine(temp.Path, ".serial-log-stage-unrelated"); break;
                    case "confirmation": job.ConfirmationFile = Path.Combine(temp.Path, "another-confirmation.txt"); break;
                    case "install": job.InstallDirectory = Path.Combine(temp.Path, "other-installation"); break;
                }

                UpdateJobStore.Save(fixture.JobFile, job);
                break;
        }

        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateStartupGuard.WaitForCommitAsync(
            arguments, fixture.Install, updateRoot, TimeSpan.Zero));
        Assert.Equal("v5 workspace", File.ReadAllText(fixture.Workspace));
    }

    private static LegacyLaunch CreateLegacyLaunch(string root)
    {
        var token = Guid.NewGuid().ToString("N");
        var install = Path.Combine(root, "SerialLog");
        var stage = Path.Combine(root, $".serial-log-stage-{token}");
        var backup = Path.Combine(root, $".serial-log-backup-{token}");
        var updateRoot = Path.Combine(root, "updates");
        var jobDirectory = Path.Combine(updateRoot, "jobs", token);
        var jobFile = Path.Combine(jobDirectory, "update-job.json");
        var confirmation = Path.Combine(jobDirectory, "startup-confirmed.txt");
        var workspace = Path.Combine(install, "data", "workspace.json");
        Directory.CreateDirectory(jobDirectory);
        Directory.CreateDirectory(backup);
        Directory.CreateDirectory(Path.GetDirectoryName(workspace)!);
        File.WriteAllText(workspace, "v5 workspace");
        File.WriteAllText(Path.Combine(install, UpdatePaths.ApplicationFileName), "new executable");

        // 按 v0.4.1 任务的字段构造，不提供任何新版协议或提交标志。
        File.WriteAllText(jobFile, JsonSerializer.Serialize(new
        {
            CurrentProcessId = 123,
            InstallDirectory = install,
            StagingDirectory = stage,
            BackupDirectory = backup,
            ApplicationFileName = UpdatePaths.ApplicationFileName,
            TargetVersion = "0.4.2",
            ConfirmationFile = confirmation,
            LogFilePath = Path.Combine(updateRoot, "updater.log"),
            UpdateStateFilePath = Path.Combine(updateRoot, "update-state.json")
        }));
        return new LegacyLaunch(install, stage, backup, updateRoot, jobFile, confirmation, workspace);
    }

    private sealed record LegacyLaunch(
        string Install, string Stage, string Backup, string UpdateRoot, string JobFile, string Confirmation, string Workspace)
    {
        public string[] Arguments => ["SerialLog.App.exe", UpdateStartupConfirmation.ArgumentName, Confirmation];
    }
}
