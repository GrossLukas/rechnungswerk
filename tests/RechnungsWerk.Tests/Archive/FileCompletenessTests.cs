using System.Buffers.Binary;
using RechnungsWerk.Core.Archive;

namespace RechnungsWerk.Tests.Archive;

/// <summary>
/// Abgebrochene Übertragungen dürfen nicht ins Archiv: Dort ließe sich der Torso nicht mehr löschen. Geprüft wird das
/// Ende der Datei, wie es das jeweilige Format vorschreibt.
/// </summary>
public sealed class FileCompletenessTests
{
    [Fact]
    public void A_pdf_is_complete_when_its_end_marker_is_there()
    {
        var pdf = ArchiveSamples.PlainPdf();

        Assert.True(FileCompleteness.LooksComplete(pdf));
        Assert.False(FileCompleteness.LooksComplete(pdf[..(pdf.Length / 2)]));
        Assert.False(FileCompleteness.LooksComplete(pdf[..^300]));
        // Füllzeichen hinter der Endmarke schreiben manche Programme – das ist kein abgeschnittenes Ende.
        Assert.True(FileCompleteness.LooksComplete([.. pdf, .. new byte[64]]));
    }

    [Fact]
    public void A_jpeg_is_followed_to_its_end_marker_and_a_preview_inside_does_not_count()
    {
        // Das Vorschaubild steckt in einem Abschnitt mit Längenangabe und bringt seine eigene Endmarke mit.
        byte[] preview = [0xFF, 0xD8, 0xFF, 0xDB, 0x00, 0x04, 0x01, 0x02, 0xFF, 0xD9];
        byte[] start =
        [
            0xFF, 0xD8,
            0xFF, 0xE1, 0x00, (byte)(2 + preview.Length), .. preview,
            0xFF, 0xDB, 0x00, 0x04, 0x10, 0x11,
            0xFF, 0xDA, 0x00, 0x04, 0x01, 0x00,
        ];
        // Bilddaten: ein maskiertes FF und eine Neustartmarke gehören dazu und beenden nichts.
        byte[] data = [0x12, 0x34, 0xFF, 0x00, 0x56, 0xFF, 0xD0, 0x78, 0x9A];
        byte[] whole = [.. start, .. data, 0xFF, 0xD9];

        Assert.True(FileCompleteness.LooksComplete(whole));
        Assert.True(FileCompleteness.LooksComplete([.. whole, 0x00, 0x00]));
        Assert.False(FileCompleteness.LooksComplete([.. start, .. data]));
        // Gleich hinter dem Vorschaubild abgeschnitten – dessen Endmarke ist schon da, die des Bildes nicht.
        Assert.False(FileCompleteness.LooksComplete(whole[..16]));
        Assert.False(FileCompleteness.LooksComplete(whole[..5]));
    }

    [Fact]
    public void A_png_needs_its_last_block()
    {
        static byte[] Block(string type, int length) =>
        [
            (byte)(length >> 24), (byte)(length >> 16), (byte)(length >> 8), (byte)length,
            .. System.Text.Encoding.ASCII.GetBytes(type), .. new byte[length], 0xDE, 0xAD, 0xBE, 0xEF,
        ];
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        byte[] whole = [.. signature, .. Block("IHDR", 13), .. Block("IDAT", 200), .. Block("IEND", 0)];

        Assert.True(FileCompleteness.LooksComplete(whole));
        Assert.False(FileCompleteness.LooksComplete(whole[..^12]));
        Assert.False(FileCompleteness.LooksComplete(whole[..100]));
        Assert.False(FileCompleteness.LooksComplete(signature));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_tiff_must_hold_everything_its_directory_points_to(bool littleEndian)
    {
        var whole = Tiff(littleEndian, stripLength: 400);

        Assert.True(FileCompleteness.LooksComplete(whole));
        // Die Bilddaten enden vor der Stelle, die das Verzeichnis nennt.
        Assert.False(FileCompleteness.LooksComplete(whole[..^50]));
        // Nur der Kopf ist angekommen: Das Verzeichnis liegt hinter dem Dateiende.
        Assert.False(FileCompleteness.LooksComplete(whole[..8]));
        // Vorab auf volle Größe angelegt und noch nicht gefüllt: Das Verzeichnis ist leer.
        byte[] hollow = [.. whole[..8], .. new byte[whole.Length - 8]];
        Assert.False(FileCompleteness.LooksComplete(hollow));
    }

    [Fact]
    public void A_tiff_whose_directories_point_at_each_other_does_not_keep_the_check_busy()
    {
        // Das Verzeichnis nennt sich selbst als nächstes: Ohne Merken der schon besuchten liefe die Prüfung im Kreis.
        var file = Tiff(littleEndian: true, stripLength: 40);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8 + 2 + (3 * 12)), 8);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        Assert.True(FileCompleteness.LooksComplete(file));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Other_formats_are_left_to_their_own_checks()
    {
        // XML ohne schließendes Element ist nicht wohlgeformt und wird beim Lesen ohnehin abgelehnt.
        Assert.True(FileCompleteness.LooksComplete("<Invoice><ID>1</ID>"u8.ToArray()));
        Assert.True(FileCompleteness.LooksComplete([]));
    }

    /// <summary>Kleinstes TIFF: Kopf, ein Verzeichnis mit Breite, Streifenort und Streifenlänge, dahinter der Streifen.</summary>
    private static byte[] Tiff(bool littleEndian, int stripLength)
    {
        const int directory = 8;
        const int entries = 3;
        const int strip = directory + 2 + (entries * 12) + 4;
        var file = new byte[strip + stripLength];
        void U16(int at, ushort value)
        {
            if (littleEndian)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(at), value);
            }
        }

        void U32(int at, uint value)
        {
            if (littleEndian)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), value);
            }
            else
            {
                BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(at), value);
            }
        }

        void Entry(int index, ushort tag, uint value)
        {
            var at = directory + 2 + (index * 12);
            U16(at, tag);
            U16(at + 2, 4);
            U32(at + 4, 1);
            U32(at + 8, value);
        }

        file[0] = file[1] = littleEndian ? (byte)0x49 : (byte)0x4D;
        U16(2, 42);
        U32(4, directory);
        U16(directory, entries);
        Entry(0, 256, 100);
        Entry(1, 273, strip);
        Entry(2, 279, (uint)stripLength);
        Array.Fill(file, (byte)0x7F, strip, stripLength);
        return file;
    }
}
