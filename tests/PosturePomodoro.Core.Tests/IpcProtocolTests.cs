using System.Buffers.Binary;
using PosturePomodoro.Core.Ipc;
using Xunit;

namespace PosturePomodoro.Core.Tests;

public sealed class IpcProtocolTests
{
    private sealed record Ping(int Value, string Text);

    [Fact]
    public async Task RequestRoundTrips()
    {
        using var stream = new MemoryStream();
        var request = IpcMessage.Request("ping", "req-1", new Ping(42, "hello"));

        await IpcProtocol.WriteAsync(stream, request, CancellationToken.None);
        stream.Position = 0;
        var read = await IpcProtocol.ReadAsync(stream, CancellationToken.None);

        Assert.NotNull(read);
        Assert.Equal("ping", read!.Type);
        Assert.Equal("req-1", read.RequestId);
        Assert.True(read.Ok);
        var payload = read.PayloadAs<Ping>();
        Assert.Equal(42, payload!.Value);
        Assert.Equal("hello", payload.Text);
    }

    [Fact]
    public async Task NotificationRoundTripsWithoutRequestId()
    {
        using var stream = new MemoryStream();
        await IpcProtocol.WriteAsync(
            stream,
            IpcMessage.Notification("breakStarted", new SimpleResponse(true)),
            CancellationToken.None);
        stream.Position = 0;

        var read = await IpcProtocol.ReadAsync(stream, CancellationToken.None);

        Assert.NotNull(read);
        Assert.Null(read!.RequestId);
        Assert.Equal("breakStarted", read.Type);
    }

    [Fact]
    public async Task FailureCarriesCode()
    {
        using var stream = new MemoryStream();
        await IpcProtocol.WriteAsync(
            stream,
            IpcMessage.Failure("req-2", IpcErrorCodes.PasswordInvalid, "nope"),
            CancellationToken.None);
        stream.Position = 0;

        var read = await IpcProtocol.ReadAsync(stream, CancellationToken.None);

        Assert.False(read!.Ok);
        Assert.Equal(IpcErrorCodes.PasswordInvalid, read.ErrorCode);
        Assert.Equal("nope", read.ErrorMessage);
    }

    [Fact]
    public async Task EmptyStreamReturnsNull()
    {
        using var stream = new MemoryStream();
        Assert.Null(await IpcProtocol.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task InvalidLengthIsRejected()
    {
        using var stream = new MemoryStream();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, -1);
        stream.Write(header, 0, header.Length);
        stream.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(
            () => IpcProtocol.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public async Task OversizedLengthIsRejected()
    {
        using var stream = new MemoryStream();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, IpcProtocol.MaxMessageBytes + 1);
        stream.Write(header);
        stream.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(
            () => IpcProtocol.ReadAsync(stream, CancellationToken.None));
    }
}
