using SerialLog.Core.Commands;

namespace SerialLog.Core.Configuration;

internal static class WorkspaceHexConfiguration
{
    public const int HistoryLimit = 100;

    public static bool HasHex(CommandGroupConfig group) => group.CommandEntries?.Any(entry => entry?.Format == CommandFormat.Hex) == true;

    public static bool HasHex(WorkspaceConfig config) => config.SelectedCommandFormat == CommandFormat.Hex ||
        !string.IsNullOrEmpty(config.HexCommandText) || config.SerialWindows?.Any(w => w?.ReceiveFormat == CommandFormat.Hex) == true ||
        config.CommandHistoryEntries?.Any(item => item?.Format == CommandFormat.Hex) == true ||
        config.CommandGroups?.Any(group => group is not null && HasHex(group)) == true;

    public static void PromoteLegacyEntries(WorkspaceConfig config)
    {
        config.CommandHistoryEntries ??= config.GetCommandHistoryEntries().Take(HistoryLimit).ToList();
        foreach (var group in config.CommandGroups)
            group.CommandEntries ??= group.GetCommandEntries().ToList();
    }

    // 用于旧版可导入的纯文本导出；调用者已完成校验并持有独立副本。
    public static void ProjectTextOnly(CommandGroupConfig group)
    {
        if (HasHex(group)) throw new InvalidDataException("HEX 命令组不能导出为纯文本配置。");
        group.Commands = group.GetCommandEntries().Select(entry => entry.Content).ToList();
        group.CommandEntries = null;
    }

    public static void ProjectTextOnly(WorkspaceConfig config)
    {
        if (HasHex(config)) throw new InvalidDataException("HEX 工作区不能导出为纯文本配置。");
        config.CommandHistory = config.GetCommandHistoryEntries().Select(entry => entry.Content).ToList();
        config.CommandHistoryEntries = null;
        config.HexCommandText = null;
        foreach (var group in config.CommandGroups) ProjectTextOnly(group);
    }

    public static void Validate(WorkspaceConfig config)
    {
        if (!Enum.IsDefined(config.SelectedCommandFormat) ||
            config.SerialWindows?.Any(window => window is not null && !Enum.IsDefined(window.ReceiveFormat)) == true)
            throw new InvalidDataException("串口接收或命令发送格式无效。");
        if (config.CommandHistoryEntries is { } history &&
            (history.Count > HistoryLimit || history.Any(item => !IsValid(item))))
            throw new InvalidDataException("发送历史包含无效的命令格式或 HEX 数据。");
    }

    public static bool IsValid(CommandEntry? entry) => entry is { Content: not null } && (entry.Format switch
    {
        CommandFormat.Text => true,
        CommandFormat.Hex => HexCodec.TryParse(entry.Content, out _, out _),
        _ => false
    });
}
