using ArturRios.Mosaic.Infrastructure.Http;
using ArturRios.Util.Test.Attributes;

namespace ArturRios.Mosaic.Infrastructure.Tests.Http;

public class BoundedContentTests
{
    [UnitFact]
    public async Task GivenABodyWithinTheBound_WhenRead_ThenAllOfItIsReturned()
    {
        // Arrange
        var content = new ByteArrayContent(new byte[100]);

        // Act
        var body = await BoundedContent.ReadAsync(content, 100, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(100, body!.Length);
    }

    [UnitFact]
    public async Task GivenAContentLengthOverTheBound_WhenRead_ThenNothingIsRead()
    {
        // Arrange
        var content = new ByteArrayContent(new byte[101]);

        // Act
        var body = await BoundedContent.ReadAsync(content, 100, TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(body);
    }

    [UnitFact]
    public async Task GivenAStreamLongerThanTheBoundWithoutALength_WhenRead_ThenItIsCutOff()
    {
        // Arrange
        var content = new StreamContent(new NonSeekableStream(new byte[100_000]));

        // Act
        var body = await BoundedContent.ReadAsync(content, 50_000, TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(content.Headers.ContentLength);
        Assert.Null(body);
    }

    private sealed class NonSeekableStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}
