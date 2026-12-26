using System.Globalization;
using System.Numerics;
using CushtyUI.Platform;

namespace CushtyUI.Hosting.Filming;

/// <summary>The mouse and keyboard as a person works them, taking time on the host's clock, for a film.</summary>
internal sealed class Hand(HeadlessHost host)
{
    private const double PressSeconds = 0.09;
    private const double LetterSeconds = 0.065;

    /// <summary>Takes the pointer to a point, from below the window if it hasn't been in it yet.</summary>
    public void MoveTo(float x, float y, double? over = null, KeyModifiers modifiers = KeyModifiers.None)
    {
        const float Below = 40;
        const float Bow = 0.04f; // how far off the straight line a wrist turns the way there, of its length
        var to = new Vector2(x, y);
        Vector2 from = host.PointerSeen ? host.Pointer : new Vector2(host.Ui.Width / 2, host.Ui.Height + Below);
        Vector2 way = to - from;
        double seconds = over ?? SecondsFor(way.Length());
        var aside = new Vector2(way.Y, -way.X);
        double start = host.Now;
        for (double passed = host.FrameSeconds; passed < seconds; passed += host.FrameSeconds)
        {
            float along = Ease.InOut((float)(passed / seconds));
            Vector2 at = from + (way * along) + (aside * Bow * MathF.Sin(MathF.PI * along));
            host.PostMove(at.X, at.Y, modifiers);
            host.StepTo(start + passed);
        }

        host.PostMove(x, y, modifiers);
        host.StepTo(Math.Max(host.Now, start + seconds));
        host.Pump();
    }

    /// <summary>The time a button stays down in a click, or before a drag sets off.</summary>
    public void HoldButton() => host.Advance(PressSeconds);

    /// <summary>Types a letter at a time, an accented one or an emoji whole.</summary>
    public void Type(ReadOnlySpan<char> text, double? over = null)
    {
        string typed = text.ToString();
        int[] letters = StringInfo.ParseCombiningCharacters(typed);
        double each = over / Math.Max(1, letters.Length) ?? LetterSeconds;
        for (int letter = 0; letter < letters.Length; letter++)
        {
            int end = letter + 1 < letters.Length ? letters[letter + 1] : typed.Length;
            host.TypeAtOnce(typed.AsSpan(letters[letter]..end));
            host.Advance(each);
        }
    }

    // A far target takes longer, but not in proportion.
    private static double SecondsFor(float distance)
    {
        const double Least = 0.25, Most = 0.9, PixelsPerSecond = 1600;
        return distance < 1 ? 0 : Math.Min(Most, Least + (distance / PixelsPerSecond));
    }
}
