using Microsoft.Extensions.Logging.Abstractions;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Invoicing;
using RechnungsWerk.Core.Validation;

namespace RechnungsWerk.Tests;

/// <summary>
/// Prüft die erzeugten Dateien mit dem echten KoSIT-Validator. Läuft nur, wenn RECHNUNGSWERK_VALIDATOR_URL gesetzt ist,
/// z. B. auf http://127.0.0.1:8081/ (Validator im Daemon-Modus, siehe README).
/// </summary>
[Trait("Category", "Validator")]
public sealed class KositValidatorIntegrationTests
{
    private static readonly string? ValidatorUrl = Environment.GetEnvironmentVariable("RECHNUNGSWERK_VALIDATOR_URL");

    /// <summary>
    /// Hinweise, die in Ordnung sind: Bei einem Abschlag steht oft noch kein Leistungsdatum fest, also auch nicht bei seiner
    /// Korrektur. Und die Regel CII-SR-476 zählt die Anhänge der ganzen Rechnung zusammen statt je Dokument – die Norm erlaubt
    /// beliebig viele (BG-24).
    /// </summary>
    private static bool IsExpected(InvoiceDocument document, string? ruleId) => ruleId switch
    {
        "BR-DE-TMP-32" => document is { DeliveryDate: null, ServicePeriodStart: null },
        "CII-SR-476" => true,
        _ => false,
    };

    [Theory]
    [MemberData(nameof(BusinessCaseTests.All), MemberType = typeof(BusinessCaseTests))]
    public async Task Invoice_is_accepted_by_the_kosit_validator(string name, EInvoiceFormat format)
    {
        Assert.SkipWhen(string.IsNullOrWhiteSpace(ValidatorUrl), "RECHNUNGSWERK_VALIDATOR_URL ist nicht gesetzt.");
        var document = TestInvoices.BusinessCases[name];

        var file = new EInvoiceWriter().Write(document, format);
        var xml = new EInvoiceReader().ExtractXml(file);
        var client = new KositValidatorClient(new HttpClient(), new ValidatorOptions { Url = ValidatorUrl, TimeoutSeconds = 120 },
            NullLogger<KositValidatorClient>.Instance);

        var report = await client.ValidateAsync(xml, TestContext.Current.CancellationToken);

        var problems = string.Join(Environment.NewLine, report.Messages.Select(m => $"{m.Level} {m.RuleId}: {m.Text}"));
        Assert.True(report.IsAcceptable, $"{name} als {format} abgelehnt:{Environment.NewLine}{problems}");
        // Auch Warnungen zählen: Manche Empfänger lehnen schon deswegen ab.
        Assert.True(report.Messages.All(m => IsExpected(document, m.RuleId)), $"{name} als {format}:{Environment.NewLine}{problems}");
        Assert.Equal((format, document.Kind) switch
        {
            (EInvoiceFormat.ZugferdPdf, _) => "EN16931 (CII)",
            (EInvoiceFormat.XRechnungCii, _) => "EN16931 XRechnung (CII)",
            (_, InvoiceKind.CreditNote) => "EN16931 XRechnung (UBL CreditNote)",
            _ => "EN16931 XRechnung (UBL Invoice)",
        }, report.ScenarioName);
    }
}
