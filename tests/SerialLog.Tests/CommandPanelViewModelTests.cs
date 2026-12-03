using System.Collections.ObjectModel;
using System.Xml.Linq;
using SerialLog.App.ViewModels;
using SerialLog.Core.Collaboration;
using SerialLog.Core.Commands;

namespace SerialLog.Tests;

public class CommandPanelViewModelTests
{
    [Fact]
    public void Selected_imported_at_command_fills_group_editor_before_adding()
    {
        var serialWindows = new ObservableCollection<SerialWindowViewModel>
        {
            new("center", "中心"),
            new("r1", "R1")
        };
        var statusText = string.Empty;
        using var viewModel = new CommandPanelViewModel(serialWindows, text => statusText = text);

        viewModel.AddCommandGroupCommand.Execute(null);
        viewModel.ImportedAtCommands.Add("AT+SEND=<addr[0-65535]>,<len[1-300]>,<data>");
        viewModel.SelectedAtCommand = viewModel.ImportedAtCommands.Single();

        viewModel.AddAtCommandToGroupCommand.Execute(null);

        Assert.NotNull(viewModel.SelectedCommandGroup);
        Assert.Equal("AT+SEND=<addr[0-65535]>,<len[1-300]>,<data>", viewModel.SelectedCommandGroup.NewCommand);
        Assert.Empty(viewModel.SelectedCommandGroup.Commands);
        Assert.Contains("填入", statusText);
    }

    [Fact]
    public void Command_group_targets_track_serial_window_collection()
    {
        var serialWindows = new ObservableCollection<SerialWindowViewModel>
        {
            new("center", "中心")
        };
        using var viewModel = new CommandPanelViewModel(serialWindows, _ => { }, confirmDelete: (_, _) => true);

        viewModel.AddCommandGroupCommand.Execute(null);
        serialWindows.Add(new SerialWindowViewModel("r1", "R1"));

        Assert.NotNull(viewModel.SelectedCommandGroup);
        Assert.Equal(["center", "r1"], viewModel.SelectedCommandGroup.Targets.Select(target => target.TargetId));
    }

    [Fact]
    public void Selected_history_command_does_not_clear_command_text_when_selection_is_cleared()
    {
        var serialWindows = new ObservableCollection<SerialWindowViewModel>();
        using var viewModel = new CommandPanelViewModel(serialWindows, _ => { }, confirmDelete: (_, _) => true);

        viewModel.SelectedHistoryCommand = "AT+FREQ=490000000";
        Assert.Equal("AT+FREQ=490000000", viewModel.CommandText);

        viewModel.CommandText = "AT+SEND=981,4,11223344";
        viewModel.SelectedHistoryCommand = null;

        Assert.Equal("AT+SEND=981,4,11223344", viewModel.CommandText);
    }

    [Fact]
    public void Selected_history_command_fills_active_group_editor_on_group_tab()
    {
        var serialWindows = new ObservableCollection<SerialWindowViewModel>();
        using var viewModel = new CommandPanelViewModel(serialWindows, _ => { });

        viewModel.AddCommandGroupCommand.Execute(null);
        viewModel.SelectedCommandPanelTabIndex = 1;
        viewModel.SelectedHistoryCommand = "AT+SEND=981,4,11223344";

        Assert.NotNull(viewModel.SelectedCommandGroup);
        Assert.Equal(string.Empty, viewModel.CommandText);
        Assert.Equal("AT+SEND=981,4,11223344", viewModel.SelectedCommandGroup.NewCommand);
        Assert.Empty(viewModel.SelectedCommandGroup.Commands);
    }

    [Fact]
    public void Imported_command_fills_the_current_active_editor()
    {
        using var viewModel = new CommandPanelViewModel(new ObservableCollection<SerialWindowViewModel>(), _ => { });

        viewModel.ApplyCommandToActiveEditor("AT+FREQ=490000000");
        Assert.Equal("AT+FREQ=490000000", viewModel.CommandText);

        viewModel.AddCommandGroupCommand.Execute(null);
        viewModel.SelectedCommandPanelTabIndex = 1;
        viewModel.ApplyCommandToActiveEditor("AT+SEND=981,4,11223344");

        Assert.Equal("AT+SEND=981,4,11223344", viewModel.SelectedCommandGroup!.NewCommand);
    }

