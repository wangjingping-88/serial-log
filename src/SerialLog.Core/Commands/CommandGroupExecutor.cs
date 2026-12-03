namespace SerialLog.Core.Commands;

public static class CommandGroupExecutor
{
    private sealed record PreparedCommand(CommandEntry Entry, byte[]? RawBytes);

    /// <summary>在执行组中的任一命令前确认全部 HEX 内容及目标；文本组不改变原有执行行为。</summary>
    public static void ValidateHex(CommandGroup group, IReadOnlyList<ICommandTarget> targets) =>
        Prepare(group, targets.ToDictionary(target => target.Id));

    public static async Task<CommandGroupExecutionResult> ExecuteAsync(
        CommandGroup group,
        IReadOnlyList<ICommandTarget> targets,
        CancellationToken cancellationToken,
        int repeatCount = 1,
        TimeSpan? loopDelay = null,
        bool infiniteLoop = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var targetMap = targets.ToDictionary(target => target.Id);
        var commands = Prepare(group, targetMap);
        var steps = new List<CommandSendStep>();
        var completedRounds = 0;
        var delayBetweenRounds = loopDelay ?? TimeSpan.Zero;
        repeatCount = Math.Max(1, repeatCount);

        while (infiniteLoop || completedRounds < repeatCount)
        {
            for (var commandIndex = 0; commandIndex < commands.Length; commandIndex++)
            {
                var prepared = commands[commandIndex];
                var command = prepared.Entry.Content;
                var payload = prepared.RawBytes is null
                    ? CommandFormatter.ApplyLineEnding(command, group.LineEnding, group.InterpretEscapes)
                    : null;

                foreach (var targetId in group.TargetIds)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (!targetMap.TryGetValue(targetId, out var target) || !target.IsConnected)
                    {
                        steps.Add(new CommandSendStep(targetId, command, CommandSendStatus.SkippedDisconnected, null));
                        continue;
                    }

                    try
                    {
                        if (prepared.RawBytes is { } bytes)
                            await ((IRawCommandTarget)target).SendRawAsync(bytes, cancellationToken).ConfigureAwait(false);
                        else
                            await target.SendAsync(payload!, cancellationToken).ConfigureAwait(false);
                        steps.Add(new CommandSendStep(targetId, command, CommandSendStatus.Sent, null));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        steps.Add(new CommandSendStep(targetId, command, CommandSendStatus.Failed, ex.Message));
                    }
                }

                if (group.Delay > TimeSpan.Zero && commandIndex < commands.Length - 1)
                {
                    await Task.Delay(group.Delay, cancellationToken).ConfigureAwait(false);
                }
            }

            completedRounds++;
            if ((infiniteLoop || completedRounds < repeatCount) && delayBetweenRounds > TimeSpan.Zero)
            {
                await Task.Delay(delayBetweenRounds, cancellationToken).ConfigureAwait(false);
            }
            else if (infiniteLoop || completedRounds < repeatCount) await Task.Yield();
        }

        return new CommandGroupExecutionResult(steps);
    }

    private static PreparedCommand[] Prepare(CommandGroup group, IReadOnlyDictionary<string, ICommandTarget> targets)
    {
        var entries = group.GetCommandEntries();
        var result = new PreparedCommand[entries.Count];
        var hasHex = false;
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (entry.Format == CommandFormat.Text)
            {
                result[index] = new(entry, null);
                continue;
            }
            if (entry.Format != CommandFormat.Hex)
                throw new InvalidDataException($"第 {index + 1} 条命令的格式未知。");
            if (!HexCodec.TryParse(entry.Content, out var bytes, out var error))
                throw new InvalidDataException($"第 {index + 1} 条 HEX 命令无效：{error}");
            result[index] = new(entry, bytes);
            hasHex = true;
        }
        if (hasHex && group.TargetIds.Any(id => !targets.TryGetValue(id, out var target) || target is not IRawCommandTarget { CanSendRaw: true }))
            throw new InvalidDataException("含 HEX 命令的组只能发送给支持 HEX 的本地串口，不能包含远程或不可用的目标。");
        return result;
    }
}

public sealed record CommandGroupExecutionResult(IReadOnlyList<CommandSendStep> Steps)
{
    public int SentCount => Steps.Count(step => step.Status == CommandSendStatus.Sent);

    public int SkippedCount => Steps.Count(step => step.Status == CommandSendStatus.SkippedDisconnected);

    public int FailedCount => Steps.Count(step => step.Status == CommandSendStatus.Failed);
}

public sealed record CommandSendStep(string TargetId, string Command, CommandSendStatus Status, string? ErrorMessage);

public enum CommandSendStatus
{
    Sent,
    SkippedDisconnected,
    Failed
}
