// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Globalization;
using System.Text;

namespace CadViewer3D.Load
{
    internal readonly record struct TextDecorationSpan(
        int Start,
        int Length,
        bool Underline,
        bool Overline,
        bool Strikethrough);

    internal static class TextEncoding
    {
        private static readonly object MifEncodingLock = new();
        private static readonly Dictionary<int, Encoding?> MifEncodings = new();

        internal static string DecodeCaretEncoding(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            var decoded = new StringBuilder(value.Length);
            for (var index = 0; index < value.Length; index++)
            {
                var current = value[index];
                if (current != '^' || index + 1 >= value.Length)
                {
                    decoded.Append(current);
                    continue;
                }

                var next = value[index + 1];
                if (next is ' ' or '^')
                {
                    // DXF escapes literal carets as "^ "; "^^" also represents a literal caret.
                    decoded.Append('^');
                    index++;
                    continue;
                }

                if (next is >= '@' and <= '~')
                {
                    // AutoCAD DXF caret notation maps '@'..'~' (64..126) via next - 64 (control codes ^@..^_, plus ^a..^~);
                    // ' ' and '^' are handled above as literal '^', and chars < '@' (e.g. "m^2") or > '~' (e.g. "^中") stay literal.
                    decoded.Append((char)(next - 64));
                    index++;
                    continue;
                }

                if (next == '?')
                {
                    decoded.Append('\x7F');
                    index++;
                    continue;
                }

                // Preserve literal '^' followed by non-control characters (e.g., "m^2", "^中", "^\n").
                decoded.Append(current);
            }

            return decoded.ToString();
        }

        internal static bool TryDecodeUnicodeEscape(
            string value,
            int indexAfterBackslash,
            out char decoded,
            out int consumedChars)
        {
            if (indexAfterBackslash + 5 < value.Length &&
                value[indexAfterBackslash] is 'U' or 'u' &&
                value[indexAfterBackslash + 1] == '+' &&
                ushort.TryParse(
                    value.AsSpan(indexAfterBackslash + 2, 4),
                    NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture,
                    out var codeUnit))
            {
                decoded = (char)codeUnit;
                consumedChars = 6;
                return true;
            }

            decoded = '\0';
            consumedChars = 0;
            return false;
        }

        internal static bool TryDecodeMifEscape(
            string value,
            int indexAfterBackslash,
            out string decoded,
            out int consumedChars)
        {
            if (indexAfterBackslash + 6 < value.Length &&
                value[indexAfterBackslash] is 'M' or 'm' &&
                value[indexAfterBackslash + 1] == '+' &&
                value[indexAfterBackslash + 2] is >= '1' and <= '5' &&
                ushort.TryParse(
                    value.AsSpan(indexAfterBackslash + 3, 4),
                    NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture,
                    out var codeUnit))
            {
                var codePage = value[indexAfterBackslash + 2] switch
                {
                    '1' => 932,  // Shift-JIS (Japanese)
                    '2' => 950,  // Big5 (Traditional Chinese)
                    '3' => 949,  // KS C-5601-1987 / Wansung (Korean)
                    '4' => 1361, // KS C-5601-1992 / Johab (Korean)
                    '5' => 936,  // GB 2312 / GBK (Simplified Chinese)
                    _ => 0
                };
                var encoding = GetMifEncoding(codePage);
                if (encoding != null)
                {
                    var bytes = codeUnit <= 0xFF
                        ? [(byte)codeUnit]
                        : new[] { (byte)(codeUnit >> 8), (byte)(codeUnit & 0xFF) };
                    decoded = encoding.GetString(bytes);
                    consumedChars = 7;
                    return true;
                }
            }

            decoded = string.Empty;
            consumedChars = 0;
            return false;
        }

        internal static string DecodeUnicodeAndMifEscapes(string value, bool preserveEscapedBackslash = false)
        {
            if (string.IsNullOrEmpty(value) ||
                (!value.Contains(@"\U+", StringComparison.OrdinalIgnoreCase) &&
                 !value.Contains(@"\M+", StringComparison.OrdinalIgnoreCase)))
            {
                return value;
            }

            var builder = new StringBuilder(value.Length);
            for (var index = 0; index < value.Length; index++)
            {
                if (value[index] == '\\' && index + 1 < value.Length)
                {
                    if (preserveEscapedBackslash && value[index + 1] == '\\')
                    {
                        builder.Append("\\\\");
                        index++;
                        continue;
                    }

                    if (TryDecodeUnicodeEscape(value, index + 1, out var decodedChar, out var unicodeConsumed))
                    {
                        builder.Append(decodedChar);
                        index += unicodeConsumed;
                        continue;
                    }

                    if (TryDecodeMifEscape(value, index + 1, out var decodedText, out var mifConsumed))
                    {
                        builder.Append(decodedText);
                        index += mifConsumed;
                        continue;
                    }
                }

                builder.Append(value[index]);
            }

            return builder.ToString();
        }

        internal static string DecodeDxfText(string? rawText) =>
            DecodeDxfText(rawText, out _);

