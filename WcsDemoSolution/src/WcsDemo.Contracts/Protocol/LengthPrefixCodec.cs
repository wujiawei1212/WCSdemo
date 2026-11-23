using System.Buffers.Binary;
using System.Text.Json;

namespace WcsDemo.Contracts.Protocol;

/// <summary>4 字节大端长度前缀 + UTF-8 JSON 帧编解码。</summary>
public static class LengthPrefixCodec
{
    /// <summary>单帧最大字节数（1 MB）。</summary>
    public const int MaxFrameBytes = 1024 * 1024;

    /// <summary>将信封编码为完整帧。</summary>
    public static byte[] Encode(Envelope envelope)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(envelope, ProtocolJson.Options);
        if (payload.Length > MaxFrameBytes)
            throw new InvalidOperationException($"帧正文超过 {MaxFrameBytes} 字节：{payload.Length}");

        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, payload.Length);
        payload.CopyTo(frame, 4);
        return frame;
    }

    /// <summary>
    /// 尝试从缓冲区解析一帧。
    /// 数据不足返回 false（consumedBytes = 0）；长度非法抛 <see cref="InvalidDataException"/>。
    /// </summary>
    public static bool TryDecode(
        ReadOnlySpan<byte> buffer,
        out Envelope? envelope,
        out int consumedBytes)
    {
        envelope = null;
        consumedBytes = 0;

        if (buffer.Length < 4)
            return false;

        var length = BinaryPrimitives.ReadInt32BigEndian(buffer);
        if (length <= 0 || length > MaxFrameBytes)
            throw new InvalidDataException($"非法帧长度：{length}");

        if (buffer.Length < 4 + length)
            return false;

        envelope = JsonSerializer.Deserialize<Envelope>(buffer.Slice(4, length), ProtocolJson.Options)
                   ?? throw new InvalidDataException("帧内容为空");
        consumedBytes = 4 + length;
        return true;
    }

    /// <summary>从流中读取一帧；流已结束返回 null。</summary>
    public static async Task<Envelope?> ReadAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        var header = new byte[4];
        if (!await ReadExactAsync(stream, header, cancellationToken).ConfigureAwait(false))
            return null;

        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > MaxFrameBytes)
            throw new InvalidDataException($"非法帧长度：{length}");

        var body = new byte[length];
        if (!await ReadExactAsync(stream, body, cancellationToken).ConfigureAwait(false))
            throw new EndOfStreamException("帧正文不完整");

        return JsonSerializer.Deserialize<Envelope>(body, ProtocolJson.Options)
               ?? throw new InvalidDataException("帧内容为空");
    }

    /// <summary>读取足量字节；流先结束返回 false。</summary>
    private static async Task<bool> ReadExactAsync(
        Stream stream,
        byte[] buffer,
        CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
                return false;
            offset += read;
        }
        return true;
    }
}
