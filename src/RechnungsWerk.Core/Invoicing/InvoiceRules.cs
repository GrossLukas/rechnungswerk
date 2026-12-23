using RechnungsWerk.Core.EInvoice;

namespace RechnungsWerk.Core.Invoicing;

/// <summary>Wo sich ein Mangel beheben lässt.</summary>
public enum InvoiceProblemSource
{
    Invoice,
    Customer,
    Company,
}

public sealed record InvoiceProblem(InvoiceProblemSource Source, string Message);

/// <summary>
/// Prüft, was Gesetz und Norm für eine Rechnung verlangen, und sagt verständlich, was fehlt. Das ersetzt den
/// KoSIT-Validator nicht, findet aber auch ohne ihn, was sonst erst der Empfänger bemerkt.
/// </summary>
public static class InvoiceRules
{
    /// <summary>Dateiarten, die eine E-Rechnung als Beilage enthalten darf (EN 16931, BT-125).</summary>
    public static readonly IReadOnlyDictionary<string, string> AttachmentTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".csv"] = "text/csv",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ods"] = "application/vnd.oasis.opendocument.spreadsheet",
    };

    public static IReadOnlyList<InvoiceProblem> Check(InvoiceDocument document, EInvoiceFormat format) =>
        [.. CheckCompany(document), .. CheckCustomer(document, format), .. CheckInvoice(document)];

    /// <summary>Was die Positionen einer Rechnung steuerlich nicht zusammen sein dürfen; <c>null</c>, wenn alles passt.</summary>
    public static string? MixedTaxes(IEnumerable<VatCategory> categories)
    {
        var used = categories.Distinct().ToList();
        if (used.Count > 1 && used.Contains(VatCategory.OutOfScope))
        {
            return "Nicht steuerbare Leistungen dürfen nicht mit anderen auf einer Rechnung stehen. Schreib dafür zwei Rechnungen.";
        }

        // Die Norm fasst alles unter dem Code E zu einer Gruppe mit einem Grund zusammen (BR-E-01).
        return used.Count(c => c.Code() == VatCategory.Exempt.Code()) > 1
            ? "Auf eine Rechnung passt nur ein Grund, keine Steuer auszuweisen: steuerfrei oder eine Art der Differenzbesteuerung. Schreib dafür zwei Rechnungen."
            : null;
    }

    /// <summary>
    /// Muss ein Datum auf der Rechnung stehen, an dem geleistet wurde? Bei einem Abschlag ist es oft noch nicht vereinbart; dann
    /// sagt die Rechnung das (UStAE 14.8 Abs. 4). Storno und Gutschrift nennen die Rechnung, um die es geht, und müssen es nicht
    /// wiederholen (§ 31 Abs. 5 UStDV). Für Lieferungen in ein anderes EU-Land verlangt die Norm die Angabe immer (BR-IC-11).
    /// </summary>
    public static bool NeedsServiceDate(InvoiceKind kind, IEnumerable<VatCategory> categories) =>
        (kind != InvoiceKind.Partial && !kind.IsCorrection()) || categories.Contains(VatCategory.IntraCommunity);

    private static IEnumerable<InvoiceProblem> CheckCompany(InvoiceDocument document)
    {
        static InvoiceProblem Problem(string message) => new(InvoiceProblemSource.Company, message);
        var seller = document.Seller;

        if (AnyEmpty(seller.Name, seller.Street, seller.PostalCode, seller.City))
        {
            yield return Problem("Im Firmenprofil fehlen Name oder Anschrift.");
        }

        if (AnyEmpty(seller.ContactName, seller.Phone, seller.Email))
        {
            yield return Problem("Im Firmenprofil fehlen Ansprechperson, Telefon oder E-Mail-Adresse.");
        }

        if (!Countries.IsKnown(seller.CountryCode))
        {
            yield return Problem($"Den Ländercode „{seller.CountryCode}“ im Firmenprofil gibt es nicht.");
        }

        if (AllEmpty(seller.VatId, seller.TaxNumber))
        {
            yield return Problem("Im Firmenprofil fehlen Steuernummer und USt-IdNr. – eine davon muss auf jede Rechnung.");
        }

        if (AllEmpty(seller.VatId) && (Uses(document, VatCategory.IntraCommunity) || Uses(document, VatCategory.Export)))
        {
            yield return Problem("Für innergemeinschaftliche Lieferungen und Ausfuhren muss deine USt-IdNr. im Firmenprofil stehen.");
        }

        if (AllEmpty(seller.VatId) && Uses(document, VatCategory.ReverseCharge) && IsBuyerElsewhereInTheUnion(document))
        {
            yield return Problem("Sitzt der Kunde in einem anderen EU-Land und schuldet die Steuer, muss deine USt-IdNr. im Firmenprofil stehen.");
        }

        // Bei nicht steuerbaren Leistungen darf die USt-IdNr. nicht in der Datei stehen; ausweisen muss sich der Absender trotzdem.
        if (Uses(document, VatCategory.OutOfScope) && AllEmpty(seller.TaxNumber, seller.RegisterNumber))
        {
            yield return Problem("Für nicht steuerbare Leistungen muss deine Steuernummer oder Registernummer im Firmenprofil stehen.");
        }

        if (IsDirectDebit(document) && AllEmpty(seller.CreditorId))
        {
            yield return Problem("Für Lastschriften muss deine Gläubiger-ID im Firmenprofil stehen.");
        }
    }

    private static IEnumerable<InvoiceProblem> CheckCustomer(InvoiceDocument document, EInvoiceFormat format)
    {
        static InvoiceProblem Problem(string message) => new(InvoiceProblemSource.Customer, message);
        var buyer = document.Buyer;

        if (AnyEmpty(buyer.Name, buyer.Street, buyer.PostalCode, buyer.City))
        {
            yield return Problem("Beim Kunden fehlen Name oder Anschrift.");
        }

        if (!Countries.IsKnown(buyer.CountryCode))
        {
            yield return Problem($"Den Ländercode „{buyer.CountryCode}“ beim Kunden gibt es nicht.");
        }

        if (format != EInvoiceFormat.ZugferdPdf && AllEmpty(buyer.LeitwegId, buyer.Email))
        {
            yield return Problem("Eine XRechnung braucht eine E-Mail-Adresse oder Leitweg-ID des Kunden. Trag sie beim Kunden ein, oder nimm das Format ZUGFeRD.");
        }

        if (Uses(document, VatCategory.ReverseCharge))
        {
            // Bei Dienstleistungen in ein anderes EU-Land gehören beide USt-IdNrn. auf die Rechnung (§ 14a Abs. 1 UStG).
            if (IsBuyerElsewhereInTheUnion(document) && AllEmpty(buyer.VatId))
            {
                yield return Problem("Sitzt der Kunde in einem anderen EU-Land und schuldet die Steuer, muss seine USt-IdNr. beim Kunden stehen.");
            }
            else if (AllEmpty(buyer.VatId, buyer.RegisterNumber))
            {
                yield return Problem("Schuldet der Kunde die Steuer, muss seine USt-IdNr. oder Registernummer beim Kunden stehen.");
            }
        }

        if (Uses(document, VatCategory.IntraCommunity) && AllEmpty(buyer.VatId))
        {
            yield return Problem("Für eine innergemeinschaftliche Lieferung muss die USt-IdNr. des Kunden beim Kunden stehen.");
        }

        if (IsDirectDebit(document))
        {
            if (!Iban.IsValid(buyer.Iban))
            {
                yield return Problem("Für die Lastschrift fehlt beim Kunden eine gültige IBAN.");
            }

            if (AllEmpty(buyer.MandateReference))
            {
                yield return Problem("Für die Lastschrift fehlt beim Kunden die Mandatsreferenz.");
            }
        }
    }

    private static IEnumerable<InvoiceProblem> CheckInvoice(InvoiceDocument document)
    {
        static InvoiceProblem Problem(string message) => new(InvoiceProblemSource.Invoice, message);

        if (AllEmpty(document.Number))
        {
            yield return Problem("Die Rechnungsnummer fehlt.");
        }

        if (document.Lines.Count == 0)
        {
            yield return Problem("Die Rechnung braucht mindestens eine Position.");
        }

        for (var i = 0; i < document.Lines.Count; i++)
        {
            var line = document.Lines[i];
            if (AllEmpty(line.Name))
            {
                yield return Problem($"Position {i + 1} hat keine Bezeichnung.");
            }

            if (line.UnitPrice < 0m)
            {
                yield return Problem($"Position {i + 1} hat einen negativen Preis. Für einen Abzug gib stattdessen eine negative Menge an.");
            }

            if (!UnitCodes.IsKnown(line.UnitCode))
            {
                yield return Problem($"Die Einheit „{line.UnitCode}“ in Position {i + 1} ist unbekannt.");
            }

            if (!document.Seller.IsSmallBusiness && line is { VatCategory: VatCategory.Standard, VatRate: <= 0m })
            {
                yield return Problem($"Position {i + 1} hat keinen Steuersatz.");
            }
        }

        if (Uses(document, VatCategory.Exempt) && AllEmpty(document.TaxExemptionReason))
        {
            yield return Problem("Für steuerfreie Positionen fehlt der Befreiungsgrund, z. B. „Steuerfrei nach § 4 Nr. 21 UStG“.");
        }

        if (!document.Seller.IsSmallBusiness && MixedTaxes(document.Lines.Select(l => l.VatCategory)) is { } mixed)
        {
            yield return Problem(mixed);
        }

        var destination = document.DeliverTo?.CountryCode ?? document.Buyer.CountryCode;
        if (Uses(document, VatCategory.IntraCommunity) && !IsOtherMemberState(destination, document.Seller.CountryCode))
        {
            yield return Problem("Eine innergemeinschaftliche Lieferung geht in ein anderes EU-Land. Prüf die Lieferanschrift oder das Land des Kunden.");
        }

        if (Uses(document, VatCategory.Export) && IsMemberState(destination))
        {
            yield return Problem("Eine Ausfuhr geht in ein Land außerhalb der EU. Prüf die Lieferanschrift oder das Land des Kunden.");
        }

        if (document.DeliveryDate is null && (document.ServicePeriodStart is null || document.ServicePeriodEnd is null)
            && NeedsServiceDate(document.Kind, document.Lines.Select(l => l.VatCategory)))
        {
            yield return Problem("Das Leistungsdatum oder der Leistungszeitraum fehlt.");
        }

        if (document.Kind.IsCorrection() && document.CorrectedInvoice is null)
        {
            yield return Problem("Die Angabe fehlt, welche Rechnung hier korrigiert wird.");
        }

        if (document.Kind != InvoiceKind.Cancellation && InvoiceCalculator.Calculate(document).GrandTotal < 0m)
        {
            yield return Problem("Der Gesamtbetrag ist negativ. Um Geld zurückzugeben, schreib eine Gutschrift zur ursprünglichen Rechnung.");
        }

        if (document.Attachments.Select(a => a.FileName.ToUpperInvariant()).Distinct().Count() != document.Attachments.Count)
        {
            yield return Problem("Zwei Anhänge haben denselben Namen. Benenne einen davon um.");
        }

        if (document.Attachments.FirstOrDefault(a => !AttachmentTypes.Values.Contains(a.MimeType)) is { } attachment)
        {
            yield return Problem($"Der Anhang „{attachment.FileName}“ ist nicht erlaubt. Möglich sind PDF, PNG, JPEG, CSV, XLSX und ODS.");
        }
    }

    // Bei Kleinunternehmern sind alle Positionen steuerfrei nach § 19 UStG, gleich was an ihnen steht.
    private static bool Uses(InvoiceDocument document, VatCategory category) =>
        !document.Seller.IsSmallBusiness && document.Lines.Any(l => l.VatCategory == category);

    private static bool IsDirectDebit(InvoiceDocument document) => document.PaymentMethod == PaymentMethod.DirectDebit && !document.Kind.IsCorrection();

    private static bool IsBuyerElsewhereInTheUnion(InvoiceDocument document) =>
        Countries.IsInEuropeanUnion(document.Buyer.CountryCode)
        && !string.Equals(document.Buyer.CountryCode.Trim(), document.Seller.CountryCode.Trim(), StringComparison.OrdinalIgnoreCase);

    // Nordirland gehört beim Warenverkehr weiter zum Binnenmarkt; dafür gibt es den Code XI.
    private static bool IsMemberState(string? country) => Countries.IsInEuropeanUnion(country) || country?.Trim().ToUpperInvariant() == "XI";

    private static bool IsOtherMemberState(string? country, string seller) =>
        IsMemberState(country) && !string.Equals(country?.Trim(), seller.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool AnyEmpty(params string?[] values) => values.Any(string.IsNullOrWhiteSpace);

    private static bool AllEmpty(params string?[] values) => values.All(string.IsNullOrWhiteSpace);
}