        internal static string DecodeDxfText(string? rawText, out IReadOnlyList<TextDecorationSpan> decorations)
        {
            if (string.IsNullOrEmpty(rawText))
            {
                decorations = [];
                return string.Empty;
            }

            var decoded = DecodeUnicodeAndMifEscapes(DecodeCaretEncoding(rawText), preserveEscapedBackslash: false);
            var builder = new StringBuilder(decoded.Length);
            List<TextDecorationSpan>? spans = null;

            var underline = false;
            var overline = false;
            var strikethrough = false;
            var spanStart = -1;
            var spanUnderline = false;
            var spanOverline = false;
            var spanStrikethrough = false;

            void FlushSpan()
            {
                if (spanStart < 0)
                    return;

                var length = builder.Length - spanStart;
                if (length > 0)
                {
                    spans ??= [];
                    spans.Add(new TextDecorationSpan(
                        spanStart,
                        length,
                        spanUnderline,
                        spanOverline,
                        spanStrikethrough));
                }
                spanStart = -1;
            }

            void SyncSpanState()
            {
                var hasAny = underline || overline || strikethrough;
                if (!hasAny)
                {
                    FlushSpan();
                    return;
                }

                if (spanStart >= 0 &&
                    spanUnderline == underline &&
                    spanOverline == overline &&
                    spanStrikethrough == strikethrough)
                {
                    return;
                }

                FlushSpan();
                spanStart = builder.Length;
                spanUnderline = underline;
                spanOverline = overline;
                spanStrikethrough = strikethrough;
            }

            void AppendPrintable(char character)
            {
                if (character is '\r' or '\n')
                    return;

                if (character == '\t')
                {
                    SyncSpanState();
                    builder.Append(' ');
                    return;
                }

                if (char.IsControl(character))
                    return;

                SyncSpanState();
                builder.Append(character);
            }

            for (var index = 0; index < decoded.Length; index++)
            {
                if (decoded[index] == '%' && index + 2 < decoded.Length && decoded[index + 1] == '%')
                {
                    var code = decoded[index + 2];
                    switch (code)
                    {
                        case 'c':
                        case 'C':
                            AppendPrintable('\u2205');
                            index += 2;
                            continue;
                        case 'd':
                        case 'D':
                            AppendPrintable('\u00B0');
                            index += 2;
                            continue;
                        case 'p':
                        case 'P':
                            AppendPrintable('\u00B1');
                            index += 2;
                            continue;
                        case '%':
                            AppendPrintable('%');
                            index += 2;
                            continue;
                        case 'u':
                        case 'U':
                            FlushSpan();
                            underline = !underline;
                            index += 2;
                            continue;
                        case 'o':
                        case 'O':
                            FlushSpan();
                            overline = !overline;
                            index += 2;
                            continue;
                        case 'k':
                        case 'K':
                            FlushSpan();
                            strikethrough = !strikethrough;
                            index += 2;
                            continue;
                        default:
                            if (code is >= '0' and <= '9')
                            {
                                var digitStart = index + 2;
                                var digitCount = 1;
                                while (digitCount < 3 &&
                                       digitStart + digitCount < decoded.Length &&
                                       decoded[digitStart + digitCount] is >= '0' and <= '9')
                                {
                                    digitCount++;
                                }

                                if (int.TryParse(
                                        decoded.AsSpan(digitStart, digitCount),
                                        NumberStyles.None,
                                        CultureInfo.InvariantCulture,
                                        out var charCode) &&
                                    charCode is >= 1 and <= 0xFFFF)
                                {
                                    if (charCode is >= 127 and <= 159)
                                    {
                                        SyncSpanState();
                                        builder.Append((char)charCode);
                                    }
                                    else
                                    {
                                        AppendPrintable((char)charCode);
                                    }
                                    index = digitStart + digitCount - 1;
                                    continue;
                                }
                            }
                            break;
                    }
                }

                AppendPrintable(decoded[index]);
            }

            FlushSpan();
            decorations = spans is null ? [] : spans;
            return builder.ToString();
        }

        private static Encoding? GetMifEncoding(int codePage)
        {
            if (codePage == 0)
                return null;

            lock (MifEncodingLock)
            {
                if (MifEncodings.TryGetValue(codePage, out var cached))
                    return cached;

                Encoding? resolved;
                try
                {
                    resolved = CodePagesEncodingProvider.Instance.GetEncoding(codePage);
                }
                catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
                {
                    resolved = null;
                }

                MifEncodings[codePage] = resolved;
                return resolved;
            }
        }

        internal static string RemoveNonPrintableCharacters(string value, bool preserveLineBreaks)
        {
            var cleaned = new StringBuilder(value.Length);
            foreach (var character in value)
            {
                if (character is '\r' or '\n')
                {
                    if (preserveLineBreaks)
                        cleaned.Append(character);
                    continue;
                }

                if (character == '\t')
                {
                    cleaned.Append(' ');
                    continue;
                }

                if (!char.IsControl(character))
                    cleaned.Append(character);
            }

            return cleaned.ToString();
        }
    }
}
