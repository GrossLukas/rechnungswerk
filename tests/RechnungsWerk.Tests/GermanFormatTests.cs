using RechnungsWerk.Core.Formatting;

namespace RechnungsWerk.Tests;

public sealed class GermanFormatTests
{
    [Theory]
    [InlineData("1.500", "1500")]
    [InlineData("1.234,56", "1234.56")]
    [InlineData("1234,5", "1234.5")]
    [InlineData("1,500", "1.5")]
    [InlineData("0,335", "0.335")]
    [InlineData(" 95 ", "95")]
    [InlineData("12.345.678,9", "12345678.9")]
    [InlineData(",5", "0.5")]
    public void Reads_numbers_written_the_german_way(string text, string expected)
    {
        Assert.True(GermanFormat.TryParseDecimal(text, out var value));
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), value);
    }

    [Theory]
    [InlineData("1.5")]
    [InlineData("1.50")]
    [InlineData("1.2345")]
    [InlineData("12.34.567")]
    [InlineData("1,2,3")]
    [InlineData("1e3")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(null)]
    public void Rejects_numbers_that_are_not_clearly_german(string? text)
    {
        Assert.False(GermanFormat.TryParseDecimal(text, out _));
    }

    [Fact]
    public void Amount_and_unit_stay_on_one_line()
    {
        Assert.Equal("1.234,50\u00A0€", GermanFormat.Money(1234.5m));
        Assert.Equal("-20,00\u00A0GBP", GermanFormat.Money(-20m, "GBP"));
        Assert.Equal("0,3375\u00A0€", GermanFormat.UnitPrice(0.3375m));
        Assert.Equal("5,5\u00A0%", GermanFormat.Percent(5.5m));
    }

    [Theory]
    [InlineData("2026-12-01", "2026-12-31", "01.12.2026 – 31.12.2026")]
    [InlineData("2026-12-01", "2026-12-01", "01.12.2026")]
    [InlineData("2026-12-01", null, "ab 01.12.2026")]
    [InlineData(null, "2026-12-31", "bis 31.12.2026")]
    [InlineData(null, null, "")]
    public void Period_without_a_limit_says_so(string? start, string? end, string expected) =>
        Assert.Equal(expected, GermanFormat.Period(Parse(start), Parse(end)));

    private static DateOnly? Parse(string? date) => date is null ? null : DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture);
}
