using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using PdfSharp.Pdf;
using RechnungsWerk.Core.Invoicing;

namespace RechnungsWerk.Core.Pdf;

/// <summary>
/// Macht aus dem sichtbaren Rechnungs-PDF ein ZUGFeRD-PDF: PDF/A-3 (ISO 19005-3) mit eingebettetem Rechnungs-XML.
/// Ausgewiesen ist die Stufe U: Aussehen und Text sind auf Dauer festgelegt. Die Stufe A verspräche dazu eine
/// Gliederung für Vorleseprogramme, die das PDF nicht hat.
/// </summary>
internal static class ZugferdContainer
{
    private const string InvoiceFileName = "factur-x.xml";

    private static readonly XNamespace Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private static readonly XNamespace PdfaId = "http://www.aiim.org/pdfa/ns/id/";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Xmp = "http://ns.adobe.com/xap/1.0/";
    private static readonly XNamespace PdfaExtension = "http://www.aiim.org/pdfa/ns/extension/";
    private static readonly XNamespace PdfaSchema = "http://www.aiim.org/pdfa/ns/schema#";
    private static readonly XNamespace PdfaProperty = "http://www.aiim.org/pdfa/ns/property#";
    private static readonly XNamespace FacturX = "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#";

    public static void Apply(PdfDocument pdf, byte[] invoiceXml, IReadOnlyList<InvoiceAttachment> attachments)
    {
        // PDF/A-3 beruht auf PDF 1.7. Die Metadaten entstehen hier – PDFsharp ersetzte sie sonst durch eigene.
        pdf.Version = 17;
        pdf.Language = "de-DE";
        pdf.Options.ManualXmpGeneration = true;
        var created = pdf.Info.CreationDate;

        var files = new List<(string Name, PdfDictionary Specification)>
        {
            (InvoiceFileName, EmbedFile(pdf, InvoiceFileName, "text/xml", "Rechnungsdaten nach EN 16931 (Factur-X/ZUGFeRD)", "/Alternative", invoiceXml, created)),
        };
        files.AddRange(attachments.Select(a =>
            (a.FileName, EmbedFile(pdf, a.FileName, a.MimeType, a.Description ?? a.FileName, "/Supplement", a.Content, created))));

        var catalog = pdf.Internals.Catalog.Elements;
        catalog["/AF"] = new PdfArray(pdf, files.Select(f => (PdfItem)f.Specification.Reference!).ToArray());

        // Der Namensbaum muss nach Namen sortiert sein, sonst finden Programme die Dateien nicht.
        var names = new PdfArray(pdf);
        foreach (var (name, specification) in files.OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            names.Elements.Add(new PdfString(name, PdfStringEncoding.Unicode));
            names.Elements.Add(specification.Reference!);
        }

        var embeddedFiles = new PdfDictionary(pdf);
        embeddedFiles.Elements["/Names"] = names;
        var nameTree = new PdfDictionary(pdf);
        nameTree.Elements["/EmbeddedFiles"] = embeddedFiles;
        catalog["/Names"] = nameTree;

        catalog["/OutputIntents"] = new PdfArray(pdf, OutputIntent(pdf).Reference!);
        catalog["/Metadata"] = Metadata(pdf, created).Reference;
    }

    private static PdfDictionary EmbedFile(PdfDocument pdf, string name, string mimeType, string description, string relationship, byte[] content,
        DateTime modified)
    {
        var parameters = new PdfDictionary(pdf);
        parameters.Elements.SetInteger("/Size", content.Length);
        parameters.Elements.SetDateTime("/ModDate", modified);
        // PDF verlangt hier MD5. Es dient nur dazu, Übertragungsfehler zu erkennen.
        parameters.Elements["/CheckSum"] = new PdfLiteral($"<{Convert.ToHexString(MD5.HashData(content))}>");

        var file = new PdfDictionary(pdf);
        file.Elements.SetName("/Type", "/EmbeddedFile");
        file.Elements.SetName("/Subtype", "/" + mimeType);
        file.Elements["/Params"] = parameters;
        file.CreateStream(content);
        file.Stream!.Zip();
        pdf.Internals.AddObject(file);

        var embedded = new PdfDictionary(pdf);
        embedded.Elements["/F"] = file.Reference;
        embedded.Elements["/UF"] = file.Reference;

        var specification = new PdfDictionary(pdf);
        specification.Elements.SetName("/Type", "/Filespec");
        specification.Elements["/F"] = new PdfString(name, PdfStringEncoding.Unicode);
        specification.Elements["/UF"] = new PdfString(name, PdfStringEncoding.Unicode);
        specification.Elements["/Desc"] = new PdfString(description, PdfStringEncoding.Unicode);
        specification.Elements.SetName("/AFRelationship", relationship);
        specification.Elements["/EF"] = embedded;
        pdf.Internals.AddObject(specification);
        return specification;
    }

