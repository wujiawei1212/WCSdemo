using System.Buffers.Binary;
using System.Text;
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
}
