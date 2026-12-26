namespace CushtyUI.Hosting;

/// <summary>One element of a page as it was, with what is inside it.</summary>
internal sealed class PageElement
{
    // The most words two elements are compared by: enough to tell one row or card from another.
    private const int MostWords = 64;

    private PageElement(ElementInfo info, List<PageElement> children)
    {
        Info = info;
        Children = children;
        Given = info.KeyText;
        var content = new HashCode();
        content.Add(info.Kind);
        content.Add(info.Text);
        content.Add(info.Label);
        content.Add(Given);
        AddWords(info.Text);
        AddWords(info.Label);
        foreach (PageElement child in children)
        {
            content.Add(child.Content);
            Inside += 1 + child.Inside;
            Words.UnionWith(child.Words.Take(MostWords - Math.Min(MostWords, Words.Count)));
        }

        Content = content.ToHashCode();
    }

    public ElementInfo Info { get; }
    public List<PageElement> Children { get; }

    /// <summary>The id the app gave it, as shown, or empty.</summary>
    public string Given { get; }

    /// <summary>What it and all inside it are and say, wherever they sit: equal for the same element moved.</summary>
    public int Content { get; }

    /// <summary>How many elements are inside it.</summary>
    public int Inside { get; }

    /// <summary>The texts and names in it.</summary>
    public HashSet<string> Words { get; } = [];

    /// <summary>The page now, from <paramref name="id"/> down, or null when the window has none.</summary>
    public static PageElement? Of(IElementInspector tree, int id)
    {
        if (!tree.TryInspect(id, out ElementInfo info))
        {
            return null;
        }

        var children = new List<PageElement>();
        for (int child = tree.InspectFirstChild(id); child >= 0; child = tree.InspectNextSibling(child))
        {
            if (Of(tree, child) is { } inside)
            {
                children.Add(inside);
            }
        }

        return new PageElement(info, children);
    }

    /// <summary>
    /// How much this and <paramref name="other"/> look like the same element before and after an edit: 0 when they
    /// can't be. Never by the line that made them, as an edit moves every line below it.
    /// </summary>
    public float Likeness(PageElement other)
    {
        bool given = Given.Length > 0 || other.Given.Length > 0;
        if (Info.Kind != other.Info.Kind || (given && Given != other.Given))
        {
            return 0;
        }

        float like = given ? 4 : 1;
        if (Content == other.Content)
        {
            return like + 3;
        }

        int shared = Words.Count(other.Words.Contains);
        int most = Math.Max(Words.Count, other.Words.Count);
        // Two rows with nothing in common are two rows, but a text alone may just have been rewritten.
        if (shared == 0 && Math.Min(Words.Count, other.Words.Count) > 2 && !given)
        {
            return 0;
        }

        float member = Info.SourceMember == other.Info.SourceMember ? 0.5f : 0;
        return like + member + (most > 0 ? 2f * shared / most : 0);
    }

    private void AddWords(string? text)
    {
        if (text is { Length: > 0 } && Words.Count < MostWords)
        {
            Words.Add(text);
        }
    }
}
