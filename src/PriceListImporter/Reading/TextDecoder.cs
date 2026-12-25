using System.Text;

namespace PriceListImporter.Reading;

/// <summary>
/// Works out a CSV file's encoding: a byte-order mark if there is one, otherwise strict UTF-8, otherwise Windows-1252.
/// Windows-1252 is what Excel's "CSV" (not "CSV UTF-8") writes on western-European Windows: £ is byte 0xA3, € is 0x80.
/// </summary>
internal static class TextDecoder
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    // Not registered globally: a library should not change the process's encoding providers.
    private static readonly Encoding Windows1252 = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    public static (string Text, string EncodingName) Decode(ReadOnlySpan<byte> bytes)
    {
        if (Bom(bytes) is { } bom)
        {
            return (bom.Encoding.GetString(bytes[bom.Length..]), bom.Name);
        }

        try
        {
            return (StrictUtf8.GetString(bytes), "utf-8");
        }
        catch (DecoderFallbackException)
        {
            return (Windows1252.GetString(bytes), "windows-1252");
        }
    }

    /// <summary>
    /// For a stream, from its first bytes: the same rule, applied to what has arrived. If the start is valid UTF-8, a byte later on
    /// that is not (a Windows-1252 "£" after 64 KB of plain ASCII) is decoded as Windows-1252, so it still comes out as "£".
    /// </summary>
    /// <param name="prefix">The first bytes of the stream.</param>
    /// <param name="complete">Whether the prefix is the whole stream, so a multi-byte character cut off at its end is invalid.</param>
    public static (Decoder Decoder, int BomLength, string EncodingName) ForStream(ReadOnlySpan<byte> prefix, bool complete)
    {
        if (Bom(prefix) is { } bom)
        {
            return (bom.Encoding.GetDecoder(), bom.Length, bom.Name);
        }

        try
        {
            StrictUtf8.GetDecoder().GetCharCount(prefix, flush: complete);
        }
        catch (DecoderFallbackException)
        {
            return (Windows1252.GetDecoder(), 0, "windows-1252");
        }

        var utf8 = (Encoding)new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).Clone();
        utf8.DecoderFallback = Windows1252Fallback.Instance;
        return (utf8.GetDecoder(), 0, "utf-8");
    }

    private static (Encoding Encoding, int Length, string Name)? Bom(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return (Encoding.UTF8, 3, "utf-8 (BOM)");
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return (Encoding.Unicode, 2, "utf-16LE (BOM)");
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return (Encoding.BigEndianUnicode, 2, "utf-16BE (BOM)");
        }

        return null;
    }

    /// <summary>Decodes each byte UTF-8 rejects as its Windows-1252 character, rather than as U+FFFD.</summary>
    private sealed class Windows1252Fallback : DecoderFallback
    {
        public static readonly Windows1252Fallback Instance = new();

        private static readonly char[] Characters = Enumerable.Range(0, 256).Select(b => Windows1252.GetString([(byte)b])[0]).ToArray();

        public override int MaxCharCount => 4; // one character per rejected byte, and UTF-8 rejects at most 4 at once

        public override DecoderFallbackBuffer CreateFallbackBuffer() => new Buffer();

        private sealed class Buffer : DecoderFallbackBuffer
        {
            private char[] pending = new char[4];
            private int count;
            private int position;

            public override int Remaining => count - position;

            public override bool Fallback(byte[] bytesUnknown, int index)
            {
                if (bytesUnknown.Length > pending.Length)
                {
                    pending = new char[bytesUnknown.Length];
                }

                count = bytesUnknown.Length;
                for (var i = 0; i < count; i++)
                {
                    pending[i] = Characters[bytesUnknown[i]];
                }

                position = 0;
                return true;
            }

            public override char GetNextChar() => position < count ? pending[position++] : '\0';

            public override bool MovePrevious()
            {
                if (position == 0)
                {
                    return false;
                }

                position--;
                return true;
            }

            public override void Reset() => (count, position) = (0, 0);
        }
    }
}
