using System.Globalization;
using System.Text;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Events;
using PdfSharp.Pdf;
using RechnungsWerk.Core.EInvoice;
using RechnungsWerk.Core.Formatting;
using RechnungsWerk.Core.Invoicing;

namespace RechnungsWerk.Core.Pdf;

/// <summary>Erzeugt das sichtbare Rechnungs-PDF: A4, Anschriftfeld nach DIN 5008 Form B.</summary>
public sealed class InvoicePdfRenderer
{
    /// <summary>Nur zum Ansehen, ohne Rechnungsdaten. Ein Entwurf ist auf jeder Seite als solcher gekennzeichnet.</summary>
    public byte[] Render(InvoiceDocument document, InvoiceCalculation calculation, bool isDraft = false) =>
        Render(document, calculation, isDraft, finish: null);

    /// <summary>ZUGFeRD-PDF: PDF/A-3 mit dem Rechnungs-XML und den Beilagen darin.</summary>
    internal byte[] RenderZugferd(InvoiceDocument document, InvoiceCalculation calculation, byte[] invoiceXml) =>
        Render(document, calculation, isDraft: false, pdf => ZugferdContainer.Apply(pdf, invoiceXml, document.Attachments));

    private static byte[] Render(InvoiceDocument document, InvoiceCalculation calculation, bool isDraft, Action<PdfDocument>? finish)
    {
        EmbeddedFontResolver.EnsureRegistered();

        var title = InvoiceXml.SingleLine($"{document.Kind.Title()} {document.Number}")!;
        using var pdf = new PdfDocument();
        pdf.Info.Title = isDraft ? $"Entwurf {title}" : title;
        pdf.Info.Author = InvoiceXml.SingleLine(document.Seller.Name) ?? "";
        pdf.Info.Subject = InvoiceXml.SingleLine($"{title} an {document.Buyer.Name}")!;
        pdf.Info.Creator = "RechnungsWerk";
        // Ganze Sekunden: Genauer kann PDF es nicht festhalten, und die Metadaten sollen dieselbe Zeit nennen.
        var now = DateTime.Now;
        pdf.Info.CreationDate = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerSecond));
        pdf.Info.ModificationDate = pdf.Info.CreationDate;
        pdf.RenderEvents.RenderTextEvent += ReplaceMissingGlyphs;

        new Layout(pdf, document, calculation, isDraft).Render();
        finish?.Invoke(pdf);

        using var output = new MemoryStream();
        pdf.Save(output, false);
        return output.ToArray();
    }

    /// <summary>
    /// Die Schrift kennt lateinische, griechische und kyrillische Zeichen. Für alles andere bliebe eine leere Stelle, und
    /// PDF/A verbietet sie; ein Fragezeichen zeigt wenigstens, dass dort etwas steht. Das Rechnungs-XML behält das Original.
    /// </summary>
    private static void ReplaceMissingGlyphs(object sender, RenderTextEventArgs args)
    {
        var pairs = args.CodePointGlyphIndexPairs;
        for (var i = 0; i < pairs.Length; i++)
        {
            if (pairs[i].GlyphIndex == 0)
            {
                pairs[i].CodePoint = '?';
                args.ReevaluateGlyphIndices = true;
            }
        }
    }

    private sealed class Layout(PdfDocument pdf, InvoiceDocument doc, InvoiceCalculation calc, bool isDraft)
    {
        private const double Mm = 72 / 25.4;
        private const double Left = 25 * Mm;
        private const double Right = 190 * Mm;
        private const double ContentBottom = 266 * Mm;
        private const double Width = Right - Left;

        private static readonly XPdfFontOptions FontOptions = new(PdfFontEncoding.Unicode);
        private static readonly XColor Ink = XColor.FromArgb(31, 41, 55);
        private static readonly XColor Muted = XColor.FromArgb(100, 108, 122);
        private static readonly XColor Accent = XColor.FromArgb(15, 98, 254);
        private static readonly XColor Rule = XColor.FromArgb(222, 226, 232);
        private static readonly XColor HeaderFill = XColor.FromArgb(243, 245, 248);
        private static readonly XColor DraftMark = XColor.FromArgb(232, 236, 242);

        private readonly XBrush ink = new XSolidBrush(Ink);
        private readonly XBrush muted = new XSolidBrush(Muted);
        private readonly List<PdfPage> pages = [];
        private readonly Dictionary<(double Size, bool Bold), XFont> fonts = [];
        private readonly bool showVat = doc.StatesVat;
        private readonly string title = $"{doc.Kind.Title()} {doc.Number}";

        private PdfPage page = null!;
        private XGraphics gfx = null!;
        private double y;
        private double headerBottom;

        private XFont Font(double size, bool bold = false)
        {
            if (!fonts.TryGetValue((size, bold), out var font))
            {
                font = new XFont(EmbeddedFontResolver.FamilyName, size, bold ? XFontStyleEx.Bold : XFontStyleEx.Regular, FontOptions);
                fonts[(size, bold)] = font;
            }

            return font;
        }

        public void Render()
        {
            NewPage(first: true);
            DrawLetterHead();
            DrawAddressField();
            DrawInfoBlock();
            DrawTitleAndNote();
            DrawTable();
            DrawTotals();
            DrawPrepayments();
            DrawClosingText();
            gfx.Dispose();
            DrawFooters();
        }

        private void NewPage(bool first)
        {
            if (!first)
            {
                gfx.Dispose();
            }

            page = pdf.AddPage();
            page.Size = PageSize.A4;
            pages.Add(page);
            gfx = XGraphics.FromPdfPage(page);
            y = first ? 0 : 20 * Mm;

            if (isDraft)
            {
                DrawDraftMark();
            }

            if (!first)
            {
                var font = Font(8);
                Text(Fit($"{title} · Fortsetzung", font, Width), font, muted, Left, y);
                y += 8 * Mm;
            }
        }

        /// <summary>Quer über die Seite und hinter dem Text, damit niemand einen Entwurf für die Rechnung hält.</summary>
        private void DrawDraftMark()
        {
            var state = gfx.Save();
            var center = new XPoint(page.Width.Point / 2, page.Height.Point / 2);
            gfx.RotateAtTransform(-52, center);
            var font = Font(110, bold: true);
            var size = gfx.MeasureString("ENTWURF", font);
            gfx.DrawString("ENTWURF", font, new XSolidBrush(DraftMark), center.X - size.Width / 2, center.Y - size.Height / 2, XStringFormats.TopLeft);
            gfx.Restore(state);
        }

        private void EnsureSpace(double height, bool repeatTableHeader = false)
        {
            if (y + height <= ContentBottom)
            {
                return;
            }

            NewPage(first: false);
            if (repeatTableHeader)
            {
                DrawTableHeader();
            }
        }

        private void DrawLetterHead()
        {
            var textWidth = Width - DrawLogo();
            var name = doc.Seller.Name;
            var size = 15d;
            while (size > 10 && gfx.MeasureString(name, Font(size, bold: true)).Width > textWidth)
            {
                size -= 0.5;
            }

            Text(Fit(name, Font(size, bold: true), textWidth), Font(size, bold: true), ink, Left, 15 * Mm);
            var contact = Join(" · ", doc.Seller.Street, $"{doc.Seller.PostalCode} {doc.Seller.City}", doc.Seller.Phone, doc.Seller.Email);
            var lineY = 22 * Mm;
            foreach (var line in Wrap(contact, Font(8), textWidth).Take(2))
            {
                Text(line, Font(8), muted, Left, lineY);
                lineY += 3.4 * Mm;
            }

            gfx.DrawLine(new XPen(Accent, 1.2), Left, 29.5 * Mm, Right, 29.5 * Mm);
        }

        /// <summary>Logo rechts oben, höchstens 55 × 17 mm. Zurück kommt der Platz, der links davon fehlt.</summary>
        private double DrawLogo()
        {
            if (doc.Logo is not { Length: > 0 } bytes)
            {
                return 0;
            }

            using var image = XImage.FromStream(new MemoryStream(bytes, writable: false));
            // PDF/A verbietet das Weichzeichnen vergrößerter Bilder.
            image.Interpolate = false;
            var scale = Math.Min(55 * Mm / image.PixelWidth, 17 * Mm / image.PixelHeight);
            var width = image.PixelWidth * scale;
            var height = image.PixelHeight * scale;
            gfx.DrawImage(image, Right - width, 26.5 * Mm - height, width, height);
            return width + 6 * Mm;
        }

        private void DrawAddressField()
        {
            var sender = Join(" · ", doc.Seller.Name, doc.Seller.Street, $"{doc.Seller.PostalCode} {doc.Seller.City}");
            var senderFont = Font(7);
            Text(Fit(sender, senderFont, 85 * Mm), senderFont, muted, Left, 47 * Mm);
            gfx.DrawLine(new XPen(Rule, 0.5), Left, 51 * Mm, Left + 85 * Mm, 51 * Mm);

            var lines = new List<string?>
            {
                doc.Buyer.Name,
                doc.Buyer.ContactName,
                doc.Buyer.AddressSupplement,
                doc.Buyer.Street,
                $"{doc.Buyer.PostalCode} {doc.Buyer.City}",
            };
            if (!string.Equals(doc.Buyer.CountryCode, doc.Seller.CountryCode, StringComparison.OrdinalIgnoreCase))
            {
                lines.Add(Countries.Name(doc.Buyer.CountryCode).ToUpper(GermanFormat.Culture));
            }

            // Name und Anschrift des Empfängers sind Pflichtangaben (§ 14 Abs. 4 UStG): umbrechen statt kürzen.
            var font = Font(10);
            var lineY = 55 * Mm;
            foreach (var part in lines.Where(l => !string.IsNullOrWhiteSpace(l)).SelectMany(l => Wrap(l!, font, 85 * Mm)))
            {
                Text(part, font, ink, Left, lineY);
                lineY += 4.6 * Mm;
            }

            headerBottom = Math.Max(headerBottom, lineY);
        }

        private void DrawInfoBlock()
        {
            var rows = new List<(string Label, string? Value)>
            {
                ("Rechnungsnummer", doc.Number),
                ("Rechnungsdatum", GermanFormat.Date(doc.IssueDate)),
            };
            if (doc.CorrectedInvoice is { } original)
            {
                rows.Add(("Zur Rechnung", original.Number));
                rows.Add(("vom", GermanFormat.Date(original.IssueDate)));
            }

            rows.Add(InvoiceTexts.ServiceDate(doc));
            rows.Add(("Kundennummer", doc.Buyer.CustomerNumber));
            rows.Add(("Unsere Lieferantennr.", doc.Buyer.SupplierNumber));
            rows.Add(string.IsNullOrWhiteSpace(doc.Buyer.LeitwegId) ? ("Ihre Referenz", doc.BuyerReference) : ("Leitweg-ID", doc.Buyer.LeitwegId));
            rows.Add(("Bestellnummer", doc.OrderReference));
            rows.Add(("Vertrag", doc.ContractReference));
            rows.Add(("Projekt", doc.ProjectReference));
            rows.Add(("Ihre USt-IdNr.", InvoiceFields.VatId(doc.Buyer.VatId, calc)));
            if (calc.DuePayable > 0m && !doc.Kind.IsCorrection())
            {
                rows.Add(("Fällig am", GermanFormat.Date(doc.DueDate)));
            }

            var labelFont = Font(8.5);
            var valueFont = Font(8.5, bold: true);
            var rowY = 50 * Mm;
            foreach (var (label, value) in rows.Where(r => !string.IsNullOrWhiteSpace(r.Value)))
            {
                // Lange Referenzen brechen um; sie stehen vollständig auch in den Rechnungsdaten.
                Text(label, labelFont, muted, 118 * Mm, rowY);
                foreach (var part in Wrap(value!, valueFont, 38 * Mm))
                {
                    TextRight(part, valueFont, ink, Right, rowY);
                    rowY += 3.8 * Mm;
                }

                rowY += 1.2 * Mm;
            }

            headerBottom = Math.Max(headerBottom, rowY);
        }

        private void DrawTitleAndNote()
        {
            // Der Titel rückt nur nach unten, wenn Anschrift oder Angaben rechts mehr Zeilen brauchen.
            y = Math.Max(100 * Mm, headerBottom + 6 * Mm);
            foreach (var line in Wrap(title, Font(16, bold: true), Width))
            {
                Text(line, Font(16, bold: true), ink, Left, y);
                y += 7 * Mm;
            }

            y += 3 * Mm;
            if (InvoiceTexts.Correction(doc) is { } correction)
            {
                Paragraph(correction, Font(9.5));
            }

            if (doc.DeliverTo is { } address)
            {
                var country = string.Equals(address.CountryCode, doc.Seller.CountryCode, StringComparison.OrdinalIgnoreCase) ? null : Countries.Name(address.CountryCode);
                Paragraph("Lieferanschrift: " + Join(", ", address.Name, address.Street, $"{address.PostalCode} {address.City}", country), Font(9.5));
            }

            if (!string.IsNullOrWhiteSpace(doc.Note))
            {
                Paragraph(doc.Note!, Font(9.5));
            }
        }

        private void Paragraph(string text, XFont font)
        {
            var lineHeight = font.Size * 0.485 * Mm;
            foreach (var line in Wrap(text.Trim(), font, Width))
            {
                EnsureSpace(lineHeight);
                Text(line, font, ink, Left, y);
                y += lineHeight;
            }

            y += 2.5 * Mm;
        }

        // Spaltenpositionen in mm ab linkem Rand; ohne Steuerspalte rücken die Zahlen nach rechts.
        private double ColName => Left + 9 * Mm;
        private double ColNameWidth => (showVat ? 62 : 74) * Mm;
        private double ColQtyRight => Left + (showVat ? 87 : 99) * Mm;
        private double ColUnit => Left + (showVat ? 89 : 101) * Mm;
        private double ColPriceRight => Left + (showVat ? 125 : 137) * Mm;
        private double ColVatRight => Left + 137 * Mm;
        private double ColAmountRight => Right - 1.5 * Mm;

        private void DrawTableHeader()
        {
            var font = Font(8, bold: true);
            gfx.DrawRectangle(new XSolidBrush(HeaderFill), Left, y, Width, 7 * Mm);
            var textY = y + 2.2 * Mm;
            Text("Pos.", font, muted, Left + 1.5 * Mm, textY);
            Text("Bezeichnung", font, muted, ColName, textY);
            TextRight("Menge", font, muted, ColQtyRight, textY);
            Text("Einheit", font, muted, ColUnit, textY);
            TextRight("Einzelpreis", font, muted, ColPriceRight, textY);
            if (showVat)
            {
                TextRight("USt.", font, muted, ColVatRight, textY);
            }

            TextRight("Betrag", font, muted, ColAmountRight, textY);
            y += 9 * Mm;
        }

        private void DrawTable()
        {
            EnsureSpace(20 * Mm);
            DrawTableHeader();

            var nameFont = Font(9);
            var descriptionFont = Font(8);
            var numberFont = Font(9);
            var rule = new XPen(Rule, 0.5);

            foreach (var line in calc.Lines)
            {
                var nameLines = Wrap(line.Item.Name, nameFont, ColNameWidth).ToList();
                var descriptionLines = string.IsNullOrWhiteSpace(line.Item.Description)
                    ? []
                    : Wrap(line.Item.Description.Trim(), descriptionFont, ColNameWidth).ToList();
                if (line.Item is { ServicePeriodStart: { } start, ServicePeriodEnd: { } end })
                {
                    var (label, value) = InvoiceTexts.ServiceDate(start, end);
                    descriptionLines.AddRange(Wrap($"{label}: {value}", descriptionFont, ColNameWidth));
                }

                if (line.DiscountAmount != 0m)
                {
                    descriptionLines.AddRange(Wrap($"abzüglich {GermanFormat.Percent(line.Item.DiscountPercent)} Rabatt: {Money(-line.DiscountAmount)}",
                        descriptionFont, ColNameWidth));
                }

                // Eine Beschreibung kann länger sein als eine Seite: Kopf und Zahlen bleiben zusammen, der Rest läuft weiter.
                EnsureSpace(nameLines.Count * 4.3 * Mm + Math.Min(descriptionLines.Count, 3) * 3.8 * Mm + 3 * Mm, repeatTableHeader: true);

                Text(line.Position.ToString(GermanFormat.Culture), numberFont, muted, Left + 1.5 * Mm, y);
                TextRight(GermanFormat.Quantity(line.Item.Quantity), numberFont, ink, ColQtyRight, y);
                Text(Fit(UnitCodes.Symbol(line.Item.UnitCode, line.Item.Quantity), numberFont, 16 * Mm), numberFont, ink, ColUnit, y);
                TextRight(GermanFormat.UnitPrice(line.Item.UnitPrice, doc.Currency), numberFont, ink, ColPriceRight, y);
                if (showVat)
                {
                    TextRight(ShortVat(line), numberFont, ink, ColVatRight, y);
                }

                TextRight(Money(line.NetAmount), numberFont, ink, ColAmountRight, y);

                foreach (var nameLine in nameLines)
                {
                    Text(nameLine, nameFont, ink, ColName, y);
                    y += 4.3 * Mm;
                }

                foreach (var descriptionLine in descriptionLines)
                {
                    EnsureSpace(3.8 * Mm, repeatTableHeader: true);
                    Text(descriptionLine, descriptionFont, muted, ColName, y);
                    y += 3.8 * Mm;
                }

                y += 3 * Mm;
                gfx.DrawLine(rule, Left, y - 1.5 * Mm, Right, y - 1.5 * Mm);
            }

            y += 2 * Mm;
        }

        /// <summary>Steuersatz oder Kürzel für die schmale Spalte; was es bedeutet, steht bei den Summen.</summary>
        private static string ShortVat(CalculatedLine line) => line.VatCategory switch
        {
            VatCategory.Standard or VatCategory.ZeroRated => GermanFormat.Percent(line.VatRate),
            VatCategory.ReverseCharge => "§ 13b",
            VatCategory.OutOfScope => "–",
            _ when line.VatCategory.IsMarginScheme() => "§ 25a",
            _ => "frei",
        };

        private void DrawTotals()
        {
            var rows = new List<(string Label, decimal? Value, bool Strong)>();
            if (calc.DiscountTotal != 0m)
            {
                rows.Add(("Summe der Positionen", calc.LineTotal, false));
                rows.Add(($"abzüglich {GermanFormat.Percent(doc.DiscountPercent)} Rabatt", -calc.DiscountTotal, false));
            }

            // Das Entgelt muss nach Steuersätzen und Befreiungen aufgeschlüsselt sein (§ 14 Abs. 4 Nr. 7 UStG).
            if (showVat)
            {
                // Bei der Differenzbesteuerung ist der Preis kein Nettobetrag, und „0,00 €“ läse sich, als wäre keine Steuer darin.
                rows.Add((calc.Taxes.Any(t => t.VatCategory.IsMarginScheme()) ? "Zwischensumme" : "Summe netto", calc.NetTotal, false));
                rows.AddRange(calc.Taxes.Select(t => (TaxLabel(t), t.VatCategory.IsMarginScheme() ? null : (decimal?)t.TaxAmount, false)));
            }

            rows.Add((doc.Kind == InvoiceKind.CreditNote ? "Gutschriftbetrag" : "Gesamtbetrag", calc.GrandTotal, true));
            if (calc.Prepaid != 0m)
            {
                var isPaid = doc.PaymentMethod.IsAlreadyPaid() && !doc.Kind.IsCorrection();
                rows.Add((isPaid ? "bereits bezahlt" : "abzüglich Abschlagsrechnungen", -calc.Prepaid, false));
                rows.Add((doc.Kind == InvoiceKind.Cancellation ? "Verbleibender Betrag" : "Zu zahlen", calc.DuePayable, true));
            }

            var labelX = Left + 72 * Mm;
            EnsureSpace(rows.Count * 5.5 * Mm + 4 * Mm);
            foreach (var (label, value, strong) in rows)
            {
                if (strong)
                {
                    gfx.DrawLine(new XPen(Ink, 0.8), labelX, y - 0.8 * Mm, Right, y - 0.8 * Mm);
                    y += 1 * Mm;
                }

                var font = Font(strong ? 10.5 : 9, strong);
                Text(label, font, strong ? ink : muted, labelX, y);
                if (value is { } amount)
                {
                    TextRight(Money(amount), font, ink, ColAmountRight, y);
                }

                y += 5.5 * Mm;
            }

            y += 4 * Mm;
        }

        private string TaxLabel(TaxBreakdownEntry tax) => tax.VatCategory switch
        {
            VatCategory.Standard or VatCategory.ZeroRated => $"zuzüglich {GermanFormat.Percent(tax.Rate)} USt. auf {Money(tax.TaxableAmount)}",
            VatCategory.ReverseCharge => $"USt. nach § 13b UStG auf {Money(tax.TaxableAmount)}",
            VatCategory.IntraCommunity => $"steuerfreie Lieferung in die EU: {Money(tax.TaxableAmount)}",
            VatCategory.Export => $"steuerfreie Ausfuhr: {Money(tax.TaxableAmount)}",
            VatCategory.OutOfScope => $"nicht steuerbar: {Money(tax.TaxableAmount)}",
            _ when tax.VatCategory.IsMarginScheme() => $"differenzbesteuert (§ 25a UStG): {Money(tax.TaxableAmount)}",
            _ => $"steuerfrei: {Money(tax.TaxableAmount)}",
        };

        /// <summary>Die Schlussrechnung muss Entgelt und Steuer der abgezogenen Abschläge nennen (§ 14 Abs. 5 UStG).</summary>
        private void DrawPrepayments()
        {
            if (doc.Prepayments.Count == 0)
            {
                return;
            }

            var headFont = Font(8, bold: true);
            var font = Font(8.5);
            (string Head, double Right, Func<Prepayment, string> Value)[] columns = doc.StatesPrepaidVat
                ?
                [
                    ("Datum", Left + 95 * Mm, p => GermanFormat.Date(p.IssueDate)),
                    ("Netto", Left + 118 * Mm, p => Money(p.NetAmount)),
                    ("USt.", Left + 140 * Mm, p => Money(p.TaxAmount)),
                    ("Brutto", ColAmountRight, p => Money(p.GrossAmount)),
                ]
                :
                [
                    ("Datum", Left + 95 * Mm, p => GermanFormat.Date(p.IssueDate)),
                    ("Betrag", ColAmountRight, p => Money(p.GrossAmount)),
                ];
            EnsureSpace(16 * Mm);
            gfx.DrawRectangle(new XSolidBrush(HeaderFill), Left, y, Width, 7 * Mm);
            Text("Abgezogene Abschlagsrechnungen", headFont, muted, Left + 1.5 * Mm, y + 2.2 * Mm);
            foreach (var (head, right, _) in columns)
            {
                TextRight(head, headFont, muted, right, y + 2.2 * Mm);
            }

            y += 9 * Mm;
            foreach (var prepayment in doc.Prepayments)
            {
                EnsureSpace(5 * Mm);
                var label = prepayment.CreditTo is null ? prepayment.Number : $"Gutschrift {prepayment.Number}";
                Text(Fit(label, font, 72 * Mm), font, ink, Left + 1.5 * Mm, y);
                foreach (var (_, right, value) in columns)
                {
                    TextRight(value(prepayment), font, ink, right, y);
                }

                y += 4.8 * Mm;
            }

            y += 4 * Mm;
        }

        private void DrawClosingText()
        {
            var font = Font(9);
            foreach (var reason in calc.Taxes.Select(t => t.ExemptionReason).OfType<string>().Distinct())
            {
                Paragraph(reason.EndsWith('.') ? reason : reason + ".", font);
            }

            // Storno und Abschläge stehen schon weiter oben; hier folgen nur die übrigen Pflichthinweise.
            if (doc.Seller is { UsesCashAccounting: true, IsSmallBusiness: false })
            {
                Paragraph(InvoiceTexts.CashAccounting + ".", font);
            }

            if (doc.RetentionNotice)
            {
                Paragraph(InvoiceTexts.Retention, font);
            }

            if (InvoiceTexts.PaymentTerms(doc, calc) is { } terms)
            {
                Paragraph(terms, font);
            }

            foreach (var discount in InvoiceTexts.CashDiscounts(doc, calc))
            {
                var amount = Core.Invoicing.Money.Percent(calc.DuePayable, discount.Percent);
                Paragraph($"{GermanFormat.Percent(discount.Percent)} Skonto bei Zahlung bis zum {GermanFormat.Date(doc.IssueDate.AddDays(discount.Days))}: " +
                          $"{Money(amount)} Abzug, dann sind {Money(calc.DuePayable - amount)} zu zahlen.", font);
            }

            var account = calc.DuePayable > 0m ? BankAccount() : [];
            if (PaymentRequest() is { } request)
            {
                // Aufforderung und Konto gehören zusammen auf eine Seite.
                EnsureSpace(Wrap(request, font, Width).Count() * font.Size * 0.485 * Mm + 2.5 * Mm + account.Count * 4.4 * Mm);
                Paragraph(request, font);
            }

            foreach (var (label, value) in account)
            {
                Text(label, font, muted, Left, y);
                Text(Fit(value, font, Width - 30 * Mm), font, ink, Left + 30 * Mm, y);
                y += 4.4 * Mm;
            }
        }

        private string? PaymentRequest() => doc switch
        {
            _ when doc.Kind.IsCorrection() => null,
            _ when calc.DuePayable < 0m => $"Es bleibt ein Guthaben von {Money(-calc.DuePayable)}. Wir erstatten es oder verrechnen es mit der nächsten Rechnung.",
            _ when doc.PaymentMethod.IsAlreadyPaid() => PaymentReceived(),
            _ when calc.DuePayable == 0m => null,
            { PaymentMethod: PaymentMethod.DirectDebit } =>
                $"Abgebucht wird vom Konto {ShortIban(doc.Buyer.Iban)}. Mandatsreferenz: {doc.Buyer.MandateReference}, Gläubiger-ID: {doc.Seller.CreditorId}.",
            _ when !string.IsNullOrWhiteSpace(doc.Seller.Iban) =>
                $"Bitte überweisen Sie {Money(calc.DuePayable)} unter Angabe der Rechnungsnummer {doc.Number}.",
            _ => null,
        };

        /// <summary>Was der Kunde auf diese Rechnung gezahlt hat. Die Abschläge davor kamen auf anderem Weg.</summary>
        private string? PaymentReceived()
        {
            var amount = calc.GrandTotal - doc.Prepayments.Sum(p => p.GrossAmount);
            var how = doc.PaymentMethod switch
            {
                PaymentMethod.TransferReceived => "überwiesen",
                PaymentMethod.Card => "mit Karte bezahlt",
                _ => "über einen Online-Zahlungsdienst bezahlt",
            };
            var when = doc.PaidOn is { } day ? $"am {GermanFormat.Date(day)} " : "";
            return amount > 0m ? $"Der Betrag von {Money(amount)} wurde {when}{how}. Vielen Dank." : null;
        }

        /// <summary>Die Rechnung geht durch viele Hände: Vom Konto des Kunden reichen Anfang und Ende.</summary>
        private static string ShortIban(string? iban) =>
            Iban.Normalize(iban) is { Length: > 8 } value ? $"{value[..4]} … {value[^4..]}" : iban ?? "";

        private List<(string Label, string Value)> BankAccount()
        {
            (string Label, string? Value)[] rows = InvoiceFields.Payment(doc).CreditorIban is { } iban
                ? [("Kontoinhaber", InvoiceFields.AccountHolder(doc.Seller)), ("IBAN", GermanFormat.Iban(iban)), ("BIC", doc.Seller.Bic), ("Bank", doc.Seller.BankName)]
                : [];
            return rows.Where(r => !string.IsNullOrWhiteSpace(r.Value)).Select(r => (r.Label, r.Value!)).ToList();
        }

        private void DrawFooters()
        {
            var font = Font(7);
            var seller = doc.Seller;
            // Bei nicht steuerbaren Leistungen steht die USt-IdNr. nicht in der E-Rechnung – dann auch nicht hier.
            var vatId = InvoiceFields.VatId(seller.VatId, calc);
            string[][] columns =
            [
                [seller.Name, seller.Street, $"{seller.PostalCode} {seller.City}"],
                [$"Kontakt: {seller.ContactName}", $"Telefon: {seller.Phone}", $"E-Mail: {seller.Email}"],
                [
                    string.IsNullOrWhiteSpace(seller.Iban) ? "" : $"IBAN: {GermanFormat.Iban(seller.Iban)}",
                    vatId is null ? "" : $"USt-IdNr.: {vatId}",
                    string.IsNullOrWhiteSpace(seller.TaxNumber) ? "" : $"Steuernummer: {seller.TaxNumber}",
                ],
            ];
            double[] columnX = [Left, Left + 55 * Mm, Left + 110 * Mm];
            var legal = InvoiceTexts.LegalLine(seller);

            for (var index = 0; index < pages.Count; index++)
            {
                gfx = XGraphics.FromPdfPage(pages[index], XGraphicsPdfPageOptions.Append);
                gfx.DrawLine(new XPen(Rule, 0.5), Left, 272 * Mm, Right, 272 * Mm);
                for (var column = 0; column < columns.Length; column++)
                {
                    var lineY = 274 * Mm;
                    foreach (var line in columns[column].Where(l => !string.IsNullOrWhiteSpace(l)))
                    {
                        Text(Fit(line, font, 54 * Mm), font, muted, columnX[column], lineY);
                        lineY += 3.2 * Mm;
                    }
                }

                var pageLabel = $"Seite {index + 1} von {pages.Count}";
                TextRight(pageLabel, font, muted, Right, 284.4 * Mm);
                if (legal is not null)
                {
                    var legalY = 284.4 * Mm;
                    foreach (var line in Wrap(legal, font, Width - 25 * Mm).Take(3))
                    {
                        Text(line, font, muted, Left, legalY);
                        legalY += 3.2 * Mm;
                    }
                }

                gfx.Dispose();
            }
        }

        private string Money(decimal amount) => GermanFormat.Money(amount, doc.Currency);

        private void Text(string text, XFont font, XBrush brush, double x, double top) =>
            gfx.DrawString(Printable(text), font, brush, x, top, XStringFormats.TopLeft);

        private void TextRight(string text, XFont font, XBrush brush, double right, double top) =>
            Text(text, font, brush, right - Measure(text, font), top);

        private double Measure(string text, XFont font) => gfx.MeasureString(Printable(text), font).Width;

        /// <summary>Unsichtbare Steuer- und Formatzeichen aus kopierten Texten hätten keine Entsprechung in der Schrift.</summary>
        private static string Printable(string text)
        {
            if (!text.Any(IsInvisible))
            {
                return text;
            }

            var builder = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                if (c == '\t')
                {
                    builder.Append(' ');
                }
                else if (!IsInvisible(c))
                {
                    builder.Append(c);
                }
            }

            return builder.ToString();

            static bool IsInvisible(char c) =>
                char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
        }

        private string Fit(string text, XFont font, double maxWidth)
        {
            if (Measure(text, font) <= maxWidth)
            {
                return text;
            }

            var shortened = text;
            while (shortened.Length > 1 && Measure(shortened + "…", font) > maxWidth)
            {
                shortened = Cut(shortened, shortened.Length - 1);
            }

            return shortened.TrimEnd() + "…";
        }

        private IEnumerable<string> Wrap(string text, XFont font, double maxWidth)
        {
            foreach (var paragraph in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n', '\r'))
            {
                var line = "";
                foreach (var rawWord in paragraph.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
                {
                    var word = rawWord;
                    var candidate = line.Length == 0 ? word : line + " " + word;
                    if (Measure(candidate, font) <= maxWidth)
                    {
                        line = candidate;
                        continue;
                    }

                    if (line.Length > 0)
                    {
                        yield return line;
                    }

                    // Überlange Wörter (z. B. Artikel- oder Bestellnummern) hart umbrechen, wenn möglich nach einem Bindestrich.
                    while (word.Length > 1 && Measure(word, font) > maxWidth)
                    {
                        var cut = LongestFit(word, font, maxWidth);
                        var hyphen = word.LastIndexOf('-', cut - 1);
                        var head = hyphen > 0 ? word[..(hyphen + 1)] : Cut(word, cut);
                        yield return head;
                        word = word[head.Length..];
                    }

                    line = word;
                }

                yield return line;
            }
        }

        /// <summary>So viele Zeichen passen in die Breite, mindestens eines. Gesucht wird durch Halbieren – Wörter können sehr lang sein.</summary>
        private int LongestFit(string word, XFont font, double maxWidth)
        {
            var fits = 1;
            var tooLong = word.Length;
            while (tooLong - fits > 1)
            {
                var middle = (fits + tooLong) / 2;
                if (Measure(word[..middle], font) <= maxWidth)
                {
                    fits = middle;
                }
                else
                {
                    tooLong = middle;
                }
            }

            return fits;
        }

        /// <summary>Schneidet, ohne ein Zeichen aus zwei Hälften (Emoji) zu zerteilen.</summary>
        private static string Cut(string text, int length)
        {
            var end = length > 1 && char.IsHighSurrogate(text[length - 1]) ? length - 1 : length;
            return text[..end];
        }

        private static string Join(string separator, params string?[] parts) =>
            string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
    }
}