    [Fact]
    public void Imported_command_can_be_edited_in_place()
    {
        var statusText = string.Empty;
        using var viewModel = new CommandPanelViewModel(
            new ObservableCollection<SerialWindowViewModel>(),
            text => statusText = text,
            editImportedAtCommand: _ => "  AT+FREQ=490000000  ");
        viewModel.ImportedAtCommands.Add("AT+FREQ=<frequency>");

        viewModel.EditImportedAtCommandCommand.Execute("AT+FREQ=<frequency>");

        Assert.Equal(["AT+FREQ=490000000"], viewModel.ImportedAtCommands);
        Assert.Equal("AT+FREQ=490000000", viewModel.SelectedAtCommand);
        Assert.Contains("已编辑", statusText);
    }

    [Fact]
    public void History_command_can_be_removed_without_overwriting_editor()
    {
        var statusText = string.Empty;
        using var viewModel = new CommandPanelViewModel(new ObservableCollection<SerialWindowViewModel>(), text => statusText = text);
        viewModel.CommandHistory.Add("AT+ONE");
        viewModel.CommandHistory.Add("AT+TWO");
        viewModel.SelectedHistoryCommand = "AT+TWO";
        viewModel.CommandText = "AT+KEEP";

        viewModel.RemoveCommandHistoryItemCommand.Execute("AT+TWO");

        Assert.Equal(["AT+ONE"], viewModel.CommandHistory);
        Assert.Null(viewModel.SelectedHistoryCommand);
        Assert.Equal("AT+KEEP", viewModel.CommandText);
        Assert.Contains("AT+TWO", statusText);
    }

    [Fact]
    public void Target_select_all_only_changes_command_capable_windows()
    {
        var local = new SerialWindowViewModel("local", "Local");
        var secondLocal = new SerialWindowViewModel("r1", "R1");
        var serialWindows = new ObservableCollection<SerialWindowViewModel> { local, secondLocal };
        using var viewModel = new CommandPanelViewModel(serialWindows, _ => { });

        viewModel.IsAllSingleCommandTargetsSelected = true;

        Assert.True(local.IsSelectedForSend);
        Assert.True(secondLocal.IsSelectedForSend);
        Assert.True(viewModel.IsAllSingleCommandTargetsSelected);
    }

    [Fact]
    public void Group_target_select_all_updates_every_group_target()
    {
        var serialWindows = new ObservableCollection<SerialWindowViewModel>
        {
            new("center", "Center"),
            new("r1", "R1")
        };
        using var viewModel = new CommandPanelViewModel(serialWindows, _ => { });
        viewModel.AddCommandGroupCommand.Execute(null);

        viewModel.IsAllCommandGroupTargetsSelected = true;

        Assert.All(viewModel.SelectedCommandGroup!.Targets, target => Assert.True(target.IsSelected));
        Assert.True(viewModel.IsAllCommandGroupTargetsSelected);
    }

    [Fact]
    public void Imported_at_command_sets_can_be_switched_without_mixing_commands()
    {
        var serialWindows = new ObservableCollection<SerialWindowViewModel>();
        using var viewModel = new CommandPanelViewModel(serialWindows, _ => { });

        viewModel.SelectedAtCommandSet.Name = "网关";
        viewModel.ImportedAtCommands.Add("AT+GATEWAY");

        viewModel.AddAtCommandSetCommand.Execute(null);
        Assert.Equal("命令集 2", viewModel.SelectedAtCommandSet.Name);
        Assert.Empty(viewModel.ImportedAtCommands);

        viewModel.SelectedAtCommandSet.Name = "Mesh";
        viewModel.ImportedAtCommands.Add("AT+MESH");

        viewModel.SelectedAtCommandSet = viewModel.ImportedAtCommandSets.Single(set => set.Name == "网关");

        Assert.Equal(["AT+GATEWAY"], viewModel.ImportedAtCommands);

        viewModel.SelectedAtCommandSet = viewModel.ImportedAtCommandSets.Single(set => set.Name == "Mesh");

        Assert.Equal(["AT+MESH"], viewModel.ImportedAtCommands);
    }

