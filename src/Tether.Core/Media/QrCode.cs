using System;
using System.Collections.Generic;
using System.Text;

namespace Tether.Core.Media;

/// <summary>
/// Builds the QR code the PC shows for the tablet: the tablet's camera
/// scans it and the link opens in the Tether app on the tablet.
/// </summary>
/// <remarks>
/// <para>
/// The code is written from the specification, so the product carries no
/// extra package for it: byte mode, error correction level M, versions 1 to
/// 7 - more than enough for the short address of a PC.
/// </para>
/// <para>
/// The matrix is handed out as one bit per module. The caller decides how it
/// is drawn.
/// </para>
/// </remarks>
public static class QrCode
{
    /// <summary>The error correction level the code uses: M.</summary>
    private const int LevelM = 0;

    /// <summary>The mask that is used when none of the eight is better.</summary>
    private const int FallbackMask = 0;

    /// <summary>
    /// The blocks of every version for the level M: how many blocks the code
    /// has and how many data codewords every block holds. Versions 1 to 7
    /// share the same size for all their blocks.
    /// </summary>
    private static readonly (int Blocks, int Codewords)[] Layout =
    {
        (1, 16),   // version 1
        (1, 28),   // version 2
        (1, 44),   // version 3
        (2, 32),   // version 4
        (2, 43),   // version 5
        (4, 27),   // version 6
        (4, 31),   // version 7
    };

    /// <summary>The error correction codewords per block, per version, for the level M.</summary>
    private static readonly int[] ErrorCodewords =
    {
        10, 16, 26, 18, 24, 16, 18,
    };

    /// <summary>The places the alignment patterns sit on, per version.</summary>
    private static readonly int[][] Alignment =
    {
        Array.Empty<int>(),
        new[] { 6, 18 },
        new[] { 6, 22 },
        new[] { 6, 26 },
        new[] { 6, 30 },
        new[] { 6, 34 },
        new[] { 6, 22, 38 },
    };

    /// <summary>
    /// Builds the matrix of the code that carries the given text.
    /// </summary>
    /// <param name="text">The text the code carries, for example the address of the PC.</param>
    /// <returns>
    /// The modules of the code, one bit per module. The first row is the top
    /// one; a set bit is a dark module.
    /// </returns>
    /// <exception cref="ArgumentException">The text is empty or too long.</exception>
    public static bool[] Build(string text)
    {
        if (string.IsNullOrEmpty(text)) throw new ArgumentException("The text of a code may not be empty.", nameof(text));

        byte[] data = Encoding.UTF8.GetBytes(text);
        int version = ChooseVersion(data.Length);
        if (version <= 0) throw new ArgumentException("The text is too long for a code of this build.", nameof(text));

        var codewords = BuildCodewords(data, version);
        var matrix = new Matrix(version);
        matrix.DrawFunctionPatterns();

        // The places of the format information are taken before the data goes
        // in, or the data would run over them.
        matrix.ReserveFormatInformation();
        matrix.DrawCodewords(codewords);

        // The mask has to be chosen first and then laid over the data, so
        // the format information and the modules always tell the same story.
        int mask = Matrix.ChooseMask(matrix);
        matrix.ApplyMask(mask);
        matrix.DrawFormatInformation(mask);
        return matrix.Modules;
    }

    /// <summary>
    /// The codewords of the code that carries the given text: the data and
    /// its error correction, in the order they go into the matrix. It is
    /// handed out so the checks can look at the numbers.
    /// </summary>
    /// <param name="text">The text the code carries.</param>
    /// <returns>The codewords of the code.</returns>
    public static byte[] Codewords(string text)
    {
        if (string.IsNullOrEmpty(text)) throw new ArgumentException("The text of a code may not be empty.", nameof(text));

        byte[] data = Encoding.UTF8.GetBytes(text);
        int version = ChooseVersion(data.Length);
        if (version <= 0) throw new ArgumentException("The text is too long for a code of this build.", nameof(text));
        return BuildCodewords(data, version);
    }

