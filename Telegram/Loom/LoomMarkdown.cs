//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Telegram.Td;
using Telegram.Td.Api;

namespace Telegram.Views
{
    // A run of a text, as a page's Text(spans:) reads it: `type Part { text: string, weight: int, italic: bool, spoiler: bool, link: string? }`.
    // Link is null rather than empty when the run is no link: the engine draws a run whose link is "" as a link.
    public sealed record LoomSpan(string Text, int Weight, bool Italic, bool Spoiler = false, string Link = null, string Image = null);

    // Markdown from the language pack, read with the same rules as TextBlockHelper.Markdown.
    public static class LoomMarkdown
    {
        private const int Regular = 400;
        private const int SemiBold = 600;

        // Links come out as plain text: a span with a link field turns every run into a link, even with an empty target.
        public static IReadOnlyList<LoomSpan> Spans(string markdown)
        {
            var spans = new List<LoomSpan>();
            if (string.IsNullOrEmpty(markdown))
            {
                return spans;
            }

            if (markdown.Contains("</a>"))
            {
                markdown = Regex.Replace(markdown, "<a href=\"(.*?)\">(.*?)<\\/a>", "[$2]($1)");
            }

            var entities = ClientEx.GetTextEntities(markdown);
            if (entities.Count > 0)
            {
                entities = entities.Where(x => x.Type is not (TextEntityTypeUrl or TextEntityTypeMention or TextEntityTypeMediaTimestamp)).ToVector();
            }

            return Spans(ClientEx.ParseMarkdown(markdown, entities));
        }

        // A settings footer that ends in a link: its one bold run is the link, the rule TextBlockHelper.IsLink follows.
        public static IReadOnlyList<LoomSpan> Spans(string markdown, string link)
        {
            var spans = Spans(markdown);

            LoomSpan bold = null;
            var styled = 0;

            foreach (var span in spans)
            {
                if (span.Weight != Regular || span.Italic || span.Spoiler)
                {
                    styled++;
                    bold = span.Weight == SemiBold ? span : null;
                }
            }

            if (styled != 1 || bold == null)
            {
                return spans;
            }

            var linked = new List<LoomSpan>(spans.Count);

            foreach (var span in spans)
            {
                linked.Add(ReferenceEquals(span, bold) ? span with { Weight = Regular, Link = link } : span);
            }

            return linked;
        }

        public static IReadOnlyList<LoomSpan> Spans(FormattedText formatted)
        {
            var spans = new List<LoomSpan>();
            if (string.IsNullOrEmpty(formatted?.Text))
            {
                return spans;
            }

            var text = formatted.Text;
            var previous = 0;

            foreach (var entity in formatted.Entities)
            {
                if (entity.Offset > previous)
                {
                    spans.Add(new LoomSpan(text.Substring(previous, entity.Offset - previous), Regular, false));
                }

                if (entity.Offset + entity.Length > text.Length)
                {
                    previous = entity.Offset + entity.Length;
                    continue;
                }

                var substring = text.Substring(entity.Offset, entity.Length);
                spans.Add(entity.Type switch
                {
                    TextEntityTypeBold => new LoomSpan(substring, SemiBold, false),
                    TextEntityTypeItalic => new LoomSpan(substring, Regular, true),
                    TextEntityTypeSpoiler => new LoomSpan(substring, Regular, false, true),
                    TextEntityTypeTextUrl url => new LoomSpan(substring, Regular, false, Link: url.Url),
                    _ => new LoomSpan(substring, Regular, false)
                });

                previous = entity.Offset + entity.Length;
            }

            if (text.Length > previous)
            {
                spans.Add(new LoomSpan(text.Substring(previous), Regular, false));
            }

            return spans;
        }
    }
}