    [Fact]
    public void Imported_at_command_set_delete_keeps_at_least_one_set()
    {
        var serialWindows = new ObservableCollection<SerialWindowViewModel>();
        using var viewModel = new CommandPanelViewModel(serialWindows, _ => { }, confirmDelete: (_, _) => true);

        viewModel.ImportedAtCommands.Add("AT+ONE");
        viewModel.AddAtCommandSetCommand.Execute(null);
        viewModel.ImportedAtCommands.Add("AT+TWO");

        viewModel.DeleteAtCommandSetCommand.Execute(null);

        Assert.Single(viewModel.ImportedAtCommandSets);
        Assert.Equal(["AT+ONE"], viewModel.ImportedAtCommands);

        viewModel.DeleteAtCommandSetCommand.Execute(null);

        Assert.Single(viewModel.ImportedAtCommandSets);
    }

    [Fact]
    public void Imported_at_command_set_delete_selects_remaining_next_set()
    {
        var serialWindows = new ObservableCollection<SerialWindowViewModel>();
        using var viewModel = new CommandPanelViewModel(serialWindows, _ => { }, confirmDelete: (_, _) => true);

        viewModel.SelectedAtCommandSet.Name = "默认";
        viewModel.ImportedAtCommands.Add("AT+DEFAULT");
        viewModel.AddAtCommandSetCommand.Execute(null);
        viewModel.SelectedAtCommandSet.Name = "Mesh命令集";
        viewModel.ImportedAtCommands.Add("AT+MESH");

        viewModel.SelectedAtCommandSet = viewModel.ImportedAtCommandSets.Single(set => set.Name == "默认");
        viewModel.DeleteAtCommandSetCommand.Execute(null);

        Assert.Single(viewModel.ImportedAtCommandSets);
        Assert.Equal("Mesh命令集", viewModel.SelectedAtCommandSet.Name);
        Assert.Equal(["AT+MESH"], viewModel.ImportedAtCommands);
        Assert.Equal("AT+MESH", viewModel.SelectedAtCommand);
    }

    [Fact]
    public void Imported_at_command_set_delete_cancel_keeps_current_set()
    {
        var serialWindows = new ObservableCollection<SerialWindowViewModel>();
        using var viewModel = new CommandPanelViewModel(serialWindows, _ => { }, confirmDelete: (_, _) => false);

        viewModel.SelectedAtCommandSet.Name = "默认";
        viewModel.ImportedAtCommands.Add("AT+DEFAULT");
        viewModel.AddAtCommandSetCommand.Execute(null);
        viewModel.SelectedAtCommandSet.Name = "Mesh";
        viewModel.ImportedAtCommands.Add("AT+MESH");

        viewModel.DeleteAtCommandSetCommand.Execute(null);

        Assert.Equal(2, viewModel.ImportedAtCommandSets.Count);
        Assert.Equal("Mesh", viewModel.SelectedAtCommandSet.Name);
        Assert.Equal(["AT+MESH"], viewModel.ImportedAtCommands);
    }

    [Fact]
    public void Command_group_delete_cancel_keeps_current_group()
    {
        var serialWindows = new ObservableCollection<SerialWindowViewModel>();
        using var viewModel = new CommandPanelViewModel(serialWindows, _ => { }, confirmDelete: (_, _) => false);

        viewModel.AddCommandGroupCommand.Execute(null);
        viewModel.SelectedCommandGroup!.Name = "中心命令组";

        viewModel.DeleteCommandGroupCommand.Execute(null);

        Assert.Single(viewModel.CommandGroups);
        Assert.Equal("中心命令组", viewModel.SelectedCommandGroup!.Name);
    }

