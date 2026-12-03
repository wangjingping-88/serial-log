using SerialLog.Core.Commands;
using SerialLog.Core.Logging;

namespace SerialLog.Core.Serial;

/// <summary>在串口接收锁内生成本机和协作两路日志，不直接操作设备或发布事件。</summary>
internal sealed class SerialReceiveLogFormatter
{
    internal const int HexLineLength = 32;
    private const int SharedTextLimitWhileHex = 64 * 1024;
    private readonly LogLineParser _sharedParser = new();
    private LogLineParser? _localAfterSwitch;

    internal CommandFormat Format { get; private set; }

    internal void ChangeFormat(CommandFormat format)
    {
        if (format == Format) return;
        Format = format;
        // 协作窗口继续看到完整文本；本机切回文本时不能带上切换前的半行或半个 UTF-8 字符。
        _localAfterSwitch = format == CommandFormat.Text ? new LogLineParser() : null;
    }

    internal void Reset()
    {
        _sharedParser.Reset();
        _localAfterSwitch = null;
    }

    internal IReadOnlyList<ReceivedLogLine> AppendFirmwareText(ReadOnlySpan<byte> bytes, DateTimeOffset receivedAt) =>
        _sharedParser.Append(bytes, receivedAt);

    internal (IReadOnlyList<ReceivedLogLine> Local, IReadOnlyList<ReceivedLogLine> Shared) Append(
        ReadOnlySpan<byte> bytes, DateTimeOffset receivedAt)
    {
        if (Format == CommandFormat.Hex)
        {
            return (FormatHexLines(bytes, receivedAt, "[接收 HEX] "),
                _sharedParser.Append(bytes, receivedAt, SharedTextLimitWhileHex));
        }

        if (_localAfterSwitch is null)
        {
            var lines = _sharedParser.Append(bytes, receivedAt);
            return (lines, lines);
        }

        var boundary = bytes.IndexOfAny((byte)'\r', (byte)'\n');
        if (boundary < 0)
        {
            return (_localAfterSwitch.Append(bytes, receivedAt), _sharedParser.Append(bytes, receivedAt));
        }

        var prefix = bytes[..(boundary + 1)];
        var localPrefix = _localAfterSwitch.Append(prefix, receivedAt);
        var sharedPrefix = _sharedParser.Append(prefix, receivedAt);
        _localAfterSwitch = null;
        var tail = _sharedParser.Append(bytes[(boundary + 1)..], receivedAt);
        return (Join(localPrefix, tail), Join(sharedPrefix, tail));
    }

    internal static IReadOnlyList<ReceivedLogLine> FormatHexLines(ReadOnlySpan<byte> bytes, DateTimeOffset timestamp, string prefix)
    {
        if (bytes.IsEmpty) return [];
        var lines = new List<ReceivedLogLine>((bytes.Length - 1) / HexLineLength + 1);
        while (!bytes.IsEmpty)
        {
            var count = Math.Min(bytes.Length, HexLineLength);
            lines.Add(new ReceivedLogLine(timestamp, prefix + HexCodec.Format(bytes[..count])));
            bytes = bytes[count..];
        }
        return lines;
    }

    private static IReadOnlyList<ReceivedLogLine> Join(IReadOnlyList<ReceivedLogLine> first, IReadOnlyList<ReceivedLogLine> rest) =>
        first.Count == 0 ? rest : rest.Count == 0 ? first : [.. first, .. rest];
}
