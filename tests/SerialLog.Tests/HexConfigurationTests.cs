using System.Text.Json.Nodes;
using SerialLog.App.ViewModels;
using SerialLog.Core.Commands;
using SerialLog.Core.Configuration;

namespace SerialLog.Tests;

public sealed class HexConfigurationTests
{
    [Theory]
    [InlineData("000d0a80Ff")]
    [InlineData(" 00 0d\t0a\r\n80 FF ")]
    [InlineData("000D 0A80 FF")]
    public void Accepts_complete_hex_bytes_only(string input)
    {
        Assert.True(HexCodec.TryParse(input, out var bytes, out var error), error);
        Assert.Equal(new byte[] { 0, 13, 10, 128, 255 }, bytes);
        Assert.Equal("00 0D 0A 80 FF", HexCodec.Format(bytes));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n")]
    [InlineData("00 F")]
    [InlineData("0 0")]
    [InlineData("00\uFF21F")]
    [InlineData("12,34")]
    [InlineData("0x01")]
    [InlineData("AB\\r")]
    public void Invalid_hex_never_returns_partial_bytes(string input)
    {
        Assert.False(HexCodec.TryParse(input, out var bytes, out var error));
        Assert.Empty(bytes);
        Assert.NotEmpty(error);
    }

    [Fact]
    public void Round_trips_every_byte_and_checks_payload_limit()
    {
        var all = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
        Assert.True(HexCodec.TryParse(HexCodec.Format(all), out var bytes, out _));
        Assert.Equal(all, bytes);
        Assert.True(HexCodec.TryParse(new string('0', 8192), out bytes, out _));
        Assert.Equal(4096, bytes.Length);
        Assert.False(HexCodec.TryParse(new string('0', 8194), out bytes, out var error));
        Assert.Empty(bytes);
        Assert.Contains("4 KiB", error);
    }

    [Fact]
    public void Migrates_v5_without_guessing_hex_from_text_and_backs_it_up()
    {
        using var folder = new TemporaryDirectory();
        var path = Path.Combine(folder.Path, "workspace.json");
        var group = new CommandGroupConfig { Commands = ["00 FF", "AT\\r"], TargetIds = ["gateway"],
            LineEnding = LineEnding.Lf, InterpretEscapes = false };
        var workspace = new TestWorkspaceConfig { Configuration = new()
        {
            CommandText = "AA55", CommandHistory = ["00 FF"], CommandGroups = [group],
            CommandGroupQueue = [new() { GroupId = group.Id }], SerialWindows = [new() { Id = "gateway" }]
        } };
        WorkspaceCatalogStore.Save(path, new() { CurrentWorkspaceId = workspace.Id, Workspaces = [workspace] });
        var json = JsonNode.Parse(File.ReadAllText(path))!;
        json["FormatVersion"] = 5;
        File.WriteAllText(path, json.ToJsonString());
        var original = File.ReadAllBytes(path);

        var catalog = WorkspaceCatalogStore.Load(path);
        var upgraded = Assert.Single(catalog.Workspaces).Configuration;
        Assert.Equal(6, catalog.FormatVersion);
        Assert.Equal(original, File.ReadAllBytes(Assert.Single(Directory.GetFiles(folder.Path, "*.v5-*.bak"))));
        Assert.Equal(CommandFormat.Text, upgraded.SerialWindows.Single().ReceiveFormat);
        Assert.Equal(CommandFormat.Text, upgraded.SelectedCommandFormat);
        Assert.Equal("AA55", upgraded.CommandText);
        Assert.Equal(new CommandEntry(CommandFormat.Text, "00 FF"), Assert.Single(upgraded.GetCommandHistoryEntries()));
        var upgradedGroup = upgraded.CommandGroups.Single();
        Assert.All(upgradedGroup.GetCommandEntries(), command => Assert.Equal(CommandFormat.Text, command.Format));
        Assert.Equal(group.Id, upgraded.CommandGroupQueue.Single().GroupId);
        Assert.Equal("gateway", Assert.Single(upgradedGroup.TargetIds));
        Assert.Equal(LineEnding.Lf, upgradedGroup.LineEnding);
        Assert.False(upgradedGroup.InterpretEscapes);
        Assert.NotNull(WorkspaceCatalogStore.Load(path).Workspaces.Single().Configuration.CommandGroups.Single().CommandEntries);
    }

    [Fact]
    public void Command_packages_keep_v1_for_text_and_use_v2_for_hex_without_text_fallback()
    {
        var text = new CommandGroupConfig { CommandEntries = [new(CommandFormat.Text, "00 FF")] };
        var textJson = CommandGroupPackageCodec.Export([text], []);
        Assert.Equal(1, JsonNode.Parse(textJson)!["version"]!.GetValue<int>());
        Assert.Equal("00 FF", CommandGroupPackageCodec.Parse(textJson).Groups.Single().Commands.Single());
        Assert.DoesNotContain("commandEntries", textJson);

        var mixed = new CommandGroupConfig { TargetIds = ["COM9"], CommandEntries =
            [new(CommandFormat.Text, "AT"), new(CommandFormat.Hex, "00 FF")] };
        var mixedJson = CommandGroupPackageCodec.Export([mixed], []);
        var restored = CommandGroupPackageCodec.PrepareImport(mixedJson, [], []);
        Assert.Equal(2, restored.Version);
        var group = Assert.Single(restored.Groups);
        Assert.Equal(mixed.CommandEntries, group.GetCommandEntries());
        Assert.Empty(group.Commands);
        Assert.Empty(group.TargetIds);
        Assert.NotEqual(mixed.Id, group.Id);
        Assert.Throws<InvalidDataException>(() => CommandGroupPackageCodec.Parse(mixedJson.Replace("\"version\": 2", "\"version\": 1")));
        Assert.Throws<InvalidDataException>(() => CommandGroupPackageCodec.Parse(mixedJson.Replace("00 FF", "00 F")));
    }

    [Fact]
    public void Workspace_snapshot_checks_mode_version_and_preserves_types_and_target_links()
    {
        var workspace = new TestWorkspaceConfig { Configuration = new()
        {
            SerialWindows = [new() { Id = "gateway", PortName = "COM9" }],
            CommandGroups = [new() { Commands = ["AT"], TargetIds = ["gateway"] }]
        } };
        Assert.Equal(1, JsonNode.Parse(WorkspacePackageCodec.Export(workspace))!["version"]!.GetValue<int>());
        workspace.Configuration.SerialWindows[0].ReceiveFormat = CommandFormat.Hex;
        workspace.Configuration.CommandHistoryEntries = [new(CommandFormat.Hex, "00 FF")];
        workspace.Configuration.CommandGroups[0].CommandEntries = [new(CommandFormat.Hex, "80 FF")];
        workspace.Configuration.SelectedCommandFormat = CommandFormat.Hex;
        workspace.Configuration.HexCommandText = "0"; // 允许保存尚未输入完整的草稿。
        var json = WorkspacePackageCodec.Export(workspace);
        Assert.Equal(2, JsonNode.Parse(json)!["version"]!.GetValue<int>());
        Assert.Throws<InvalidDataException>(() => WorkspacePackageCodec.Parse(json.Replace("\"version\": 2", "\"version\": 1")));
        var imported = WorkspacePackageCodec.PrepareImport(json, "克隆", "pc", "测试电脑", "logs").Configuration;
        var local = imported.SerialWindows.Single();
        Assert.Null(local.PortName);
        Assert.Equal(CommandFormat.Hex, local.ReceiveFormat);
        Assert.Equal(local.Id, imported.CommandGroups.Single().TargetIds.Single());
        Assert.Equal(new CommandEntry(CommandFormat.Hex, "80 FF"), imported.CommandGroups.Single().GetCommandEntries().Single());
        Assert.Empty(imported.CommandGroups.Single().Commands);
        Assert.Equal("0", imported.HexCommandText);
        Assert.Equal(CommandFormat.Hex, imported.GetCommandHistoryEntries().Single().Format);
    }

    [Fact]
    public void Reloads_window_formats_and_separate_drafts_per_workspace()
    {
        using var folder = new TemporaryDirectory();
        var path = Path.Combine(folder.Path, "workspace.json");
        using (var manager = new TestWorkspaceManager(path, startTimers: false))
        {
            var first = manager.Active.ViewModel;
            var window = first.AddInventoryWindow("COM999", "网关");
            window.ReceiveFormat = CommandFormat.Hex;
            first.CommandPanel.TextCommandDraft = "AT";
            first.CommandPanel.HexCommandDraft = "0D 0A";
            first.CommandPanel.SelectedCommandFormat = CommandFormat.Hex;
            first.CommandPanel.CommandHistoryEntries.Add(new(CommandFormat.Hex, "0D 0A"));
            manager.Create("独立工作区", copy: false);
            manager.Save();
        }
        using var restored = new TestWorkspaceManager(path, startTimers: false);
        var firstRestored = restored.Workspaces[0].ViewModel;
        Assert.Equal(CommandFormat.Hex, firstRestored.SerialWindows.Single().ReceiveFormat);
        Assert.Equal("HEX", firstRestored.SerialWindows.Single().ReceiveFormatLabel);
        Assert.Equal("0D 0A", firstRestored.CommandPanel.HexCommandDraft);
        Assert.Equal("AT", firstRestored.CommandPanel.TextCommandDraft);
        Assert.Equal(CommandFormat.Hex, firstRestored.CommandPanel.SelectedCommandFormat);
        Assert.Equal(new CommandEntry(CommandFormat.Hex, "0D 0A"), firstRestored.CommandPanel.CommandHistoryEntries.Single());
        Assert.Equal(CommandFormat.Text, restored.Active.ViewModel.CommandPanel.SelectedCommandFormat);
        Assert.Empty(restored.Active.ViewModel.CommandPanel.CommandHistoryEntries);
    }
}