    [Fact]
    public void Command_group_delete_confirm_removes_current_group()
    {
        var serialWindows = new ObservableCollection<SerialWindowViewModel>();
        using var viewModel = new CommandPanelViewModel(serialWindows, _ => { }, confirmDelete: (_, _) => true);

        viewModel.AddCommandGroupCommand.Execute(null);
        viewModel.SelectedCommandGroup!.Name = "中心命令组";

        viewModel.DeleteCommandGroupCommand.Execute(null);

        Assert.Empty(viewModel.CommandGroups);
        Assert.Null(viewModel.SelectedCommandGroup);
    }

    [Fact]
    public void Loop_settings_are_owned_by_command_panel()
    {
        var serialWindows = new ObservableCollection<SerialWindowViewModel>();
        using var viewModel = new CommandPanelViewModel(serialWindows, _ => { });

        viewModel.SelectedLineEnding = LineEnding.CrLf;
        viewModel.SingleCommandLoopIntervalMilliseconds = -1;
        viewModel.SingleCommandLoopCount = -5;

        Assert.Equal(LineEnding.CrLf, viewModel.SelectedLineEnding);
        Assert.Equal(0, viewModel.SingleCommandLoopIntervalMilliseconds);
        Assert.Equal(0, viewModel.SingleCommandLoopCount);
    }

    [Fact]
    public void Hex_and_text_drafts_keep_their_own_content_and_restore_text_options()
    {
        using var panel = new CommandPanelViewModel([], _ => { })
        {
            CommandText = "AT\\r\\n中文", SelectedLineEnding = LineEnding.Lf, InterpretCommandEscapes = false
        };
        panel.SelectedCommandFormat = CommandFormat.Hex;
        Assert.True(panel.IsHexCommandFormat);
        Assert.Empty(panel.CommandText);
        panel.CommandText = "00 80\r\nFF";
        Assert.Contains("3 字节", panel.HexInputHelp);
        Assert.Null(panel.HexInputError);
        panel.SelectedCommandFormat = CommandFormat.Text;

        Assert.True(panel.IsTextCommandFormat);
        Assert.Equal("AT\\r\\n中文", panel.CommandText);
        Assert.Equal(LineEnding.Lf, panel.SelectedLineEnding);
        Assert.False(panel.InterpretCommandEscapes);
        Assert.Equal("00 80\r\nFF", panel.HexCommandDraft);
    }

