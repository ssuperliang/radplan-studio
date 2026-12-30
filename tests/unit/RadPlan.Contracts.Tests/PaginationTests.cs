using System.Text.Json;
using RadPlan.Contracts.Pagination;
using Xunit;

namespace RadPlan.Contracts.Tests;

public sealed class PaginationTests
{
    [Fact]
    public void Page_request_uses_default_limit_when_omitted()
    {
        var request = PageRequest.Create();

        Assert.Equal(PageRequest.DefaultLimit, request.Limit);
        Assert.Null(request.Cursor);
    }

    [Fact]
    public void Page_request_normalizes_blank_cursor_to_null()
    {
        Assert.Null(PageRequest.Create(10, "   ").Cursor);
        Assert.Equal("abc", PageRequest.Create(10, "abc").Cursor);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(PageRequest.MaxLimit)]
    public void Page_request_accepts_inclusive_limit_bounds(int limit)
    {
        Assert.Equal(limit, PageRequest.Create(limit).Limit);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(PageRequest.MaxLimit + 1)]
    public void Page_request_rejects_out_of_range_limit_with_actionable_error(int limit)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => PageRequest.Create(limit));

        Assert.Equal("limit", exception.ParamName);
        Assert.Contains($"between 1 and {PageRequest.MaxLimit}", exception.Message);
    }

    [Fact]
    public void Page_response_omits_derived_has_more_flag_from_json()
    {
        var page = new PageResponse<string>(["a", "b"], NextCursor: "next");

        var json = JsonSerializer.Serialize(page, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.Equal("{\"items\":[\"a\",\"b\"],\"nextCursor\":\"next\"}", json);
        Assert.True(page.HasMore);
        Assert.False(new PageResponse<string>(["a"], null).HasMore);
    }
}
