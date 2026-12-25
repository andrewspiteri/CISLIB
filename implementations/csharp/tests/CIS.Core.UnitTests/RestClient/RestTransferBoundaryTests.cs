using CIS.RestClient;
using CIS.RestClient.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace CIS.Tests.UnitTests.RestClient;

[TestClass]
public sealed class RestTransferBoundaryTests
{
    [TestMethod]
    public async Task ReadOwnershipAllowsOnlyForwardConsumptionAndReportsTheSingleExcessByte()
    {
        using var source = new MemoryStream([1, 2, 3, 4, 5]);
        var observed = new List<long>();
        using (var stream = new RestTransferStream(source, true, 3, observed.Add))
        {
            Assert.IsTrue(stream.CanRead);
            Assert.IsFalse(stream.CanWrite);
            Assert.IsFalse(stream.CanSeek);
            Assert.ThrowsExactly<NotSupportedException>(() => _ = stream.Length);
            Assert.ThrowsExactly<NotSupportedException>(() => _ = stream.Position);
            Assert.ThrowsExactly<NotSupportedException>(() => stream.Position = 0);
            Assert.ThrowsExactly<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
            Assert.ThrowsExactly<NotSupportedException>(() => stream.SetLength(0));
            Assert.ThrowsExactly<NotSupportedException>(() => stream.Write([1], 0, 1));
            byte[] buffer = new byte[8];
            Assert.AreEqual(0, stream.Read(buffer, 0, 0));
            Assert.AreEqual(2, stream.Read(buffer, 2, 2));
            Assert.AreEqual(1, await stream.ReadAsync(buffer, 4, 1, CancellationToken.None));
            CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, buffer[2..5]);
            Assert.IsFalse(stream.LimitExceeded);
            Assert.ThrowsExactly<RestResponseLimitException>(() => stream.Read(buffer, 0, buffer.Length));
            Assert.IsTrue(stream.LimitExceeded);
            CollectionAssert.AreEqual(new long[] { 2, 1, 1 }, observed);
        }
        Assert.AreEqual(5, source.ReadByte());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task OversizeWriteStopsBeforeTheDestinationAndTelemetryFaultsCannotLoseBytes(bool signing)
    {
        using var sink = new MemoryStream();
        using (var stream = new RestTransferStream(sink, false, 3, _ => throw new InvalidOperationException("observer"), signing))
        {
            Assert.IsTrue(stream.CanWrite);
            Assert.IsFalse(stream.CanRead);
            Assert.ThrowsExactly<NotSupportedException>(() => stream.Read(new byte[1], 0, 1));
            stream.Write([1, 2], 0, 2);
            stream.Flush();
            await stream.WriteAsync([3], 0, 1, CancellationToken.None);
            await stream.FlushAsync();
            Assert.IsFalse(stream.LimitExceeded);
            if (signing)
            {
                Assert.ThrowsExactly<RestContentPreparationException>(() => stream.Write([4], 0, 1));
            }
            else
            {
                Assert.ThrowsExactly<RestResponseLimitException>(() => stream.Write([4], 0, 1));
            }
            Assert.IsTrue(stream.LimitExceeded);
        }
        Assert.IsTrue(sink.CanWrite);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, sink.ToArray());
    }

    [TestMethod]
    public async Task BrokenTransportPreservesTheUnderlyingIoErrorAndResponseStatus()
    {
        using var broken = new BrokenStream();
        using var reader = new RestTransferStream(broken, true, long.MaxValue, status: 503);
        using var writer = new RestTransferStream(broken, false, long.MaxValue);
        byte[] buffer = new byte[5];
        var read = Assert.ThrowsExactly<RestResponseReadException>(() => reader.Read(buffer, 0, buffer.Length));
        var readAsync = await Assert.ThrowsExactlyAsync<RestResponseReadException>(() => reader.ReadAsync(buffer.AsMemory()).AsTask());
        Assert.AreEqual(503, read.HttpStatusCode);
        Assert.AreEqual(503, readAsync.HttpStatusCode);
        Assert.AreSame(broken.Failure, read.InnerException);
        Assert.AreSame(broken.Failure, readAsync.InnerException);
        var write = Assert.ThrowsExactly<RestRequestWriteException>(() => writer.Write(buffer, 0, buffer.Length));
        var writeAsync = await Assert.ThrowsExactlyAsync<RestRequestWriteException>(() => writer.WriteAsync(buffer.AsMemory()).AsTask());
        Assert.AreSame(broken.Failure, write.InnerException);
        Assert.AreSame(broken.Failure, writeAsync.InnerException);
        Assert.IsFalse(writer.LimitExceeded);
    }

    [TestMethod]
    public async Task ResponseCodecUsesDeclaredEncodingAndDoesNotInventValuesOnMalformedInput()
    {
        static RestDefaultContentCodec Text(string contentType) => RestDefaultContentCodec.ForResponse(
            new Dictionary<string, IReadOnlyList<string>> { ["Content-Type"] = [contentType] }, RestResponseFormat.Text);

        Assert.AreSame(RestDefaultContentCodec.Instance, Text("unparsable"));
        Assert.AreSame(RestDefaultContentCodec.Instance, Text("text/plain"));
        Assert.ThrowsExactly<RestDecodingException>(() => Text("text/plain; charset=not-an-encoding"));
        var latin = Text("text/plain; charset=\"iso-8859-1\"");
        using var bytes = new MemoryStream([0xe9]);
        Assert.AreEqual("é", (await latin.DecodeAsync<string>(bytes, RestResponseFormat.Text, default)).Value);
        bytes.Position = 0;
        var utf8 = RestDefaultContentCodec.Instance;
        await Assert.ThrowsExactlyAsync<RestDecodingException>(() => utf8.DecodeAsync<string>(bytes, RestResponseFormat.Text, default).AsTask());
        Assert.IsFalse(utf8.CanDecode(typeof(string), (RestResponseFormat)99));
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => utf8.DecodeAsync<int>(Stream.Null, RestResponseFormat.Bytes, default).AsTask());
        await Assert.ThrowsExactlyAsync<RestContentPreparationException>(() => utf8.EncodeAsync(RestBody.Text("\ud800"), Stream.Null, default).AsTask());
    }

    private sealed class BrokenStream : MemoryStream
    {
        internal IOException Failure { get; } = new("I/O interrupted");

        public override int Read(Span<byte> buffer) => throw Failure;
        public override void Write(ReadOnlySpan<byte> buffer) => throw Failure;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => ValueTask.FromException<int>(Failure);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            => ValueTask.FromException(Failure);
    }
}
