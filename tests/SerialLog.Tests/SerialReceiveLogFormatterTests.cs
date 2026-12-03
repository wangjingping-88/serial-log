using System.Text;
using SerialLog.Core.Commands;
using SerialLog.Core.Serial;

namespace SerialLog.Tests;

public sealed class SerialReceiveLogFormatterTests
{
    [Fact]
    public void Hex_preserves_each_raw_byte_without_waiting_for_a_delimiter_and_limits_row_width()
    {
        var formatter = new SerialReceiveLogFormatter();
        formatter.ChangeFormat(CommandFormat.Hex);
        var time = DateTimeOffset.UtcNow;
        var allBytes = Enumerable.Range(0, 256).Select(value => (byte)value).ToArray();

        var batch = formatter.Append(allBytes, time);
        Assert.Equal(8, batch.Local.Count);
        Assert.All(batch.Local, line =>
        {
            Assert.Equal(time, line.Timestamp);
            Assert.StartsWith("[接收 HEX] ", line.Text);
            Assert.Equal(32, line.Text[9..].Trim().Split(' ').Length);
        });
        var reconstructed = batch.Local.SelectMany(line =>
        {
            Assert.True(HexCodec.TryParse(line.Text[9..], out var bytes, out var error), error);
            return bytes;
        });
        Assert.Equal(allBytes, reconstructed);
        Assert.Equal("[接收 HEX] FE 00", Assert.Single(formatter.Append([0xfe, 0], time).Local).Text);
        Assert.DoesNotContain(batch.Shared, line => line.Text.StartsWith("[接收 HEX] "));
    }

    [Fact]
    public void Switching_back_to_text_does_not_reinterpret_previous_bytes_or_break_shared_text()
    {
        var formatter = new SerialReceiveLogFormatter();
        var time = DateTimeOffset.UtcNow;
        Assert.Empty(formatter.Append(Encoding.UTF8.GetBytes("前半"), time).Local);
        formatter.ChangeFormat(CommandFormat.Hex);
        Assert.StartsWith("[接收 HEX] ", Assert.Single(formatter.Append(Encoding.UTF8.GetBytes("中间"), time).Local).Text);
        formatter.ChangeFormat(CommandFormat.Text);
        Assert.Empty(formatter.Append(Encoding.UTF8.GetBytes("后"), time).Local);

        var batch = formatter.Append(Encoding.UTF8.GetBytes("半\r\n新的完整行\r\n"), time);
        Assert.Equal(["后半", "新的完整行"], batch.Local.Select(line => line.Text));
        Assert.Equal(["前半中间后半", "新的完整行"], batch.Shared.Select(line => line.Text));
        var next = formatter.Append("AT\r\n"u8, time);
        Assert.Same(next.Local, next.Shared);
    }

    [Fact]
    public void Switching_during_split_utf8_keeps_the_shared_character_intact()
    {
        var formatter = new SerialReceiveLogFormatter();
        var now = DateTimeOffset.UtcNow;
        var character = Encoding.UTF8.GetBytes("中");
        Assert.Empty(formatter.Append(character.AsSpan(0, 1), now).Shared);
        formatter.ChangeFormat(CommandFormat.Hex);
        Assert.Empty(formatter.Append(character.AsSpan(1, 1), now).Shared);
        var last = formatter.Append([character[2], (byte)'\n'], now);
        Assert.Equal("中", Assert.Single(last.Shared).Text);
        Assert.Equal($"[接收 HEX] {character[2]:X2} 0A", Assert.Single(last.Local).Text);
    }

    [Fact]
    public void Continuous_binary_without_line_end_does_not_accumulate_unbounded_shared_text()
    {
        var formatter = new SerialReceiveLogFormatter();
        var time = DateTimeOffset.UtcNow;
        formatter.ChangeFormat(CommandFormat.Hex);
        var bytes = Enumerable.Repeat((byte)'A', 64 * 1024).ToArray();
        var first = formatter.Append(bytes, time);
        var second = formatter.Append(bytes, time);
        Assert.Empty(first.Shared);
        Assert.Empty(second.Shared);
        Assert.Equal(2048, first.Local.Count);
        Assert.Equal(2048, second.Local.Count);
        var last = formatter.Append("\nOK\n"u8, time);
        Assert.Equal("OK", Assert.Single(last.Shared).Text);
        Assert.Equal("[接收 HEX] 0A 4F 4B 0A", Assert.Single(last.Local).Text);
    }

    [Fact]
    public void Reset_drops_partial_input_without_changing_display_mode()
    {
        var formatter = new SerialReceiveLogFormatter();
        var time = DateTimeOffset.UtcNow;
        formatter.ChangeFormat(CommandFormat.Hex);
        _ = formatter.Append("旧连接"u8, time);
        formatter.Reset();
        var next = formatter.Append("新连接\r\n"u8, time);
        Assert.Equal(CommandFormat.Hex, formatter.Format);
        Assert.Equal("新连接", Assert.Single(next.Shared).Text);
        Assert.StartsWith("[接收 HEX] ", Assert.Single(next.Local).Text);
    }
}
