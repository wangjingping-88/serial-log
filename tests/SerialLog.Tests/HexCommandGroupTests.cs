using System.Collections.Concurrent;
using SerialLog.App.ViewModels;
using SerialLog.Core.Commands;
using SerialLog.Core.Configuration;

namespace SerialLog.Tests;

public sealed class HexCommandGroupTests
{
    [Fact]
    public async Task Mixed_group_keeps_order_and_only_text_applies_escapes_and_line_ending()
    {
        var target = new LocalTarget("local");
        var group = new CommandGroup("mixed", [target.Id], [], TimeSpan.Zero, LineEnding.CrLf)
        {
            CommandEntries = [new(CommandFormat.Text, @"AT\r\n中文"), new(CommandFormat.Hex, "00 0d0A 80 ff"), new(CommandFormat.Text, "LAST")]
        };

        var result = await CommandGroupExecutor.ExecuteAsync(group, [target], default);

        Assert.Equal(3, result.SentCount);
        Assert.Equal(["Text:AT\r\n中文\r\n", "HEX:000D0A80FF", "Text:LAST\r\n"], target.Writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Invalid_hex_or_a_remote_target_prevents_even_the_first_text_write(bool invalidHex)
    {
        var local = new LocalTarget("local");
        var remote = new RemoteTarget("remote");
        IReadOnlyList<ICommandTarget> targets = invalidHex ? [local] : [local, remote];
        var group = new CommandGroup("invalid", targets.Select(t => t.Id).ToArray(), [], TimeSpan.Zero, LineEnding.CrLf)
        {
            CommandEntries = [new(CommandFormat.Text, "DO NOT SEND"), new(CommandFormat.Hex, invalidHex ? "01 A" : "55")]
        };

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => CommandGroupExecutor.ExecuteAsync(group, targets, default));

        Assert.Contains(invalidHex ? "第 2 条 HEX" : "本地串口", error.Message);
        Assert.Empty(local.Writes);
        Assert.Empty(remote.Writes);
    }

    [Fact]
    public async Task Invalid_hex_in_a_later_item_prevents_the_queue_from_partially_running()
    {
        var local = new LocalTarget("local");
        var first = Group("第一组", local.Id);
        var bad = Group("错误组", local.Id);
        bad.AddCommandEntry(new(CommandFormat.Hex, "GG"));
        using var scheduler = new CommandGroupSchedulerViewModel([first, bad], () => [local], _ => { });
        scheduler.AddToQueue(first);
        scheduler.AddToQueue(bad);

        await scheduler.StartQueueAsync();

        Assert.Contains("第 2 项", scheduler.QueueStatus);
        Assert.Contains("第 2 条 HEX", scheduler.QueueStatus);
        Assert.Empty(local.Writes);
        Assert.False(scheduler.HasRunningTasks);
    }

    [Fact]
    public async Task Remote_target_not_in_available_list_cannot_silently_pass_hex_queue_preflight()
    {
        var local = new LocalTarget("local");
        var remote = new RemoteTarget("remote");
        var first = Group("先发文本", local.Id);
        var mixed = Group("混合目标", local.Id);
        mixed.Targets.Add(new(remote.Id, remote.Id, true));
        mixed.AddCommandEntry(new(CommandFormat.Hex, "FF"));
        using var scheduler = new CommandGroupSchedulerViewModel([first, mixed], () => [local], _ => { },
            hexCapabilityTargets: () => [local, remote]);
        scheduler.AddToQueue(first);
        scheduler.AddToQueue(mixed);

        await scheduler.StartQueueAsync();

        Assert.Contains("远程", scheduler.QueueStatus);
        Assert.Empty(local.Writes);
        Assert.Empty(remote.Writes);
    }

    [Fact]
    public async Task Mixed_queue_uses_the_starting_snapshot_even_after_changing_the_later_entry()
    {
        var local = new LocalTarget("local", holdFirst: true);
        var first = Group("第一组", local.Id);
        var mixed = Group("混合组", local.Id);
        mixed.LoopCount = 2;
        mixed.AddCommandEntry(new(CommandFormat.Hex, "80 FF"));
        using var scheduler = new CommandGroupSchedulerViewModel([first, mixed], () => [local], _ => { });
        scheduler.AddToQueue(first);
        scheduler.AddToQueue(mixed);

        var run = scheduler.StartQueueAsync();
        await local.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        mixed.ReplaceCommandEntry(1, new(CommandFormat.Text, "CHANGED"));
        local.Release.TrySetResult();
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["Text:第一组", "Text:混合组", "HEX:80FF", "Text:混合组", "HEX:80FF"], local.Writes);
        Assert.Contains("2/2", scheduler.QueueStatus);
    }

    [Fact]
    public void Editor_tracks_types_through_duplicate_content_reorder_replace_and_configuration()
    {
        var group = new CommandGroupEditorViewModel();
        group.Commands.Add("AB");
        group.AddCommandEntry(new(CommandFormat.Hex, "AB"));
        group.Commands.Move(1, 0);
        var config = group.ToConfig();
        Assert.Equal([CommandFormat.Hex, CommandFormat.Text], config.GetCommandEntries().Select(c => c.Format));
        Assert.Empty(config.Commands); // 旧版本不得把二进制转成文本或执行缩水的命令组。

        var restored = new CommandGroupEditorViewModel(config);
        restored.ReplaceCommandEntry(0, new(CommandFormat.Text, "CD"));
        restored.Commands.RemoveAt(1);
        Assert.Equal(new CommandEntry(CommandFormat.Text, "CD"), Assert.Single(restored.CommandEntries));
        Assert.Null(restored.ToConfig().CommandEntries);
        Assert.Equal("CD", Assert.Single(restored.ToConfig().Commands));
        Assert.Equal(CommandFormat.Hex, group.CommandEntries[0].Format);
    }

    private static CommandGroupEditorViewModel Group(string name, string target)
    {
        var group = new CommandGroupEditorViewModel(new CommandGroupConfig
        {
            Name = name, Commands = [name], LineEnding = LineEnding.None,
            DelayMilliseconds = 0, LoopIntervalMilliseconds = 0
        });
        group.Targets.Add(new(target, target, true));
        return group;
    }

    private class RemoteTarget(string id) : ICommandTarget
    {
        public string Id { get; } = id;
        public bool IsConnected => true;
        public ConcurrentQueue<string> Writes { get; } = new();
        public virtual Task SendAsync(string payload, CancellationToken cancellationToken)
        {
            Writes.Enqueue("Text:" + payload);
            return Task.CompletedTask;
        }
    }

    private sealed class LocalTarget(string id, bool holdFirst = false) : RemoteTarget(id), IRawCommandTarget
    {
        public bool CanSendRaw => true;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async Task SendAsync(string payload, CancellationToken cancellationToken)
        {
            await base.SendAsync(payload, cancellationToken);
            if (holdFirst && Entered.TrySetResult()) await Release.Task.WaitAsync(cancellationToken);
        }
        public Task SendRawAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken)
        {
            Writes.Enqueue("HEX:" + Convert.ToHexString(payload.Span));
            return Task.CompletedTask;
        }
    }
}
