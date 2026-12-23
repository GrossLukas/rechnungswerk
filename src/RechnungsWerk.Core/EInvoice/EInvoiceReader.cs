using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RechnungsWerk.Core.EInvoice;

/// <summary>Ergebnis des Einlesens: das reine Rechnungs-XML und die lesbare Ansicht.</summary>
public sealed record EInvoiceReadResult(byte[] Xml, InvoiceView View);

/// <summary>
/// Liest XRechnung (UBL oder CII) und ZUGFeRD/Factur-X (PDF mit eingebettetem XML). Alles passiert im Speicher.
/// Gelesen wird direkt nach der Norm und nicht streng nach Profil: Eine Rechnung mit unbekannter Formatkennung oder kleinen
/// Fehlern soll man trotzdem ansehen können – ob sie gültig ist, sagt die Prüfung.
/// </summary>
public sealed partial class EInvoiceReader
{
    public const int MaxFileBytes = 10 * 1024 * 1024;

    private static readonly XNamespace UblInvoice = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
    private static readonly XNamespace UblCreditNote = "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2";
    private static readonly XNamespace Cii = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
    private static readonly XNamespace Zugferd1 = "urn:ferd:CrossIndustryDocument:invoice:1p0";

    /// <summary>Gibt nur das Rechnungs-XML zurück (für die Prüfung durch den Validator); weitere Anhänge bleiben gepackt.</summary>
    public byte[] ExtractXml(byte[] content) => ExtractXml(content, MaxFileBytes);

    /// <param name="content">Die Datei.</param>
    /// <param name="maxBytes">Obergrenze für angemeldete Wege wie das Archiv, die größere Dateien annehmen als die offenen Seiten.</param>
    public byte[] ExtractXml(byte[] content, int maxBytes) => Prepare(content, listAttachments: false, maxBytes).Xml;

    public EInvoiceReadResult Read(byte[] content) => Read(content, MaxFileBytes);

    /// <param name="content">Die Datei.</param>
    /// <param name="maxBytes">Obergrenze für angemeldete Wege wie das Archiv, die größere Dateien annehmen als die offenen Seiten.</param>
    public EInvoiceReadResult Read(byte[] content, int maxBytes)
    {
        var invoice = Prepare(content, listAttachments: true, maxBytes);
        var embedded = invoice.OtherFiles
            .Select((f, index) => new AttachmentView(index, null, f.Description, f.Name, f.MimeType, f.Size, null, EmbeddedInPdf: true))
            .ToList();
        var source = invoice.Source with { EmbeddedFiles = embedded };
        return new EInvoiceReadResult(invoice.Xml, source.Syntax == "UBL" ? UblInvoiceMapper.Map(invoice.Root, source) : CiiInvoiceMapper.Map(invoice.Root, source));
    }

    /// <summary>Holt den Inhalt eines Anhangs, den die Ansicht nennt (<see cref="AttachmentView.Index"/>).</summary>
    /// <exception cref="EInvoiceReadException">wenn es den Anhang nicht gibt, er beschädigt ist oder seine Dateiart nicht herausgegeben wird.</exception>
    public AttachmentContent ReadAttachment(byte[] content, int index, int maxBytes)
    {
        const string missing = "Diesen Anhang gibt es in der Datei nicht.";
        var invoice = Prepare(content, listAttachments: false, maxBytes);
        var binaryObjects = InvoiceMapping.BinaryObjects(invoice.Root);
        string? name;
        string? mimeType;
        byte[] bytes;
        if (index >= 0 && index < binaryObjects.Count)
        {
            var binary = binaryObjects[index];
            name = XmlValues.Attribute(binary, "filename") ?? InvoiceMapping.DocumentId(binary);
            mimeType = XmlValues.Attribute(binary, "mimeCode");
            try
            {
                bytes = Convert.FromBase64String(binary.Value);
            }
            catch (FormatException ex)
            {
                throw new EInvoiceReadException("Der Anhang ist beschädigt und lässt sich nicht öffnen.", ex);
            }
        }
        else if (index >= binaryObjects.Count && invoice.Source.FromPdf)
        {
            var position = index - binaryObjects.Count;
            var files = PdfXmlExtractor.Extract(content, measureOtherFiles: true, contentOf: position).OtherFiles;
            if (position >= files.Count)
            {
                throw new EInvoiceReadException(missing);
            }

            (name, mimeType, bytes) = (files[position].Name, files[position].MimeType, files[position].Content ?? []);
        }
        else
        {
            throw new EInvoiceReadException(missing);
        }

        return AttachmentFiles.Describe(name, mimeType) is { } file
            ? new AttachmentContent(file.FileName, file.ContentType, bytes)
            : throw new EInvoiceReadException("Diese Dateiart ist in E-Rechnungen nicht vorgesehen und wird aus Sicherheitsgründen nicht herausgegeben.");
    }

