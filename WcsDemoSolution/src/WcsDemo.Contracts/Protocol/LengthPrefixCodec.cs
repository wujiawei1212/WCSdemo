using System.Buffers.Binary;
using System.Text.Json;

namespace WcsDemo.Contracts.Protocol;

/// <summary>4 字节大端长度前缀 + UTF-8 JSON 帧编解码。</summary>
public static class LengthPrefixCodec
{
    /// <summary>单帧最大字节数（1 MB），防止畸形或恶意超长长度头导致 OOM。</summary>
    public const int MaxFrameBytes = 1024 * 1024;

    /// <summary>将信封编码为“4 字节大端长度头 + UTF-8 JSON 正文”的完整帧。</summary>
    /// <param name="envelope">待发送的协议信封。</param>
    /// <returns>可直接写入 TCP 流的字节数组。</returns>
    public static byte[] Encode(Envelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);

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
    /// 数据不足（半包）返回 <c>false</c>（<paramref name="consumedBytes"/> 为 0）；长度非法抛 <see cref="InvalidDataException"/>。
    /// </summary>
    /// <param name="buffer">待解码的字节切片。</param>
    /// <param name="envelope">解码成功时输出信封对象，否则为 <c>null</c>。</param>
    /// <param name="consumedBytes">本次消费的字节总数（含 4 字节长度头）；半包时为 0。</param>
    /// <returns>成功解析完整一帧返回 <c>true</c>，缓冲区不足一帧返回 <c>false</c>。</returns>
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

    /// <summary>从流中读取一帧；流在帧边界干净结束返回 <c>null</c>，帧头或正文截断抛 <see cref="EndOfStreamException"/>。</summary>
    /// <param name="stream">输入字节流（通常为 TCP NetworkStream）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>读取到的信封；若对端在帧起始边界正常关闭流则返回 <c>null</c>。</returns>
    public static async Task<Envelope?> ReadAsync(
        Stream stream,
        CancellationToken cancellationToken = default)
    {
        var header = new byte[4];
        var headerRead = await ReadUpToAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (headerRead == 0)
            return null;
        if (headerRead < header.Length)
            throw new EndOfStreamException("帧头不完整");

        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > MaxFrameBytes)
            throw new InvalidDataException($"非法帧长度：{length}");

        var body = new byte[length];
        if (await ReadUpToAsync(stream, body, cancellationToken).ConfigureAwait(false) < length)
            throw new EndOfStreamException("帧正文不完整");

        return JsonSerializer.Deserialize<Envelope>(body, ProtocolJson.Options)
               ?? throw new InvalidDataException("帧内容为空");
    }

    /// <summary>读取至多 <c>buffer.Length</c> 字节，返回实际读取字节数；流提前结束则返回已读数量。</summary>
    private static async Task<int> ReadUpToAsync(
        Stream stream,
        byte[] buffer,
        CancellationToken cancellationToken)
    {
        var offset = 0;
        // TCP 流单次 ReadAsync 可能发生拆包，需循环补齐直至缓冲区满或流关闭。
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
                break;
            offset += read;
        }
        return offset;
    }
}
