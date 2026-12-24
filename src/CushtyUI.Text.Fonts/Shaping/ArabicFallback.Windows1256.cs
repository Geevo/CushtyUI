namespace CushtyUI.Text.Fonts;

internal static partial class ArabicFallback
{
    /// <summary>
    /// The lookups HarfBuzz built for Windows uses on a font that looks encoded in Windows-1256, its letters' glyphs
    /// at their code page positions (Follows HarfBuzz 14.1.0's src/hb-ot-shaper-arabic-win1256.hh, Old MIT License).
    /// </summary>
    private static class Windows1256
    {
        // The code page positions of the letters the font is recognised by.
        private const ushort AlefGlyph = 199;
        private const ushort LamGlyph = 225;
        private const ushort AlefMaksuraGlyph = 236;
        private const ushort YehGlyph = 237;
        private const ushort SukunGlyph = 250;

        private static ReadOnlySpan<ushort> InitialMedialFrom =>
            [198, 200, 201, 202, 203, 204, 205, 206, 211, 212, 213, 214, 223, 225, 227, 228, 236, 237];

        private static ReadOnlySpan<ushort> InitialMedialTo =>
            [162, 4, 5, 5, 6, 7, 9, 11, 13, 14, 15, 26, 140, 141, 142, 143, 154, 154];

        private static ReadOnlySpan<ushort> InitialOrMedialFrom => [218, 219, 221, 222, 229];

        private static ReadOnlySpan<ushort> InitialTo => [27, 30, 128, 131, 144];

        private static ReadOnlySpan<ushort> MedialTo => [28, 31, 129, 138, 149];

        private static ReadOnlySpan<ushort> FinalFrom =>
            [194, 195, 197, 198, 199, 201, 204, 205, 206, 218, 219, 229, 236, 237];

        private static ReadOnlySpan<ushort> FinalTo => [2, 1, 3, 181, 0, 159, 8, 10, 12, 29, 127, 152, 160, 156];

        private static ReadOnlySpan<ushort> LamAlefFrom => [165, 178, 180, 252];

        private static ReadOnlySpan<ushort> LamAlefTo => [170, 179, 185, 255];

        // Lam with each alef, and shadda with each vowel mark: the second glyph and the ligature.
        private static ReadOnlySpan<ushort> LamAlefSecond => [199, 195, 194, 197];

        private static ReadOnlySpan<ushort> LamAlefLigatures => [165, 178, 180, 252];

        private static ReadOnlySpan<ushort> ShaddaSecond => [243, 245, 246];

        private static ReadOnlySpan<ushort> ShaddaLigatures => [172, 173, 175];

        private const ushort Shadda = 248;

        // The lengths of the ligature lists, for the one count of their single sets.
        private const ushort LamAlefCount = 4;
        private const ushort ShaddaCount = 3;

        /// <summary>
        /// arabic_fallback_plan_init_win1256: the lookups of the manifest whose feature the plan has, rlig, init,
        /// medi, fina and rlig again, where the font's letters are where Windows-1256 puts them.
        /// </summary>
        public static ArabicFallbackPlan? Create(ShapePlan plan, ShapingFont font)
        {
            ReadOnlySpan<byte> data = font.Face.FileSpan;
            if (!(Maps(font, data, 0x0627, AlefGlyph) && Maps(font, data, 0x0644, LamGlyph) &&
                Maps(font, data, 0x0649, AlefMaksuraGlyph) && Maps(font, data, 0x064A, YehGlyph) &&
                Maps(font, data, 0x0652, SukunGlyph)))
            {
                return null;
            }

            ReadOnlySpan<uint> manifest = [RequiredLigaturesTag, InitialTag, MedialTag, FinalTag, RequiredLigaturesTag];
            var writer = new LookupListWriter(manifest.Length);
            var masks = new uint[manifest.Length];
            int count = 0;
            for (int i = 0; i < manifest.Length; i++)
            {
                uint mask = plan.Get1Mask(manifest[i]);
                if (mask == 0)
                {
                    continue;
                }

                masks[count++] = mask;
                WriteLookup(writer, i);
            }

            return count == 0 ? null : new ArabicFallbackPlan(masks.AsSpan(0, count).ToArray(), writer.Finish());
        }

        private static bool Maps(ShapingFont font, ReadOnlySpan<byte> data, uint letter, uint glyph)
        {
            return font.TryGetNominalGlyph(data, letter, out uint found) && found == glyph;
        }

        // The manifest's lookup `entry`, its subtables in its order.
        private static void WriteLookup(LookupListWriter writer, int entry)
        {
            switch (entry)
            {
                case 0:
                    {
                        int lookup = writer.BeginLookup(4, LookupFlags.IgnoreMarks, 1);
                        writer.Subtable(lookup, 0);
                        writer.LigatureSubtable([LamGlyph], [LamAlefCount], LamAlefLigatures, 1,
                            LamAlefSecond);
                        break;
                    }

                case 1:
                    {
                        int lookup = writer.BeginLookup(1, LookupFlags.IgnoreMarks, 2);
                        writer.Subtable(lookup, 0);
                        writer.SingleSubtable(InitialMedialFrom, InitialMedialTo);
                        writer.Subtable(lookup, 1);
                        writer.SingleSubtable(InitialOrMedialFrom, InitialTo);
                        break;
                    }

                case 2:
                    {
                        int lookup = writer.BeginLookup(1, LookupFlags.IgnoreMarks, 3);
                        writer.Subtable(lookup, 0);
                        writer.SingleSubtable(InitialMedialFrom, InitialMedialTo);
                        writer.Subtable(lookup, 1);
                        writer.SingleSubtable(InitialOrMedialFrom, MedialTo);
                        writer.Subtable(lookup, 2);
                        writer.SingleSubtable(LamAlefFrom, LamAlefTo);
                        break;
                    }

                case 3:
                    {
                        int lookup = writer.BeginLookup(1, LookupFlags.IgnoreMarks, 2);
                        writer.Subtable(lookup, 0);
                        writer.SingleSubtable(FinalFrom, FinalTo);
                        writer.Subtable(lookup, 1);
                        writer.SingleSubtable(LamAlefFrom, LamAlefTo);
                        break;
                    }

                default:
                    {
                        int lookup = writer.BeginLookup(4, 0, 1);
                        writer.Subtable(lookup, 0);
                        writer.LigatureSubtable([Shadda], [ShaddaCount], ShaddaLigatures, 1, ShaddaSecond);
                        break;
                    }
            }
        }
    }
}
