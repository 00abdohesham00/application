using System.Collections.Generic;

namespace PortingStudio.Services;

/// <summary>
/// Bounded managed decoder for the documented TT Games LZ2K block format.
/// The caller supplies the expected uncompressed byte count because LZ2K
/// blocks do not carry an end-of-stream token.
/// </summary>
public sealed class TtGamesLz2kDecompressor
{
    public const int MaximumOutputBytes = 512 * 1024 * 1024;
    private const int MaximumTokensPerBlock = 65_535;
    private const int MaximumPaddingBits = 32;

    public byte[] Decompress(
        ReadOnlySpan<byte> compressedBytes,
        int expectedOutputBytes,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedOutputBytes is < 1 or > MaximumOutputBytes)
            throw new ArgumentOutOfRangeException(
                nameof(expectedOutputBytes),
                $"LZ2K output must be between 1 byte and {MaximumOutputBytes:N0} bytes.");
        if (compressedBytes.IsEmpty)
            throw new InvalidDataException("LZ2K compressed block is empty.");

        var bits = new BitReader(compressedBytes);
        byte[] output = new byte[expectedOutputBytes];
        int outputOffset = 0;
        int tokensRemaining = 0;
        HuffmanDecoder? literalDecoder = null;
        HuffmanDecoder? offsetDecoder = null;

        while (outputOffset < output.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (tokensRemaining == 0)
            {
                tokensRemaining = checked((int)bits.ReadBits(16));
                if (tokensRemaining is < 1 or > MaximumTokensPerBlock ||
                    tokensRemaining > expectedOutputBytes - outputOffset)
                    throw new InvalidDataException("LZ2K block token count is zero or exceeds the remaining output budget.");

                HuffmanDecoder codeLengthDecoder =
                    HuffmanDecoder.InitializeHybrid(bits, 19, 5, 3);
                literalDecoder =
                    HuffmanDecoder.InitializeCoded(bits, 510, 9, codeLengthDecoder);
                offsetDecoder =
                    HuffmanDecoder.InitializeHybrid(bits, 14, 4, -1);
            }

            int symbol = literalDecoder!.Decode(bits);
            tokensRemaining--;
            if (symbol <= 255)
            {
                output[outputOffset++] = (byte)symbol;
                continue;
            }
            if (symbol > 509)
                throw new InvalidDataException($"LZ2K literal/length symbol {symbol} is outside the supported alphabet.");

            int repeatLength = symbol - 253;
            int offsetSymbol = offsetDecoder!.Decode(bits);
            if (offsetSymbol is < 0 or > 13)
                throw new InvalidDataException($"LZ2K repeat-offset symbol {offsetSymbol} is outside the supported alphabet.");

            uint repeatOffset = offsetSymbol == 0
                ? 1u
                : checked(1u + (1u << (offsetSymbol - 1)) +
                    bits.ReadBits(offsetSymbol - 1));
            if (repeatOffset == 0 || repeatOffset > 8192 || repeatOffset > outputOffset)
                throw new InvalidDataException("LZ2K repeat references bytes outside the decoded 8 KiB history window.");
            if (repeatLength > output.Length - outputOffset)
                throw new InvalidDataException("LZ2K repeat would exceed the declared output size.");

            for (int i = 0; i < repeatLength; i++)
            {
                output[outputOffset] = output[outputOffset - checked((int)repeatOffset)];
                outputOffset++;
            }
        }

