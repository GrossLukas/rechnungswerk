using System.Globalization;
using System.Linq.Expressions;
using System.Net;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RechnungsWerk.Web.Components.Shared;

namespace RechnungsWerk.Tests.Web;

public sealed class DecimalInputTests
{
    private sealed class Line
    {
        public decimal Number { get; init; }
    }

    [Theory]
    [InlineData("95", 2, "95,00")]
    [InlineData("24.9", 2, "24,90")]
    [InlineData("1250", 2, "1.250,00")]
    [InlineData("0.335", 2, "0,335")]
    [InlineData("7.5", 0, "7,5")]
    [InlineData("18", 0, "18")]
    public async Task Prices_always_show_cents_and_nothing_is_rounded_away(string stored, int minDecimals, string shown)
    {
        var line = new Line { Number = decimal.Parse(stored, CultureInfo.InvariantCulture) };
        Expression<Func<decimal>> expression = () => line.Number;
        await using var services = new ServiceCollection().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var output = await renderer.RenderComponentAsync<DecimalInput>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(DecimalInput.Value)] = line.Number,
                [nameof(DecimalInput.ValueExpression)] = expression,
                [nameof(DecimalInput.MinDecimals)] = minDecimals,
            }));
            return output.ToHtmlString();
        });

        Assert.Contains($"value=\"{shown}\"", WebUtility.HtmlDecode(html), StringComparison.Ordinal);
    }
}
