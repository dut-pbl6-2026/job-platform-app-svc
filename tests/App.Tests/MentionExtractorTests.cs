using App.Core.Collaboration;
using Xunit;

namespace App.Tests;

public class MentionExtractorTests
{
    [Fact]
    public void Extracts_unique_mentioned_user_ids()
    {
        var an = Guid.NewGuid();
        var binh = Guid.NewGuid();
        var body = $"Nhờ @[Nguyễn Văn An]({an}) kiểm tra, và @[Trần Bình]({binh}) phản hồi. @[An]({an})";

        Assert.Equal([an, binh], MentionExtractor.Extract(body));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Không có mention nào")]
    [InlineData("@An chỉ là chữ thường")]
    public void Returns_empty_without_tokens(string? body)
    {
        Assert.Empty(MentionExtractor.Extract(body));
    }

    [Theory]
    [InlineData("@[An](not-a-guid)")]
    [InlineData("@[An](11111111-1111-1111-1111-11111111111)")]
    [InlineData("@[](11111111-1111-1111-1111-111111111111)")]
    [InlineData("@[An] (11111111-1111-1111-1111-111111111111)")]
    public void Ignores_malformed_tokens(string body)
    {
        Assert.Empty(MentionExtractor.Extract(body));
    }
}