    /// <summary>
    /// Draws the code as a picture: one pixel per module, scaled up, with a
    /// quiet zone of four modules around it.
    /// </summary>
    /// <param name="text">The text the code carries.</param>
    /// <param name="scale">How many pixels one module becomes.</param>
    /// <returns>The picture as a black and white bitmap.</returns>
    public static bool[,] Render(string text, int scale = 6)
    {
        bool[] modules = Build(text);
        int side = (int)Math.Sqrt(modules.Length);
        int quiet = 4;
        int size = (side + quiet * 2) * scale;
        var picture = new bool[size, size];

        for (int row = 0; row < side; row++)
        {
            for (int column = 0; column < side; column++)
            {
                if (!modules[row * side + column]) continue;
                for (int y = 0; y < scale; y++)
                {
                    for (int x = 0; x < scale; x++)
                    {
                        picture[(row + quiet) * scale + y, (column + quiet) * scale + x] = true;
                    }
                }
            }
        }

        return picture;
    }

    /// <summary>
    /// The smallest version that carries the data, or zero when the text is
    /// too long for this build.
    /// </summary>
    /// <param name="length">The length of the text in bytes.</param>
    /// <returns>The version, counted from one.</returns>
    private static int ChooseVersion(int length)
    {
        for (int version = 1; version <= Layout.Length; version++)
        {
            int capacity = Layout[version - 1].Blocks * Layout[version - 1].Codewords;
            int header = 4 + 8;
            if (length * 8 + header <= capacity * 8) return version;
        }

        return 0;
    }

    /// <summary>
    /// Turns the text into the codewords of the matrix: the data itself, the
    /// error correction of every block, and both woven together.
    /// </summary>
    /// <param name="data">The bytes of the text.</param>
    /// <param name="version">The version of the code.</param>
    /// <returns>The codewords in the order they go into the matrix.</returns>
    private static byte[] BuildCodewords(byte[] data, int version)
    {
        (int blockCount, int blockCodewords) = Layout[version - 1];
        int capacity = blockCount * blockCodewords;

        var bits = new List<bool> { false, true, false, false }; // byte mode
        for (int bit = 7; bit >= 0; bit--) bits.Add((data.Length >> bit & 1) == 1);
        foreach (byte value in data)
        {
            for (int bit = 7; bit >= 0; bit--) bits.Add((value >> bit & 1) == 1);
        }

        // The data is filled up to the capacity, then the terminator and the
        // empty bits are added.
        int capacityBits = capacity * 8;
        for (int i = 0; i < 4 && bits.Count < capacityBits; i++) bits.Add(false);
        while (bits.Count % 8 != 0) bits.Add(false);

        var dataCodewords = new byte[capacity];
        for (int i = 0; i < bits.Count; i++)
        {
            if (!bits[i]) continue;
            dataCodewords[i / 8] |= (byte)(1 << 7 - i % 8);
        }

        var padding = new byte[] { 0xEC, 0x11 };
        for (int i = 0, index = bits.Count / 8; index < capacity; i++, index++)
        {
            dataCodewords[index] = padding[i % 2];
        }

        // Every block gets its own error correction, and the blocks are woven
        // together the way the specification asks for.
        var dataBlocks = new List<byte[]>();
        var errorBlocks = new List<byte[]>();
        int offset = 0;
        int blockSize = capacity / blockCount;
        for (int block = 0; block < blockCount; block++)
        {
            var chunk = new byte[blockSize];
            Array.Copy(dataCodewords, offset, chunk, 0, blockSize);
            offset += blockSize;
            dataBlocks.Add(chunk);
            errorBlocks.Add(ErrorCorrection(chunk, ErrorCodewords[version - 1]));
        }

        var result = new List<byte>(capacity + blockCount * ErrorCodewords[version - 1]);
        for (int i = 0; i < blockSize; i++)
        {
            for (int block = 0; block < blockCount; block++) result.Add(dataBlocks[block][i]);
        }

        int errorLength = ErrorCodewords[version - 1];
        for (int i = 0; i < errorLength; i++)
        {
            for (int block = 0; block < blockCount; block++) result.Add(errorBlocks[block][i]);
        }

        return result.ToArray();
    }

