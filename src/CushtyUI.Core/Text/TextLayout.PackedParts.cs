using CushtyUI.Diagnostics;

namespace CushtyUI.Text;

// A text of millions of characters takes a second or more to shape on one core, and a window opened on one shows
// nothing until it's done. Paragraphs are shaped apart from one another, so each core takes a part of them.
public sealed partial class TextLayout
{
    /// <summary>The least a core is given: a shaper made for fewer characters saves little.</summary>
    internal const int CharactersAPart = 1 << 18;

    // Whole paragraphs of the text, and the layout and shaper that pack them.
    private sealed class PackedPart(int start, int end, TextLayout layout, ITextShaper shaper)
    {
        public readonly int Start = start, End = end; // the newline between it and the next is in neither
        public readonly TextLayout Layout = layout;
        public bool Fits;

        public void Pack()
        {
            Layout.StartShaping(shaper);
            Fits = Layout.PackParagraphs(shaper, Start, End, 0);
        }
    }

    // Shapes and packs the whole text as PackParagraphs does, shared between the cores when it's long.
    private bool PackAll(ITextShaper shaper)
    {
        int cores = Math.Min(_textLength / CharactersAPart, Environment.ProcessorCount);
        if (cores < 2 || OperatingSystem.IsBrowser())
        {
            return PackParagraphs(shaper, 0, _textLength, 0);
        }

        shaper.FindFonts(Text, Style.Font);
        var shapers = new List<ITextShaper>(cores);
        try
        {
            List<PackedPart>? parts = PartsFor(shaper, cores, shapers);
            if (parts == null)
            {
                return PackParagraphs(shaper, 0, _textLength, 0);
            }

            SharedWork.Run(parts.Count, part => parts[part].Pack());
            return Join(parts);
        }
        finally
        {
            foreach (ITextShaper own in shapers)
            {
                (own as IDisposable)?.Dispose();
            }
        }
    }

    // About as many characters in each part, a layout for each that writes into this one's characters and paragraphs.
    // Null when the shaper has none to give another thread.
    private List<PackedPart>? PartsFor(ITextShaper shaper, int count, List<ITextShaper> shapers)
    {
        var parts = new List<PackedPart>(count);
        int start = 0;
        int paragraph = 0;
        for (int part = 1; part <= count && start <= _textLength; part++)
        {
            int about = Math.Max(start, (int)((long)_textLength * part / count));
            int newline = Text[about..].IndexOf('\n');
            int end = newline < 0 ? _textLength : about + newline;
            if (shaper.ForAnotherThread() is not { } own)
            {
                return null;
            }

            shapers.Add(own);
            var layout = new TextLayout
            {
                Style = Style,
                _text = _text,
                _textLength = _textLength,
                _paragraphs = _paragraphs,
                _paragraphCount = paragraph,
                _packed = new PackedText { Characters = _packed!.Characters },
            };
            parts.Add(new PackedPart(start, end, layout, own));
            paragraph += Text[start..end].Count('\n') + 1;
            start = end + 1;
        }

        return parts;
    }

    // Takes what each part found, in the text's order, as if one had followed the other. False when one doesn't fit,
    // or all their widths together don't.
    private bool Join(List<PackedPart> parts)
    {
        int glyphs = 0;
        foreach (PackedPart part in parts)
        {
            TextLayout layout = part.Layout;
            if (!part.Fits || !TakeWidths(part))
            {
                return false;
            }

            for (int slot = 1; slot < layout._slotCount; slot++)
            {
                Slot(layout._slots[slot].Font, layout._slots[slot].Size);
            }

            if (_tabFont < 0) // the lines are broken here, at tab stops only a part with a tab has measured
            {
                (_tabFont, _tabSize, _tabSpace) = (layout._tabFont, layout._tabSize, layout._tabSpace);
            }

            foreach (ref Paragraph paragraph in _paragraphs.AsSpan(_paragraphCount..layout._paragraphCount))
            {
                paragraph.Start = glyphs;
                glyphs += paragraph.Count;
            }

            _paragraphCount = layout._paragraphCount;
            ShapedLast += layout.ShapedLast;
            MaxContentWidth = MathF.Max(MaxContentWidth, layout.MaxContentWidth);
        }

        return true;
    }

    // A part numbers the widths of its glyphs as it meets them: its characters take the numbers they have here.
    private bool TakeWidths(PackedPart part)
    {
        PackedText packed = _packed!;
        PackedText own = part.Layout._packed!;
        var numbers = new ushort[own.GlyphsCount];
        numbers[TabWidth] = TabWidth;
        bool same = true;
        for (int width = TabWidth + 1; width < own.GlyphsCount; width++)
        {
            numbers[width] = (ushort)packed.Find(in own.Glyphs[width]);
            same &= numbers[width] == width;
            if (numbers[width] == 0)
            {
                return false;
            }
        }

        if (same)
        {
            return true;
        }

        foreach (ref ushort character in packed.Characters.AsSpan(part.Start..part.End))
        {
            character = (ushort)((character & MayBreak) | numbers[character & WidthOf]);
        }

        return true;
    }
}