    private sealed record PreparedInvoice(byte[] Xml, XElement Root, InvoiceSource Source, IReadOnlyList<PdfXmlExtractor.EmbeddedFile> OtherFiles);

    private static PreparedInvoice Prepare(byte[] content, bool listAttachments, int maxBytes)
    {
        if (content.Length == 0)
        {
            throw new EInvoiceReadException("Die Datei ist leer.");
        }

        if (content.Length > maxBytes)
        {
            throw new EInvoiceReadException($"Die Datei ist größer als {maxBytes / (1024 * 1024)} MB. So große E-Rechnungen werden nicht verarbeitet.");
        }

        var fromPdf = PdfXmlExtractor.IsPdf(content);
        var xml = content;
        IReadOnlyList<PdfXmlExtractor.EmbeddedFile> otherFiles = [];
        if (fromPdf)
        {
            (xml, otherFiles) = PdfXmlExtractor.Extract(content, measureOtherFiles: listAttachments);
        }

        var root = SecureXml.Load(xml).Root ?? throw new EInvoiceReadException("Die Datei enthält kein XML-Wurzelelement.");
        return new PreparedInvoice(xml, root, DetectSource(root, fromPdf), otherFiles);
    }

    private static InvoiceSource DetectSource(XElement root, bool fromPdf)
    {
        if (root.Name == UblInvoice + "Invoice" || root.Name == UblCreditNote + "CreditNote")
        {
            var spec = root.At("CustomizationID")?.Value.Trim();
            var type = (root.At("InvoiceTypeCode") ?? root.At("CreditNoteTypeCode"))?.Value.Trim();
            return Source("UBL", $"{ProfileName(spec)} (UBL)", spec, root.Name.LocalName == "CreditNote" ? type ?? "381" : type);
        }

        if (root.Name == Cii + "CrossIndustryInvoice")
        {
            var spec = root.At("ExchangedDocumentContext", "GuidelineSpecifiedDocumentContextParameter", "ID")?.Value.Trim();
            return Source("CII", $"{ProfileName(spec)} (CII)", spec, root.At("ExchangedDocument", "TypeCode")?.Value.Trim());
        }

        if (root.Name == Zugferd1 + "CrossIndustryDocument")
        {
            CiiInvoiceMapper.RenameZugferd1(root);
            return Source("CII", "ZUGFeRD 1.0", root.At("ExchangedDocumentContext", "GuidelineSpecifiedDocumentContextParameter", "ID")?.Value.Trim(),
                root.At("ExchangedDocument", "TypeCode")?.Value.Trim());
        }

        throw new EInvoiceReadException(
            "Unbekanntes Format. Erwartet wird eine XRechnung (UBL oder CII) als XML-Datei oder ein ZUGFeRD-/Factur-X-PDF. " +
            $"Gefunden wurde ein XML-Dokument mit dem Wurzelelement „{root.Name.LocalName}“.");

        InvoiceSource Source(string syntax, string label, string? specificationId, string? typeCode) =>
            new(fromPdf ? $"{label} im PDF" : label, syntax, specificationId, string.IsNullOrEmpty(typeCode) ? null : typeCode, fromPdf, []);
    }

    private static readonly (string Suffix, string Name)[] FacturXProfiles =
        [(":extended", "Extended"), (":basicwl", "Basic WL"), (":basic", "Basic"), (":minimum", "Minimum")];

    private static string ProfileName(string? specificationId)
    {
        var spec = specificationId ?? "";
        if (spec.Contains("xrechnung", StringComparison.OrdinalIgnoreCase))
        {
            var version = XRechnungVersion().Match(spec);
            var name = version.Success ? $"XRechnung {version.Groups[1].Value.Replace('_', '.')}" : "XRechnung";
            return spec.Contains("extension", StringComparison.OrdinalIgnoreCase) ? name + " Extension" : name;
        }

        // Factur-X und ZUGFeRD ab 2.1 schreiben „urn:factur-x.eu:1p0:…“, ZUGFeRD 2.0 „urn:zugferd.de:2p0:…“.
        foreach (var (suffix, name) in FacturXProfiles)
        {
            if (spec.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return $"ZUGFeRD/Factur-X {name}";
            }
        }

        if (spec.Contains("peppol", StringComparison.OrdinalIgnoreCase))
        {
            return "Peppol BIS Billing";
        }

        return spec.StartsWith("urn:cen.eu:en16931:2017", StringComparison.OrdinalIgnoreCase) ? "EN 16931" : "E-Rechnung";
    }

    [GeneratedRegex(@"xrechnung_(\d+(?:[._]\d+)*)", RegexOptions.IgnoreCase)]
    private static partial Regex XRechnungVersion();
}
