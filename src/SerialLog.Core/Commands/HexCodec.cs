namespace SerialLog.Core.Commands;

public static class HexCodec
{
    public const int MaxPayloadBytes = 4 * 1024;
    public const int MaxInputChars = 64 * 1024;
    private const string Digits = "0123456789ABCDEF";

    public static bool TryParse(string? input, out byte[] bytes, out string error)
    {
        bytes = [];
        error = string.Empty;
        if (input is null or { Length: 0 })
        {
            error = "请输入 HEX 字节，例如 00 0D 0A 80 FF。";
            return false;
        }
        if (input.Length > MaxInputChars)
        {
            error = "HEX 输入过长；单次最多发送 4 KiB，请缩短内容或移除多余空白。";
            return false;
        }

        Span<byte> buffer = stackalloc byte[MaxPayloadBytes];
        var count = 0;
        var high = -1;
        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (char.IsWhiteSpace(ch))
            {
                if (high < 0) continue;
                error = $"第 {i + 1} 个字符前的字节不完整；每个字节需要两位十六进制数字。";
                return false;
            }

            var digit = ch switch
            {
                >= '0' and <= '9' => ch - '0',
                >= 'A' and <= 'F' => ch - 'A' + 10,
                >= 'a' and <= 'f' => ch - 'a' + 10,
                _ => -1
            };
            if (digit < 0)
            {
                error = $"第 {i + 1} 个字符不是 HEX 数字；仅支持 0–9、A–F 和字节之间的空白。";
                return false;
            }
            if (high < 0) { high = digit; continue; }
            if (count == buffer.Length)
            {
                error = "HEX 数据超过单次 4 KiB 上限，请缩短内容或分次发送。";
                return false;
            }
            buffer[count++] = (byte)((high << 4) | digit);
            high = -1;
        }

        if (high >= 0 || count == 0)
        {
            error = high >= 0 ? "HEX 末尾字节不完整；每个字节需要两位十六进制数字。" : "请输入 HEX 字节，例如 00 0D 0A 80 FF。";
            return false;
        }
        bytes = buffer[..count].ToArray();
        return true;
    }

    public static string Format(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return string.Empty;
        var length = checked(bytes.Length * 3 - 1);
        Span<char> output = length <= 256 ? stackalloc char[length] : new char[length];
        for (var i = 0; i < bytes.Length; i++)
        {
            if (i > 0) output[i * 3 - 1] = ' ';
            output[i * 3] = Digits[bytes[i] >> 4];
            output[i * 3 + 1] = Digits[bytes[i] & 15];
        }
        return new string(output);
    }
}