    /// <summary>
    /// The error correction codewords of a block: the Reed-Solomon code over
    /// the field of 256 elements.
    /// </summary>
    /// <param name="data">The codewords of the block.</param>
    /// <param name="count">How many codewords are wanted.</param>
    /// <returns>The error correction codewords.</returns>
    private static byte[] ErrorCorrection(byte[] data, int count)
    {
        byte[] generator = BuildGenerator(count);
        var buffer = new byte[data.Length + count];
        Array.Copy(data, buffer, data.Length);

        for (int i = 0; i < data.Length; i++)
        {
            int factor = buffer[i];
            if (factor == 0) continue;
            for (int j = 0; j < generator.Length; j++)
            {
                buffer[i + j] ^= (byte)Multiply(generator[j], factor);
            }
        }

        var result = new byte[count];
        Array.Copy(buffer, data.Length, result, 0, count);
        return result;
    }

    /// <summary>
    /// The generator polynomial of the given degree: the product of
    /// (x - alpha^i) for every error correction codeword.
    /// </summary>
    /// <param name="degree">The number of error correction codewords.</param>
    /// <returns>The coefficients, the highest degree first.</returns>
    private static byte[] BuildGenerator(int degree)
    {
        byte[] result = { 1 };
        for (int i = 0; i < degree; i++)
        {
            int factor = AlphaPower(i);
            var next = new byte[result.Length + 1];
            for (int j = 0; j < result.Length; j++)
            {
                next[j] ^= result[j];
                next[j + 1] ^= (byte)Multiply(result[j], factor);
            }

            result = next;
        }

        return result;
    }

    /// <summary>The element alpha raised to the given power.</summary>
    private static int AlphaPower(int exponent)
    {
        int result = 1;
        for (int i = 0; i < exponent; i++) result = Multiply(result, 2);
        return result;
    }

    /// <summary>Multiplies two numbers of the field of 256 elements.</summary>
    private static int Multiply(int left, int right)
    {
        int result = 0;
        for (int i = 0; i < 8; i++)
        {
            if ((right & (1 << i)) != 0) result ^= left;
            bool high = (left & 0x80) != 0;
            left = (left << 1) & 0xFF;
            if (high) left ^= 0x11D;
        }

        return result & 0xFF;
    }

    /// <summary>
    /// The matrix of one code: the modules and everything that is drawn on
    /// them.
    /// </summary>
    private sealed class Matrix
    {
        /// <summary>The side of the matrix.</summary>
        private readonly int _side;

        /// <summary>The modules, one bit per module.</summary>
        private readonly bool[] _modules;

        /// <summary>The places the data must not go.</summary>
        private readonly bool[] _reserved;

        /// <summary>The version of the code.</summary>
        private readonly int _version;

        public Matrix(int version)
        {
            _version = version;
            _side = 17 + version * 4;
            _modules = new bool[_side * _side];
            _reserved = new bool[_side * _side];
        }

        /// <summary>The modules of the matrix.</summary>
        public bool[] Modules => _modules;

        /// <summary>Reads or writes one module.</summary>
        private bool this[int row, int column]
        {
            get => _modules[row * _side + column];
            set
            {
                _modules[row * _side + column] = value;
                _reserved[row * _side + column] = true;
            }
        }

        /// <summary>
        /// Marks the places the format information sits on, so the data does
        /// not go there. The bits themselves are written later, when the mask
        /// is known.
        /// </summary>
        public void ReserveFormatInformation()
        {
            for (int i = 0; i <= 8; i++)
            {
                Reserve(8, i);
                Reserve(i, 8);
            }

            for (int i = 0; i < 8; i++)
            {
                Reserve(8, _side - 1 - i);
                Reserve(_side - 1 - i, 8);
            }

            Reserve(_side - 8, 8);
        }

        /// <summary>Marks one module as taken.</summary>
        private void Reserve(int row, int column) => _reserved[row * _side + column] = true;

        /// <summary>
        /// Draws the finder patterns, the timing patterns, the alignment
        /// patterns and the dark module.
        /// </summary>
        public void DrawFunctionPatterns()
        {
            DrawFinder(0, 0);
            DrawFinder(_side - 7, 0);
            DrawFinder(0, _side - 7);

            for (int i = 8; i < _side - 8; i++)
            {
                this[6, i] = i % 2 == 0;
                this[i, 6] = i % 2 == 0;
            }

            int[] places = Alignment[_version - 1];
            for (int row = 0; row < places.Length; row++)
            {
                for (int column = 0; column < places.Length; column++)
                {
                    bool corner = (row == 0 && column == 0)
                                  || (row == 0 && column == places.Length - 1)
                                  || (row == places.Length - 1 && column == 0);
                    if (corner) continue;
                    DrawAlignment(places[row], places[column]);
                }
            }

            this[_side - 8, 8] = true;
        }

