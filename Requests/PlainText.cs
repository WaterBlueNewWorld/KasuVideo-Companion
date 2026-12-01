// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 WaterBlueNewWorld

using System.Globalization;
using System.Text;

namespace Jellyfin.Plugin.KasuVideoCompanion.Requests;

/// <summary>Text from outside, made fit to show.</summary>
public static class PlainText
{
    /// <summary>
    /// <paramref name="raw"/> as plain text on one line: no control or direction characters, runs
    /// of spaces made one, at most <paramref name="max"/> characters (never half of a pair).
    /// </summary>
    /// <param name="raw">The text.</param>
    /// <param name="max">The most characters.</param>
    /// <returns>The text, or null if nothing is left.</returns>
    public static string? Line(string? raw, int max)
    {
        var kept = new StringBuilder();
        foreach (var rune in (raw ?? string.Empty).EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
            {
                if (kept.Length > 0 && kept[^1] != ' ')
                {
                    kept.Append(' ');
                }

                continue;
            }

            // Direction marks and other invisible ones; the joiners that make up emoji and some scripts stay.
            if (Rune.GetUnicodeCategory(rune) == UnicodeCategory.Format && rune.Value is not (0x200C or 0x200D))
            {
                continue;
            }

            if (kept.Length + rune.Utf16SequenceLength > max)
            {
                break;
            }

            kept.Append(rune.ToString());
        }

        var text = kept.ToString().Trim();
        return text.Length == 0 ? null : text;
    }
}
