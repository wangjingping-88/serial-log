using System.Diagnostics;

namespace SerialLog.Update;

/// <summary>等待旧版更新助手提交目录切换，再允许新版写入便携数据。</summary>
public static class UpdateStartupGuard
{
    private const string ConfirmationFileName = "startup-confirmed.txt";
    private const string JobFileName = "update-job.json";
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    public static bool IsUpdateLaunch(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments.Any(IsConfirmationArgument);
    }

    /// <summary>在写入旧版启动确认文件之前，只读核验任务和仍等待提交的目录。</summary>
    public static void ValidateLaunch(IReadOnlyList<string> arguments, string applicationDirectory, string updateRoot)
    {
        var launch = ReadLaunch(arguments, applicationDirectory, updateRoot);
        if (!IsPlainDirectory(launch.Backup))
        {
            throw new InvalidDataException("更新任务缺少尚未提交的旧版备份目录。");
        }

        // 允许确认文件尚不存在，但不能让旧版确认协议跟随链接写入其他位置。
        _ = IsPlainFile(launch.Confirmation);
    }

    /// <summary>旧版助手不会写提交标志；已确认后，等待该任务唯一的旧版备份目录消失。</summary>
    public static async Task WaitForCommitAsync(
        IReadOnlyList<string> arguments,
        string applicationDirectory,
        string updateRoot,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();
        var launch = ReadLaunch(arguments, applicationDirectory, updateRoot);
        if (!IsPlainFile(launch.Confirmation))
        {
            throw new InvalidDataException("新版启动确认文件不存在，不能继续加载工作区。");
        }

        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsPlainDirectory(launch.Backup))
            {
                // 回滚同样会移走旧版备份，但此时新版已回到暂存目录。
                RequireApplied(launch.Install, launch.Stage);
                return;
            }

            var remaining = timeout - Stopwatch.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException("更新助手尚未清理旧版备份，未加载或修改工作区。请在更新助手退出后手动重新启动 Serial Log。");
            }

            await Task.Delay(remaining < PollInterval ? remaining : PollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private static (string Confirmation, string Install, string Stage, string Backup) ReadLaunch(
        IReadOnlyList<string> arguments, string applicationDirectory, string updateRoot)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string? confirmation = null;
        for (var index = 0; index < arguments.Count; index++)
        {
            if (!IsConfirmationArgument(arguments[index])) continue;
            if (confirmation is not null || index + 1 >= arguments.Count)
            {
                throw new InvalidDataException("新版启动确认参数重复或缺少确认文件路径。");
            }

            confirmation = FullPath(arguments[++index]);
        }

        var jobDirectory = confirmation is null ? null : Path.GetDirectoryName(confirmation);
        var jobsRoot = jobDirectory is null ? null : Path.GetDirectoryName(jobDirectory);
        if (confirmation is null || jobDirectory is null || jobsRoot is null ||
            !PathEquals(Path.GetFileName(confirmation), ConfirmationFileName) ||
            !Guid.TryParseExact(Path.GetFileName(jobDirectory), "N", out var token) ||
            !UpdatePaths.GetStartupConfirmationRoots(updateRoot).Any(root => PathEquals(jobsRoot, Path.Combine(root, "jobs"))))
        {
            throw new InvalidDataException("启动确认文件不属于 Serial Log 更新任务目录。");
        }

        var jobFile = Path.Combine(jobDirectory, JobFileName);
        if (!IsPlainDirectory(jobsRoot) || !IsPlainDirectory(jobDirectory) || !IsPlainFile(jobFile))
        {
            throw new InvalidDataException("启动确认目录缺少对应的更新任务文件。");
        }

        var install = FullPath(applicationDirectory);
        var installParent = Path.GetDirectoryName(install) ?? throw new InvalidDataException("安装目录没有有效的父目录。");
        var stage = Path.Combine(installParent, $".serial-log-stage-{token:N}");
        var backup = Path.Combine(installParent, $".serial-log-backup-{token:N}");
        var job = UpdateJobStore.Load(jobFile);
        if (!PathEquals(FullPath(job.InstallDirectory), install) ||
            !PathEquals(FullPath(job.StagingDirectory), stage) ||
            !PathEquals(FullPath(job.BackupDirectory), backup) ||
            !PathEquals(FullPath(job.ConfirmationFile), confirmation) ||
            !string.Equals(job.ApplicationFileName, UpdatePaths.ApplicationFileName, StringComparison.Ordinal))
        {
            throw new InvalidDataException("更新任务与当前安装目录或备份目录不匹配。");
        }

        RequireApplied(install, stage);
        return (confirmation, install, stage, backup);
    }

    private static void RequireApplied(string install, string stage)
    {
        if (ReadAttributes(stage) is not null || !IsPlainDirectory(install) ||
            !IsPlainFile(Path.Combine(install, UpdatePaths.ApplicationFileName)))
        {
            throw new InvalidDataException("更新任务尚未切换到新版，或安装目录已恢复到旧版。");
        }
    }

    private static bool IsConfirmationArgument(string value) =>
        string.Equals(value, UpdateStartupConfirmation.ArgumentName, StringComparison.OrdinalIgnoreCase);

    private static string FullPath(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value))
        {
            throw new InvalidDataException("更新任务缺少完整的文件路径。");
        }

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
    }

    private static bool PathEquals(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool IsPlainDirectory(string path) => MatchesEntryType(path, FileAttributes.Directory);

    private static bool IsPlainFile(string path) => MatchesEntryType(path, 0);

    private static bool MatchesEntryType(string path, FileAttributes expectedType)
    {
        var attributes = ReadAttributes(path);
        if (attributes is null) return false;
        if ((attributes.Value & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != expectedType)
        {
            throw new InvalidDataException($"更新任务的路径不是预期的文件或目录：{path}");
        }

        return true;
    }

    private static FileAttributes? ReadAttributes(string path)
    {
        // 不使用 Directory.Exists：权限错误不能视为“备份已删除”。
        try { return File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }
}
