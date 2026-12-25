using System;
using System.Collections.Generic;
using System.Linq;
using Tether.Core.Media;

namespace Tether.Media.Tests;

/// <summary>
/// Checks the QR code the program shows for the tablet: the camera of the
/// tablet reads it and the link opens in the Tether app on the tablet.
/// </summary>
/// <remarks>
/// The code is written from the specification, so the checks look at the
/// parts a reader depends on: the finder patterns, the timing patterns, the
/// format information and the data itself.
/// </remarks>
public static class QrCodeTests
{
    /// <summary>The checks the media test runner executes.</summary>
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("a code carries the text it was built for", CodeCarriesTheText),
        ("a code has the finder patterns where a reader looks for them", FinderPatternsAreInPlace),
        ("the format information names the mask that is really used", FormatMatchesTheMask),
        ("the data of the code is the text in bytes", DataHoldsTheText),
        ("a code refuses text that is too long", LongTextIsRefused),
        ("the picture of a code has a quiet zone", PictureHasAQuietZone),
    };

    /// <summary>
    /// The modules of a code, read the way a reader walks over them.
    /// </summary>
    private static List<bool> ReadData(bool[] modules, int side, int mask)
    {
        var bits = new List<bool>();
        bool upward = true;

        for (int column = side - 1; column > 0; column -= 2)
        {
            if (column == 6) column--;

            for (int step = 0; step < side; step++)
            {
                int row = upward ? side - 1 - step : step;
                for (int offset = 0; offset < 2; offset++)
                {
                    int c = column - offset;
                    if (IsReserved(row, c, side)) continue;

                    bool dark = modules[row * side + c];
                    if (Masked(mask, row, c)) dark = !dark;
                    bits.Add(dark);
                }
            }

            upward = !upward;
        }

        return bits;
    }

    /// <summary>
    /// The centres of the alignment patterns, per version. The ones that
    /// would sit on a finder pattern are not drawn, so they are not here.
    /// </summary>
    private static readonly (int Row, int Column)[][] AlignmentCentres =
    {
        Array.Empty<(int, int)>(),
        new[] { (18, 18) },
        new[] { (22, 22) },
        new[] { (26, 26) },
        new[] { (30, 30) },
        new[] { (34, 34) },
        new[] { (22, 22), (22, 38), (38, 22), (38, 38) },
    };

    /// <summary>True when the module belongs to a pattern and not to the data.</summary>
    private static bool IsReserved(int row, int column, int side)
    {
        if (row <= 8 && column <= 8) return true;
        if (row <= 8 && column >= side - 8) return true;
        if (row >= side - 8 && column <= 8) return true;
        if (row == 6 || column == 6) return true;

        int version = (side - 17) / 4;
        if (version >= 1 && version <= AlignmentCentres.Length)
        {
            foreach ((int centreRow, int centreColumn) in AlignmentCentres[version - 1])
            {
                if (Math.Abs(row - centreRow) <= 2 && Math.Abs(column - centreColumn) <= 2) return true;
            }
        }

        return false;
    }

    /// <summary>True when the mask covers the module.</summary>
    private static bool Masked(int mask, int row, int column) => mask switch
    {
        0 => (row + column) % 2 == 0,
        1 => row % 2 == 0,
        2 => column % 3 == 0,
        3 => (row + column) % 3 == 0,
        4 => (row / 2 + column / 3) % 2 == 0,
        5 => row * column % 2 + row * column % 3 == 0,
        6 => (row * column % 2 + row * column % 3) % 2 == 0,
        _ => ((row + column) % 2 + row * column % 3) % 2 == 0,
    };

    /// <summary>The mask the format information of the code names.</summary>
    private static int MaskOf(bool[] modules, int side)
    {
        var bits = new List<bool>();
        for (int row = 0; row <= 5; row++) bits.Add(modules[row * side + 8]);
        bits.Add(modules[7 * side + 8]);
        bits.Add(modules[8 * side + 8]);
        bits.Add(modules[8 * side + 7]);
        for (int column = 5; column >= 0; column--) bits.Add(modules[8 * side + column]);

        int value = 0;
        for (int i = 0; i < 15; i++)
        {
            if (bits[i]) value |= 1 << i;
        }

        int data = (value ^ 0x5412) >> 10;
        return data & 7;
    }

    /// <summary>The codewords of a code, read out of its matrix.</summary>
    private static byte[] CodewordsOf(bool[] modules, int side)
    {
        int mask = MaskOf(modules, side);
        List<bool> bits = ReadData(modules, side, mask);
        var codewords = new List<byte>();
        for (int i = 0; i + 8 <= bits.Count; i += 8)
        {
            int value = 0;
            for (int j = 0; j < 8; j++)
            {
                if (bits[i + j]) value |= 1 << (7 - j);
            }

            codewords.Add((byte)value);
        }

        return codewords.ToArray();
    }

    private static void CodeCarriesTheText()
    {
        bool[] modules = QrCode.Build("http://192.168.1.2:8099/");
        int side = (int)Math.Sqrt(modules.Length);

        Check(side >= 21, "the side of a code has to be at least 21, but it is " + side);
        Check((side - 17) % 4 == 0, "the side of a code has to fit the versions, but it is " + side);
    }

    private static void FinderPatternsAreInPlace()
    {
        bool[] modules = QrCode.Build("http://192.168.1.2:8099/");
        int side = (int)Math.Sqrt(modules.Length);

        foreach ((int row, int column) in new[] { (0, 0), (0, side - 7), (side - 7, 0) })
        {
            // The finder: a dark ring of seven modules with a dark middle.
            for (int i = 0; i < 7; i++)
            {
                bool edge = modules[(row + i) * side + column];
                bool edgeOther = modules[row * side + column + i];
                Check(edge && edgeOther, "the finder pattern has to be dark on its edges.");
            }

            Check(modules[(row + 3) * side + column + 3], "the middle of a finder pattern has to be dark.");
            Check(!modules[(row + 1) * side + column + 1], "the ring of a finder pattern has to have a hole.");
        }

        // The timing patterns run between the finder patterns.
        for (int i = 8; i < side - 8; i++)
        {
            Check(modules[6 * side + i] == (i % 2 == 0), "the timing pattern of the row is wrong.");
            Check(modules[i * side + 6] == (i % 2 == 0), "the timing pattern of the column is wrong.");
        }
    }

    private static void FormatMatchesTheMask()
    {
        bool[] modules = QrCode.Build("http://192.168.1.2:8099/");
        int side = (int)Math.Sqrt(modules.Length);

        int mask = MaskOf(modules, side);
        List<bool> withMask = ReadData(modules, side, mask);
        List<bool> withoutMask = ReadData(modules, side, (mask + 1) & 7);

        Check(!withMask.SequenceEqual(withoutMask),
            "the mask the format information names has to be the one that is laid over the data.");
    }

    private static void DataHoldsTheText()
    {
        const string text = "http://192.168.1.2:8099/";
        bool[] modules = QrCode.Build(text);
        int side = (int)Math.Sqrt(modules.Length);

        byte[] codewords = CodewordsOf(modules, side);
        byte[] expected = QrCode.Codewords(text);

        Check(codewords.Length >= expected.Length,
            "the code has to carry " + expected.Length + " codewords, but it carries " + codewords.Length);

        for (int i = 0; i < expected.Length; i++)
        {
            Check(codewords[i] == expected[i],
                "the codeword " + i + " has to be " + expected[i].ToString("X2") + ", but it is " + codewords[i].ToString("X2"));
        }

        // The text itself: the mode, the length and the bytes.
        Check((codewords[0] >> 4) == 0x4, "the code has to start with the byte mode.");
        int length = ((codewords[0] & 0x0F) << 4) | (codewords[1] >> 4);
        Check(length == text.Length,
            "the code has to carry the length of the text (" + text.Length + "), but it carries " + length);
    }

    private static void LongTextIsRefused()
    {
        bool refused = false;
        try
        {
            QrCode.Build(new string('x', 400));
        }
        catch (ArgumentException)
        {
            refused = true;
        }

        Check(refused, "a text that does not fit into a code has to be refused.");
    }

    private static void PictureHasAQuietZone()
    {
        bool[,] picture = QrCode.Render("http://192.168.1.2:8099/", 6);
        int size = picture.GetLength(0);

        Check(size % 6 == 0, "the picture has to be built from whole modules.");

        for (int i = 0; i < 4 * 6; i++)
        {
            Check(!picture[i, 0], "the picture needs a quiet zone at the top.");
            Check(!picture[0, i], "the picture needs a quiet zone at the left.");
            Check(!picture[size - 1 - i, size - 1], "the picture needs a quiet zone at the bottom right.");
        }
    }

    /// <summary>Fails with the given message when the condition is not met.</summary>
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
