using RechnungsWerk.Core.Invoicing;

namespace RechnungsWerk.Tests;

public sealed class CodeLabelTests
{
    [Theory]
    [InlineData("HUR", 1, "Stunde", "Stunde")]
    [InlineData("HUR", -1, "Stunde", "Stunde")]
    [InlineData("HUR", 12.25, "Stunden", "Stunden")]
    [InlineData("HUR", 0.5, "Stunden", "Stunden")]
    [InlineData("C62", 3, "Stück", "Stück")]
    [InlineData("MTK", 1, "Quadratmeter", "m²")]
    [InlineData("LM", 1, "laufender Meter", "lfm")]
    [InlineData("LM", 4, "laufende Meter", "lfm")]
    [InlineData("XBO", 6, "Flaschen", "Flaschen")]
    [InlineData("ZZZ", 2, "ZZZ", "ZZZ")]
    [InlineData(null, 2, "", "")]
    public void Units_follow_the_quantity_and_have_a_short_form_for_narrow_columns(string? code, double quantity, string label, string symbol)
    {
        Assert.Equal(label, UnitCodes.Label(code, (decimal)quantity));
        Assert.Equal(symbol, UnitCodes.Symbol(code, (decimal)quantity));
    }

    [Fact]
    public void Units_on_offer_are_known_and_told_apart()
    {
        Assert.All(UnitCodes.Common, unit => Assert.True(UnitCodes.IsKnown(unit.Code)));
        Assert.Equal(UnitCodes.Common.Count, UnitCodes.Common.Select(u => u.Label).Distinct().Count());
    }

    [Theory]
    [InlineData("58", "Überweisung", "SEPA-Überweisung")]
    [InlineData("58", null, "SEPA-Überweisung")]
    [InlineData("48", "Visa", "Kartenzahlung – Visa")]
    [InlineData("30", "Überweisung in Euro", "Überweisung in Euro")]
    [InlineData("1", "Kartenzahlung", "Kartenzahlung")]
    [InlineData("1", null, null)]
    [InlineData(null, "bar", "bar")]
    [InlineData(null, null, null)]
    [InlineData("997", null, "Zahlungsart 997")]
    public void Payment_means_are_named_once(string? code, string? information, string? expected) =>
        Assert.Equal(expected, CodeLabels.PaymentMeans(code, information));

    [Theory]
    [InlineData("AE", "Steuerschuldnerschaft des Leistungsempfängers", "VATEX-EU-AE", "VATEX-EU-AE")]
    [InlineData("AE", null, "VATEX-EU-AE", "VATEX-EU-AE")]
    [InlineData("E", "Steuerfrei nach § 4 Nr. 21 UStG", null, "Steuerfrei nach § 4 Nr. 21 UStG")]
    [InlineData("E", "Gebrauchtwagen", "VATEX-EU-F", "Gebrauchtwagen (VATEX-EU-F)")]
    [InlineData("E", null, "VATEX-EU-F", "VATEX-EU-F")]
    [InlineData("S", null, null, null)]
    public void The_reason_for_an_exemption_is_not_said_twice(string category, string? reason, string? code, string? expected) =>
        Assert.Equal(expected, CodeLabels.TaxExemption(category, reason, code));

    /// <summary>Beides trägt den Code E; „steuerbefreit“ ist aber nur das eine – im anderen Preis steckt Steuer.</summary>
    [Theory]
    [InlineData("VATEX-EU-F", "Differenzbesteuerung")]
    [InlineData("vatex-eu-j", "Differenzbesteuerung")]
    [InlineData("VATEX-EU-132", "Steuerbefreit")]
    [InlineData(null, "Steuerbefreit")]
    public void The_margin_scheme_is_not_called_an_exemption(string? code, string expected) =>
        Assert.Equal(expected, CodeLabels.TaxCategory("E", code));
}