    private static PdfDictionary OutputIntent(PdfDocument pdf)
    {
        var profile = new PdfDictionary(pdf);
        profile.Elements.SetInteger("/N", 3);
        profile.CreateStream(SrgbProfile.Bytes);
        profile.Stream!.Zip();
        pdf.Internals.AddObject(profile);

        var intent = new PdfDictionary(pdf);
        intent.Elements.SetName("/Type", "/OutputIntent");
        intent.Elements.SetName("/S", "/GTS_PDFA1");
        intent.Elements.SetString("/OutputConditionIdentifier", "sRGB IEC61966-2.1");
        intent.Elements["/DestOutputProfile"] = profile.Reference;
        pdf.Internals.AddObject(intent);
        return intent;
    }

    private static PdfDictionary Metadata(PdfDocument pdf, DateTime created)
    {
        var info = pdf.Info;
        var date = created.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        XNamespace meta = "adobe:ns:meta/";
        var packet = new XElement(meta + "xmpmeta", new XAttribute(XNamespace.Xmlns + "x", meta),
            new XElement(Rdf + "RDF", new XAttribute(XNamespace.Xmlns + "rdf", Rdf),
                Description("pdfaid", PdfaId, new XElement(PdfaId + "part", 3), new XElement(PdfaId + "conformance", "U")),
                Description("dc", Dc,
                    new XElement(Dc + "title", LanguageAlternative(info.Title)),
                    new XElement(Dc + "creator", new XElement(Rdf + "Seq", new XElement(Rdf + "li", info.Author))),
                    new XElement(Dc + "description", LanguageAlternative(info.Subject))),
                Description("xmp", Xmp,
                    new XElement(Xmp + "CreatorTool", info.Creator),
                    new XElement(Xmp + "CreateDate", date),
                    new XElement(Xmp + "ModifyDate", date)),
                FacturXSchema(),
                Description("fx", FacturX,
                    new XElement(FacturX + "DocumentType", "INVOICE"),
                    new XElement(FacturX + "DocumentFileName", InvoiceFileName),
                    new XElement(FacturX + "Version", "1.0"),
                    new XElement(FacturX + "ConformanceLevel", "EN 16931"))));

        var metadata = new PdfDictionary(pdf);
        metadata.Elements.SetName("/Type", "/Metadata");
        metadata.Elements.SetName("/Subtype", "/XML");
        metadata.CreateStream(Encoding.UTF8.GetBytes($"<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n{packet}\n<?xpacket end=\"w\"?>"));
        pdf.Internals.AddObject(metadata);
        return metadata;
    }

    /// <summary>PDF/A lässt eigene Metadaten nur zu, wenn ihre Bedeutung in der Datei beschrieben ist.</summary>
    private static XElement FacturXSchema()
    {
        (string Name, string Description)[] properties =
        [
            ("DocumentFileName", "The name of the embedded XML document"),
            ("DocumentType", "The type of the hybrid document in capital letters, e.g. INVOICE or ORDER"),
            ("Version", "The actual version of the standard applying to the embedded XML document"),
            ("ConformanceLevel", "The conformance level of the embedded XML document"),
        ];
        var resource = new XAttribute(Rdf + "parseType", "Resource");
        return new XElement(Rdf + "Description", new XAttribute(Rdf + "about", ""),
            new XAttribute(XNamespace.Xmlns + "pdfaExtension", PdfaExtension),
            new XAttribute(XNamespace.Xmlns + "pdfaSchema", PdfaSchema),
            new XAttribute(XNamespace.Xmlns + "pdfaProperty", PdfaProperty),
            new XElement(PdfaExtension + "schemas", new XElement(Rdf + "Bag", new XElement(Rdf + "li", resource,
                new XElement(PdfaSchema + "schema", "Factur-X PDFA Extension Schema"),
                new XElement(PdfaSchema + "namespaceURI", FacturX.NamespaceName),
                new XElement(PdfaSchema + "prefix", "fx"),
                new XElement(PdfaSchema + "property", new XElement(Rdf + "Seq", properties.Select(p => new XElement(Rdf + "li", resource,
                    new XElement(PdfaProperty + "name", p.Name),
                    new XElement(PdfaProperty + "valueType", "Text"),
                    new XElement(PdfaProperty + "category", "external"),
                    new XElement(PdfaProperty + "description", p.Description)))))))));
    }

    private static XElement Description(string prefix, XNamespace name, params XElement[] content) => new(Rdf + "Description",
        new XAttribute(Rdf + "about", ""), new XAttribute(XNamespace.Xmlns + prefix, name), content);

    private static XElement LanguageAlternative(string text) =>
        new(Rdf + "Alt", new XElement(Rdf + "li", new XAttribute(XNamespace.Xml + "lang", "x-default"), text));
}