        /// <summary>Draws one finder pattern with its separator.</summary>
        private void DrawFinder(int row, int column)
        {
            for (int y = -1; y <= 7; y++)
            {
                for (int x = -1; x <= 7; x++)
                {
                    int r = row + y;
                    int c = column + x;
                    if (r < 0 || r >= _side || c < 0 || c >= _side) continue;
                    bool dark = y is >= 0 and <= 6 && x is >= 0 and <= 6
                                && (y is 0 or 6 || x is 0 or 6 || (y is >= 2 and <= 4 && x is >= 2 and <= 4));
                    this[r, c] = dark;
                }
            }
        }

        /// <summary>Draws one alignment pattern.</summary>
        private void DrawAlignment(int row, int column)
        {
            for (int y = -2; y <= 2; y++)
            {
                for (int x = -2; x <= 2; x++)
                {
                    bool dark = Math.Max(Math.Abs(y), Math.Abs(x)) != 1;
                    this[row + y, column + x] = dark;
                }
            }
        }

        /// <summary>
        /// Draws the codewords into the matrix, in the zig zag the
        /// specification asks for.
        /// </summary>
        /// <param name="codewords">The codewords of the code.</param>
        public void DrawCodewords(byte[] codewords)
        {
            int bit = 0;
            bool upward = true;

            for (int column = _side - 1; column > 0; column -= 2)
            {
                if (column == 6) column--;

                for (int step = 0; step < _side; step++)
                {
                    int row = upward ? _side - 1 - step : step;
                    for (int offset = 0; offset < 2; offset++)
                    {
                        int c = column - offset;
                        if (_reserved[row * _side + c]) continue;

                        bool dark = false;
                        if (bit < codewords.Length * 8)
                        {
                            dark = (codewords[bit / 8] >> 7 - bit % 8 & 1) == 1;
                            bit++;
                        }

                        _modules[row * _side + c] = dark;
                    }
                }

                upward = !upward;
            }
        }

        /// <summary>Draws the format information of the code.</summary>
        /// <param name="mask">The mask that is used.</param>
        public void DrawFormatInformation(int mask)
        {
            int data = LevelM << 3 | mask;
            int remainder = data;
            for (int i = 0; i < 10; i++) remainder = (remainder << 1) ^ ((remainder >> 9) * 0x537);
            int bits = ((data << 10) | remainder) ^ 0x5412;

            // The first copy: the highest bit sits next to the finder pattern
            // of the top left corner, the lowest one above it.
            for (int i = 0; i <= 5; i++) this[8, i] = (bits >> 14 - i & 1) == 1;
            this[8, 7] = (bits >> 8 & 1) == 1;
            this[8, 8] = (bits >> 7 & 1) == 1;
            this[7, 8] = (bits >> 6 & 1) == 1;
            for (int i = 9; i < 15; i++) this[14 - i, 8] = (bits >> 14 - i & 1) == 1;

            // The second copy: the lowest bits run along the bottom row, the
            // higher ones up the left side.
            for (int i = 0; i < 8; i++) this[8, _side - 1 - i] = (bits >> i & 1) == 1;
            for (int i = 8; i < 15; i++) this[_side - 15 + i, 8] = (bits >> i & 1) == 1;

            this[_side - 8, 8] = true;
        }

        /// <summary>
        /// Picks the mask that makes the code the easiest to read: the one
        /// with the smallest penalty.
        /// </summary>
        /// <param name="matrix">The matrix without the format information.</param>
        /// <returns>The number of the mask.</returns>
        public static int ChooseMask(Matrix matrix)
        {
            int best = FallbackMask;
            int bestPenalty = int.MaxValue;

            for (int mask = 0; mask < 8; mask++)
            {
                matrix.ApplyMask(mask);
                matrix.DrawFormatInformation(mask);
                int penalty = matrix.Penalty();
                matrix.ApplyMask(mask);

                if (penalty < bestPenalty)
                {
                    bestPenalty = penalty;
                    best = mask;
                }
            }

            return best;
        }

