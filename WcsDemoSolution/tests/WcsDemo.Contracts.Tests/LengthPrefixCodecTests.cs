using System.Buffers.Binary;
using WcsDemo.Contracts.Protocol;
using WcsDemo.Contracts.Protocol.Messages;
using Xunit;

namespace WcsDemo.Contracts.Tests;

public class LengthPrefixCodecTests
{
    private static Envelope Heartbeat(string deviceId = "SHUTTLE-01") =>
        Envelope.Create(MessageType.Heartbeat, deviceId, new HeartbeatPayload());

    [Fact]
    public void Encode_WritesBigEndianLengthPrefix()
    {
        var frame = LengthPrefixCodec.Encode(Heartbeat());

        var length = BinaryPrimitives.ReadInt32BigEndian(frame);
        Assert.Equal(frame.Length - 4, length);
    }

    [Fact]
    public void EncodeThenTryDecode_RoundTrips()
    {
        var original = Heartbeat();

        var frame = LengthPrefixCodec.Encode(original);
        var ok = LengthPrefixCodec.TryDecode(frame, out var decoded, out var consumed);

        Assert.True(ok);
        Assert.Equal(frame.Length, consumed);
        Assert.NotNull(decoded);
        Assert.Equal(original.MessageId, decoded!.MessageId);
        Assert.Equal(MessageType.Heartbeat, decoded.MessageType);
    }

    [Fact]
    public void TryDecode_PartialFrame_ReturnsFalseWithoutConsuming()
    {
        var frame = LengthPrefixCodec.Encode(Heartbeat());
        var partial = frame.AsSpan(0, frame.Length / 2);

        var ok = LengthPrefixCodec.TryDecode(partial, out var decoded, out var consumed);

        Assert.False(ok);
        Assert.Null(decoded);
        Assert.Equal(0, consumed);
    }

    [Fact]
    public void TryDecode_StickyFrames_DecodesFirstFrameOnly()
    {
        var first = Heartbeat("SHUTTLE-01");
        var second = Heartbeat("SHUTTLE-02");
        var buffer = LengthPrefixCodec.Encode(first)
            .Concat(LengthPrefixCodec.Encode(second))
            .ToArray();

        var ok = LengthPrefixCodec.TryDecode(buffer, out var decoded, out var consumed);

        Assert.True(ok);
        Assert.Equal(first.MessageId, decoded!.MessageId);
        Assert.True(consumed < buffer.Length);
        Assert.True(LengthPrefixCodec.TryDecode(buffer.AsSpan(consumed), out var next, out _));
        Assert.Equal(second.MessageId, next!.MessageId);
    }

    [Fact]
    public void Encode_PayloadExceedsMaxFrameBytes_Throws()
    {
        var envelope = Envelope.Create(
            MessageType.Heartbeat,
            "X",
            new { Data = new string('x', LengthPrefixCodec.MaxFrameBytes) });

        Assert.Throws<InvalidOperationException>(() => LengthPrefixCodec.Encode(envelope));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1_048_577)]
    public void TryDecode_InvalidLength_Throws(int invalidLength)
    {
        var buffer = new byte[8];
        BinaryPrimitives.WriteInt32BigEndian(buffer, invalidLength);

        Assert.Throws<InvalidDataException>(() =>
            LengthPrefixCodec.TryDecode(buffer, out _, out _));
    }

    [Fact]
    public async Task ReadAsync_ReadsOneFrameThenReturnsNullAtEndOfStream()
    {
        var envelope = Heartbeat();
        var frame = LengthPrefixCodec.Encode(envelope);
        using var stream = new MemoryStream(frame);

        var decoded = await LengthPrefixCodec.ReadAsync(stream);
        var end = await LengthPrefixCodec.ReadAsync(stream);

        Assert.NotNull(decoded);
        Assert.Equal(envelope.MessageId, decoded!.MessageId);
        Assert.Null(end);
    }

    /// <summary>空信封属于调用方错误，应抛 <see cref="ArgumentNullException"/> 而非空引用异常。</summary>
    [Fact]
    public void Encode_NullEnvelope_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => LengthPrefixCodec.Encode(null!));
    }

    /// <summary>模拟 TCP 分片：流每次只返回 1 字节，读取逻辑仍须拼出完整一帧。</summary>
    [Fact]
    public async Task ReadAsync_FragmentedStream_ReadsWholeFrame()
    {
        var envelope = Heartbeat();
        var frame = LengthPrefixCodec.Encode(envelope);
        await using var stream = new OneByteAtATimeStream(frame);

        var decoded = await LengthPrefixCodec.ReadAsync(stream);

        Assert.NotNull(decoded);
        Assert.Equal(envelope.MessageId, decoded!.MessageId);
    }

    /// <summary>只有 2 字节帧头：属于中途截断，不能当作流正常结束（返回 null）。</summary>
    [Fact]
    public async Task ReadAsync_TruncatedHeader_Throws()
    {
        using var stream = new MemoryStream(new byte[] { 0, 0 });

        await Assert.ThrowsAsync<EndOfStreamException>(() => LengthPrefixCodec.ReadAsync(stream));
    }

    /// <summary>帧头声明完整长度，但正文缺失 5 字节，应视为截断。</summary>
    [Fact]
    public async Task ReadAsync_TruncatedBody_Throws()
    {
        var frame = LengthPrefixCodec.Encode(Heartbeat());
        using var stream = new MemoryStream(frame, 0, frame.Length - 5);

        await Assert.ThrowsAsync<EndOfStreamException>(() => LengthPrefixCodec.ReadAsync(stream));
    }

    /// <summary>异步读取每次只返回 1 字节的测试流，用于模拟网络分片到达。</summary>
    private sealed class OneByteAtATimeStream(byte[] data) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => data.Length;
        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= data.Length)
                return ValueTask.FromResult(0);
            buffer.Span[0] = data[_position++];
            return ValueTask.FromResult(1);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