        if (tokensRemaining != 0)
            throw new InvalidDataException("LZ2K token count continues after the declared output size was reached.");
        cancellationToken.ThrowIfCancellationRequested();
        return output;
    }

    private sealed class BitReader
    {
        private readonly ReadOnlyMemory<byte> _data;
        private readonly long _availableBits;
        private long _position;

        public BitReader(ReadOnlySpan<byte> data)
        {
            _data = data.ToArray();
            _availableBits = (long)data.Length * 8;
        }

        public uint ReadBits(int count)
        {
            if (count is < 0 or > 32)
                throw new ArgumentOutOfRangeException(nameof(count));
            uint value = 0;
            for (int i = 0; i < count; i++)
            {
                long bitPosition = _position++;
                uint bit;
                if (bitPosition < _availableBits)
                {
                    ReadOnlySpan<byte> data = _data.Span;
                    int byteIndex = checked((int)(bitPosition >> 3));
                    bit = (uint)((data[byteIndex] >> (7 - (int)(bitPosition & 7))) & 1);
                }
                else
                {
                    if (bitPosition - _availableBits >= MaximumPaddingBits)
                        throw new InvalidDataException("LZ2K bitstream exhausted its permitted zero-padding lookahead.");
                    bit = 0;
                }
                value = (value << 1) | bit;
            }
            return value;
        }
    }

    private sealed class HuffmanDecoder
    {
        private readonly Dictionary<uint, int> _symbols = new();
        private int _singleSymbol = -1;

        public static HuffmanDecoder InitializeHybrid(
            BitReader bits,
            int alphabetSize,
            int log2AlphabetSize,
            int segmentOneCount)
        {
            var decoder = new HuffmanDecoder();
            int usedCount = checked((int)bits.ReadBits(log2AlphabetSize));
            if (usedCount == 0)
            {
                int single = checked((int)bits.ReadBits(log2AlphabetSize));
                if (single >= alphabetSize)
                    throw new InvalidDataException("LZ2K single-symbol hybrid dictionary references an invalid symbol.");
                decoder._singleSymbol = single;
                return decoder;
            }
            if (usedCount > alphabetSize)
                throw new InvalidDataException("LZ2K hybrid dictionary declares more symbols than its alphabet.");

            var lengths = new byte[alphabetSize];
            int symbolId = 0;
            while (symbolId < usedCount)
            {
                int codeLength = checked((int)bits.ReadBits(3));
                if (codeLength == 7)
                {
                    while (bits.ReadBits(1) != 0)
                    {
                        codeLength++;
                        if (codeLength > 16)
                            throw new InvalidDataException("LZ2K Huffman code length exceeds 16 bits.");
                    }
                }
                lengths[symbolId++] = checked((byte)codeLength);
                if (segmentOneCount >= 0 && symbolId == segmentOneCount)
                {
                    int skip = checked((int)bits.ReadBits(2));
                    if (skip > usedCount - symbolId)
                        throw new InvalidDataException("LZ2K hybrid dictionary zero-run exceeds its declared symbol count.");
                    symbolId += skip;
                }
            }

            decoder.GenerateCodes(lengths);
            return decoder;
        }

        public static HuffmanDecoder InitializeCoded(
            BitReader bits,
            int alphabetSize,
            int log2AlphabetSize,
            HuffmanDecoder codeLengthDecoder)
        {
            var decoder = new HuffmanDecoder();
            int usedCount = checked((int)bits.ReadBits(log2AlphabetSize));
            if (usedCount == 0)
            {
                int single = checked((int)bits.ReadBits(log2AlphabetSize));
                if (single >= alphabetSize)
                    throw new InvalidDataException("LZ2K single-symbol coded dictionary references an invalid symbol.");
                decoder._singleSymbol = single;
                return decoder;
            }
            if (usedCount > alphabetSize)
                throw new InvalidDataException("LZ2K coded dictionary declares more symbols than its alphabet.");

            var lengths = new byte[alphabetSize];
            int symbolId = 0;
            while (symbolId < usedCount)
            {
                int lengthSymbol = codeLengthDecoder.Decode(bits);
                if (lengthSymbol == 0)
                {
                    lengths[symbolId++] = 0;
                }
                else if (lengthSymbol == 1 || lengthSymbol == 2)
                {
                    int runLength = lengthSymbol == 1
                        ? 3 + checked((int)bits.ReadBits(4))
                        : 20 + checked((int)bits.ReadBits(9));
                    if (runLength > usedCount - symbolId)
                        throw new InvalidDataException("LZ2K coded dictionary zero-run exceeds its declared symbol count.");
                    symbolId += runLength;
                }
                else
                {
                    int codeLength = lengthSymbol - 2;
                    if (codeLength is < 1 or > 16)
                        throw new InvalidDataException("LZ2K coded dictionary contains an invalid Huffman code length.");
                    lengths[symbolId++] = checked((byte)codeLength);
                }
            }

            decoder.GenerateCodes(lengths);
            return decoder;
        }

        public int Decode(BitReader bits)
        {
            if (_singleSymbol >= 0)
                return _singleSymbol;

            uint code = 0;
            for (int length = 1; length <= 16; length++)
            {
                code = (code << 1) | bits.ReadBits(1);
                uint key = ((uint)length << 16) | code;
                if (_symbols.TryGetValue(key, out int symbol))
                    return symbol;
            }
            throw new InvalidDataException("LZ2K Huffman bit sequence does not resolve to a symbol.");
        }

        private void GenerateCodes(byte[] lengths)
        {
            ulong nextCode = 0;
            for (int length = 1; length <= 16; length++)
            {
                ulong spanPerCode = 1UL << (16 - length);
                for (int symbol = 0; symbol < lengths.Length; symbol++)
                {
                    if (lengths[symbol] != length)
                        continue;
                    if (nextCode + spanPerCode > 65_536)
                        throw new InvalidDataException("LZ2K Huffman code lengths oversubscribe the 16-bit code space.");
                    uint code = checked((uint)(nextCode >> (16 - length)));
                    uint key = ((uint)length << 16) | code;
                    if (!_symbols.TryAdd(key, symbol))
                        throw new InvalidDataException("LZ2K Huffman table contains a duplicate code.");
                    nextCode += spanPerCode;
                }
            }
            if (_symbols.Count == 0)
                throw new InvalidDataException("LZ2K Huffman dictionary contains no decodable symbols.");
        }
    }
}