        /// <summary>
        /// Turns the mask on and off: the modules that the mask covers are
        /// flipped.
        /// </summary>
        /// <param name="mask">The mask.</param>
        public void ApplyMask(int mask)
        {
            for (int row = 0; row < _side; row++)
            {
                for (int column = 0; column < _side; column++)
                {
                    if (_reserved[row * _side + column]) continue;
                    if (!Masked(mask, row, column)) continue;
                    _modules[row * _side + column] = !_modules[row * _side + column];
                }
            }
        }

        /// <summary>True when the mask covers the module.</summary>
        private static bool Masked(int mask, int row, int column)
        {
            switch (mask)
            {
                case 0: return (row + column) % 2 == 0;
                case 1: return row % 2 == 0;
                case 2: return column % 3 == 0;
                case 3: return (row + column) % 3 == 0;
                case 4: return (row / 2 + column / 3) % 2 == 0;
                case 5: return row * column % 2 + row * column % 3 == 0;
                case 6: return (row * column % 2 + row * column % 3) % 2 == 0;
                default: return ((row + column) % 2 + row * column % 3) % 2 == 0;
            }
        }

        /// <summary>
        /// The penalty of the matrix: the four rules of the specification
        /// added up. The smaller the better.
        /// </summary>
        /// <returns>The penalty.</returns>
        private int Penalty()
        {
            int penalty = 0;

            // Rule one: runs of the same colour.
            for (int row = 0; row < _side; row++)
            {
                penalty += RunPenalty(row, 0, true);
                penalty += RunPenalty(0, row, false);
            }

            // Rule two: blocks of the same colour.
            for (int row = 0; row < _side - 1; row++)
            {
                for (int column = 0; column < _side - 1; column++)
                {
                    bool dark = this[row, column];
                    if (dark == this[row, column + 1] && dark == this[row + 1, column] && dark == this[row + 1, column + 1])
                    {
                        penalty += 3;
                    }
                }
            }

            // Rule three: the patterns that look like a finder.
            int[] pattern = { 1, 0, 1, 1, 1, 0, 1, 0, 0, 0, 0 };
            int[] reversed = { 0, 0, 0, 0, 1, 0, 1, 1, 1, 0, 1 };
            for (int row = 0; row < _side; row++)
            {
                for (int column = 0; column <= _side - 11; column++)
                {
                    bool horizontal = Matches(pattern, row, column, true);
                    bool horizontalReversed = Matches(reversed, row, column, true);
                    if (horizontal && horizontalReversed) penalty += 40;
                    else if (horizontal) penalty += 10;
                }
            }

            for (int row = 0; row <= _side - 11; row++)
            {
                for (int column = 0; column < _side; column++)
                {
                    bool vertical = Matches(pattern, row, column, false);
                    bool verticalReversed = Matches(reversed, row, column, false);
                    if (vertical && verticalReversed) penalty += 40;
                    else if (vertical) penalty += 10;
                }
            }

            // Rule four: the balance between dark and light.
            int darkModules = 0;
            foreach (bool module in _modules)
            {
                if (module) darkModules++;
            }

            int percent = darkModules * 100 / (_side * _side);
            penalty += Math.Abs(percent - 50) / 5 * 10;
            return penalty;
        }

        /// <summary>The penalty of one line of the matrix.</summary>
        private int RunPenalty(int row, int column, bool horizontal)
        {
            int penalty = 0;
            bool previous = this[row, column];
            int run = 1;

            for (int step = 1; step < _side; step++)
            {
                bool current = horizontal ? this[row, column + step] : this[row + step, column];
                if (current == previous)
                {
                    run++;
                    continue;
                }

                if (run >= 5) penalty += 3 + run - 5;
                previous = current;
                run = 1;
            }

            if (run >= 5) penalty += 3 + run - 5;
            return penalty;
        }

        /// <summary>True when the pattern sits on the line.</summary>
        private bool Matches(int[] pattern, int row, int column, bool horizontal)
        {
            for (int i = 0; i < pattern.Length; i++)
            {
                bool module = horizontal ? this[row, column + i] : this[row + i, column];
                if (module != (pattern[i] == 1)) return false;
            }

            return true;
        }
    }
}
