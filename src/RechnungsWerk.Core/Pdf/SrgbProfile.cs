using System.Buffers.Binary;
using System.Text;

namespace RechnungsWerk.Core.Pdf;

/// <summary>
/// ICC-Farbprofil (Version 2.1) für sRGB nach IEC 61966-2-1. PDF/A verlangt eines, damit die Farben überall gleich
/// aussehen. Es entsteht aus den Zahlen der Norm statt aus einer fertigen Datei, denn an den verbreiteten Profilen hängen
/// fremde Rechte.
/// </summary>
internal static class SrgbProfile
{
    private const int HeaderSize = 128;
    private const int CurvePoints = 1024;

    private static readonly Lazy<byte[]> Profile = new(Create);

    public static byte[] Bytes => Profile.Value;

    private static byte[] Create()
    {
        // Grundfarben und Weißpunkt, umgerechnet auf die Lichtart D50, in der ICC-Profile rechnen.
        var curve = ToneCurve();
        (string Signature, byte[] Data)[] tags =
        [
            ("desc", Description("sRGB IEC61966-2.1")),
            ("cprt", Text("No copyright, use freely")),
            ("wtpt", Xyz(0.9642, 1.0, 0.8249)),
            ("rXYZ", Xyz(0.43607, 0.22249, 0.01392)),
            ("gXYZ", Xyz(0.38515, 0.71687, 0.09708)),
            ("bXYZ", Xyz(0.14307, 0.06061, 0.71410)),
            ("rTRC", curve),
            ("gTRC", curve),
            ("bTRC", curve),
        ];

        // Alle drei Farben haben dieselbe Kurve; sie steht nur einmal in der Datei.
        var offsets = new Dictionary<byte[], int>(ReferenceEqualityComparer.Instance);
        var body = new MemoryStream();
        var bodyStart = HeaderSize + 4 + tags.Length * 12;
        foreach (var (_, data) in tags)
        {
            if (!offsets.TryAdd(data, bodyStart + (int)body.Length))
            {
                continue;
            }

            body.Write(data);
            body.Write(new byte[(4 - data.Length % 4) % 4]);
        }

        var profile = new byte[bodyStart + body.Length];
        WriteHeader(profile);
        BinaryPrimitives.WriteInt32BigEndian(profile.AsSpan(HeaderSize), tags.Length);
        for (var i = 0; i < tags.Length; i++)
        {
            var entry = profile.AsSpan(HeaderSize + 4 + i * 12);
            Encoding.ASCII.GetBytes(tags[i].Signature, entry);
            BinaryPrimitives.WriteInt32BigEndian(entry[4..], offsets[tags[i].Data]);
            BinaryPrimitives.WriteInt32BigEndian(entry[8..], tags[i].Data.Length);
        }

        body.ToArray().CopyTo(profile, bodyStart);
        return profile;
    }

    private static void WriteHeader(Span<byte> profile)
    {
        BinaryPrimitives.WriteInt32BigEndian(profile, profile.Length);
        BinaryPrimitives.WriteInt32BigEndian(profile[8..], 0x02100000);
        Encoding.ASCII.GetBytes("mntrRGB XYZ ", profile[12..]);
        ReadOnlySpan<short> created = [2026, 1, 1, 0, 0, 0];
        for (var i = 0; i < created.Length; i++)
        {
            BinaryPrimitives.WriteInt16BigEndian(profile[(24 + i * 2)..], created[i]);
        }

        Encoding.ASCII.GetBytes("acsp", profile[36..]);
        WriteFixed(profile[68..], 0.9642);
        WriteFixed(profile[72..], 1.0);
        WriteFixed(profile[76..], 0.8249);
    }

    private static byte[] ToneCurve()
    {
        var data = new byte[12 + CurvePoints * 2];
        Encoding.ASCII.GetBytes("curv", data);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8), CurvePoints);
        for (var i = 0; i < CurvePoints; i++)
        {
            var value = (double)i / (CurvePoints - 1);
            var linear = value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12 + i * 2), (ushort)Math.Round(linear * ushort.MaxValue));
        }

        return data;
    }

    private static byte[] Xyz(double x, double y, double z)
    {
        var data = new byte[20];
        Encoding.ASCII.GetBytes("XYZ ", data);
        WriteFixed(data.AsSpan(8), x);
        WriteFixed(data.AsSpan(12), y);
        WriteFixed(data.AsSpan(16), z);
        return data;
    }

    private static byte[] Text(string text) => [.. "text\0\0\0\0"u8, .. Encoding.ASCII.GetBytes(text), 0];

    /// <summary>Bezeichnung in der alten Form mit je einem leeren Feld für Unicode und Macintosh (4 + 4 und 2 + 1 + 67 Byte).</summary>
    private static byte[] Description(string text)
    {
        var data = new byte[12 + text.Length + 1 + 78];
        Encoding.ASCII.GetBytes("desc", data);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8), text.Length + 1);
        Encoding.ASCII.GetBytes(text, data.AsSpan(12));
        return data;
    }

    /// <summary>Festkommazahl mit 16 Stellen vor und nach dem Komma.</summary>
    private static void WriteFixed(Span<byte> target, double value) =>
        BinaryPrimitives.WriteInt32BigEndian(target, (int)Math.Round(value * 65536));
}
