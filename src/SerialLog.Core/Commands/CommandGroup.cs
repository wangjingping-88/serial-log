namespace SerialLog.Core.Commands;

public sealed record CommandGroup(
    string Name,
    IReadOnlyList<string> TargetIds,
    IReadOnlyList<string> Commands,
    TimeSpan Delay,
    LineEnding LineEnding,
    bool InterpretEscapes = true)
{
    public IReadOnlyList<CommandEntry>? CommandEntries { get; init; }

    public IReadOnlyList<CommandEntry> GetCommandEntries() => CommandEntries ??
        Commands.Select(command => new CommandEntry(CommandFormat.Text, command)).ToArray();
}
