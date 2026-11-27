// Copyright (c) 2025-2026 rymwf <yangzs8888@hotmail.com>
// SPDX-License-Identifier: AGPL-3.0-only
using System.Text;

namespace CadViewer3D.Load
{
    internal static class TextEncoding
    {
        internal static string DecodeCaretEncoding(string value)
        {
            var decoded = new StringBuilder(value.Length);
            for (var index = 0; index < value.Length; index++)
            {
                var current = value[index];
                if (current != '^' || index + 1 >= value.Length || value[index + 1] == '\n')
                {
                    decoded.Append(current);
                    continue;
                }

                var encodedCharacter = value[++index];
                // Offset from '@' and wrap to preserve DXF's caret mapping for control and punctuation characters.
                decoded.Append((char)((encodedCharacter - 64 + 126) % 126));
            }

            return decoded.ToString();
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
