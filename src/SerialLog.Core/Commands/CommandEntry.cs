using System.Text.Json.Serialization;

namespace SerialLog.Core.Commands;

public enum CommandFormat { Text, Hex }

public sealed record CommandEntry(CommandFormat Format, string Content)
{
    [JsonIgnore]
    public string DisplayText => Format == CommandFormat.Hex ? $"[HEX] {Content}" : Content;
}

/// <summary>独立能力：普通原始写入不替代文本或协作发送契约。</summary>
public interface IRawCommandTarget
{
    bool CanSendRaw { get; }

    Task SendRawAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken);
}