    [Fact]
    public void Hex_input_accepts_multiline_paste_without_changing_text_ime()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/SerialLog.App/Views/CommandPanelView.xaml"));
        XNamespace ui = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var panel = XElement.Load(path);
        var hexInput = panel.Descendants(ui + "TextBox").Single(box => (string?)box.Attribute(x + "Name") == "SingleCommandHexInput");
        var textInput = panel.Descendants(ui + "TextBox").Single(box => ((string?)box.Attribute("Text"))?.StartsWith("{Binding CommandText,") == true);
        Assert.Equal("True", (string?)hexInput.Attribute("AcceptsReturn"));
        Assert.Equal("False", (string?)hexInput.Attribute("InputMethod.IsInputMethodEnabled"));
        Assert.Equal("True", (string?)textInput.Attribute("InputMethod.IsInputMethodEnabled"));
        Assert.Contains(hexInput.Ancestors(), element => (string?)element.Attribute("PreviewKeyDown") == "SingleCommandInput_PreviewKeyDown");
    }

    [Fact]
    public void Typed_history_preserves_identical_content_in_both_formats_and_keeps_hex_on_admission_to_group()
    {
        using var panel = new CommandPanelViewModel([], _ => { });
        var text = new CommandEntry(CommandFormat.Text, "00 FF");
        var hex = new CommandEntry(CommandFormat.Hex, "00 FF");
        panel.CommandHistoryEntries.Add(text);
        panel.CommandHistoryEntries.Add(hex);
        panel.SelectedHistoryEntry = hex;
        Assert.Equal(CommandFormat.Hex, panel.SelectedCommandFormat);
        Assert.Equal("00 FF", panel.CommandText);
        Assert.Equal("[HEX] 00 FF", panel.SelectedHistoryEntry.DisplayText);

        panel.AddCommandGroupCommand.Execute(null);
        panel.AddHistoryCommandToGroupCommand.Execute(null);
        Assert.Equal(CommandFormat.Hex, panel.SelectedCommandGroup!.NewCommandFormat);
        panel.AddCommandToGroupCommand.Execute(null);
        Assert.Equal(hex, Assert.Single(panel.SelectedCommandGroup.CommandEntries));
        panel.RemoveCommandHistoryItemCommand.Execute(text);
        Assert.Equal(hex, Assert.Single(panel.CommandHistoryEntries));
        Assert.Equal(hex, panel.SelectedHistoryEntry);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Hex_send_and_loop_reject_invalid_bytes_and_any_selected_remote_before_starting(bool loop)
    {
        var sends = 0;
        using var remote = Remote((_, _) => { sends++; return Task.CompletedTask; });
        using var local = new SerialWindowViewModel("local", "本地", refreshPortsOnCreate: false);
        local.IsSelectedForSend = remote.IsSelectedForSend = true;
        var status = string.Empty;
        using var panel = new CommandPanelViewModel([local, remote], value => status = value)
        { SelectedCommandFormat = CommandFormat.Hex, CommandText = "F FG" };

        if (loop) panel.ToggleSingleCommandLoopCommand.Execute(null); else await panel.SendSingleCommandAsync();
        Assert.Equal(panel.HexInputError, status);
        Assert.Empty(panel.CommandHistoryEntries);
        Assert.False(panel.IsSingleCommandLoopRunning);

        panel.CommandText = "00 80 FF";
        if (loop) panel.ToggleSingleCommandLoopCommand.Execute(null); else await panel.SendSingleCommandAsync();
        Assert.Contains("远端", status);
        Assert.Empty(panel.CommandHistoryEntries);
        Assert.False(panel.IsSingleCommandLoopRunning);
        Assert.Equal(0, sends);
    }

    [Fact]
    public async Task Running_single_command_loop_keeps_text_payload_after_switching_editor_to_hex()
    {
        var firstSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSend = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new List<string>();
        using var remote = Remote(async (payload, token) =>
        {
            sent.Add(payload);
            if (sent.Count == 1)
            {
                firstSend.TrySetResult();
                await releaseSend.Task.WaitAsync(token);
            }
        });
        remote.IsSelectedForSend = true;
        using var panel = new CommandPanelViewModel([remote], _ => { })
        {
            CommandText = "AT\\r\\n中文", SelectedLineEnding = LineEnding.Lf,
            SingleCommandLoopCount = 2, SingleCommandLoopIntervalMilliseconds = 0
        };
        panel.ToggleSingleCommandLoopCommand.Execute(null);
        await firstSend.Task.WaitAsync(TimeSpan.FromSeconds(5));
        panel.SelectedCommandFormat = CommandFormat.Hex;
        panel.CommandText = "00 80 FF";
        panel.InterpretCommandEscapes = false;
        panel.SelectedLineEnding = LineEnding.None;
        releaseSend.TrySetResult();
        await panel.SingleLoopCompletion.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["AT\r\n中文\n", "AT\r\n中文\n"], sent);
        Assert.Equal(new CommandEntry(CommandFormat.Text, "AT\\r\\n中文"), Assert.Single(panel.CommandHistoryEntries));
    }

    private static SerialWindowViewModel Remote(Func<string, CancellationToken, Task> send) => SerialWindowViewModel.CreateRemote(
        new CollaborationClientSnapshot("pc", "远端", "#123456", []), new("node", "节点", "COM7", 460800, true, 0),
        (_, payload, token) => send(payload, token));
}
