using App.Api.Services;
using Xunit;

namespace App.Tests;

public class InterviewTimeFormatterTests
{
    [Fact]
    public void Shows_the_start_in_vietnam_time()
    {
        var start = new DateTime(2026, 12, 10, 2, 0, 0, DateTimeKind.Utc);

        Assert.Equal("10/12/2026 09:00 (giờ Việt Nam, GMT+7)", InterviewTimeFormatter.ForEmail(start));
    }

    [Fact]
    public void Rolls_over_to_the_next_day_when_utc_is_late_evening()
    {
        var start = new DateTime(2026, 12, 10, 20, 30, 0, DateTimeKind.Utc);

        Assert.Equal("11/12/2026 03:30 (giờ Việt Nam, GMT+7)", InterviewTimeFormatter.ForEmail(start));
    }

    [Fact]
    public void Converts_a_local_kind_value_through_utc()
    {
        var local = new DateTime(2026, 12, 10, 2, 0, 0, DateTimeKind.Utc).ToLocalTime();

        Assert.Equal("10/12/2026 09:00 (giờ Việt Nam, GMT+7)", InterviewTimeFormatter.ForEmail(local));
    }

    [Fact]
    public void Treats_an_unspecified_kind_value_as_utc()
    {
        var start = new DateTime(2026, 12, 10, 2, 0, 0, DateTimeKind.Unspecified);

        Assert.Equal("10/12/2026 09:00 (giờ Việt Nam, GMT+7)", InterviewTimeFormatter.ForEmail(start));
    }
}
