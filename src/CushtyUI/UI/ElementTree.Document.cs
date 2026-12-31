using System.Numerics;
using CushtyUI.Compositing;
using CushtyUI.Platform;
using CushtyUI.Text;

namespace CushtyUI;

// What the tree does for a text of several paragraphs edited as one, which Documents keeps: gives it the focus, tells
// the app what came of a press or a key, and reads it out. Messages go out through the field queue.
internal sealed partial class ElementTree<TMsg>
{
    private readonly NodeStore<TMsg> _linkMessages = new();    // a document's link message
    private readonly Documents _documents;
    private readonly Matches _matches;

    /// <summary>The focused document's state, or null.</summary>
    public DocumentState? FocusedDocument =>
        _focus.IsLive
        && !_nodes[_focus.Node].Disabled
        && _nodes[_focus.Node].Part == DocumentPart.Document
            ? _documents.At(_focus.Node)
            : null;

    /// <summary>
    /// What has the focus may take Tab for itself: a text of several lines, which may indent with it, or anything
    /// that binds it.
    /// </summary>
    public bool FocusKeepsTab =>
        FocusedDocument != null
        || FocusedEditor is { Multiline: true }
        || (_focus.IsLive && BindsChord(_focus.Node, Keys.Tab, KeyModifiers.None));

    /// <summary>A text field or document has the focus: text input runs and plain keys type.</summary>
    public bool TextFocused => FocusedEditor != null || FocusedDocument != null || TextHandler() >= 0;

    /// <summary>
    /// Text input should run: a field has the focus, or a list that finds its rows by typing, which takes letters but
    /// leaves plain keys (Delete, a letter shortcut) to the window.
    /// </summary>
    public bool WantsTextInput => TextFocused || TypingList() >= 0;

    // The focused element or the nearest around it with OnText, or -1.
    private int TextHandler()
    {
        for (int node = _focus.Node;
            node >= 0 && node < _nodes.HighWater && _nodes[node].Alive;
            node = _nodes[node].Parent)
        {
            if (_nodes[node].Disabled)
            {
                return -1;
            }

            if (_nodes[node].HasInput && _inputs[node].Text != null)
            {
                return node;
            }
        }

        return -1;
    }

    /// <summary>
    /// Committed text that no field took, for the focused element's <c>OnText</c> or the nearest one around it: the
    /// message to deliver, its <see cref="TextState"/> filled in. False when nothing focused takes text.
    /// </summary>
    public bool TryFocusedText(ReadOnlySpan<char> text, out TMsg message)
    {
        message = default;
        if (FocusedEditor != null || FocusedDocument != null || text.IsEmpty)
        {
            return false;
        }

        int node = TextHandler();
        if (node < 0)
        {
            return false;
        }

        _inputs[node].Text!.Set(text);
        message = _inputs[node].TextMessage;
        return true;
    }

    // Tells the app what came of input to document root.
    private void Tell(int root, DocumentNews news)
    {
        if ((news & DocumentNews.Linked) != 0)
        {
            QueueMessage(_linkMessages[root]);
        }

        if ((news & DocumentNews.Changed) != 0)
        {
            QueueMessage(_clicks[root]);
        }
        else if (root == _focus.Node)
        {
            PlaceAtCaret();
        }
    }

    /// <summary>
    /// Scrolls the document with this key (or the scroller around it) so block <paramref name="block"/> sits at
    /// the top, as far as the scroll goes: for an outline that jumps to a heading. False if there is no such block
    /// shown.
    /// </summary>
    public bool ScrollToBlock(ElementId key, int block, double now)
    {
        int root = WithKey(key.Value);
        if (root < 0 || _nodes[root].Part != DocumentPart.Document)
        {
            return false;
        }

        Now = now;
        return _documents.ScrollToBlock(root, block);
    }

    private bool DocumentPointerDown(
        int hit,
        float x,
        float y,
        int clicks,
        KeyModifiers modifiers,
        PresentationSnapshot? snapshot)
    {
        int root = _documents.Above(hit);
        if (root < 0)
        {
            return false;
        }

        _pageSelection.Clear();
        SetFocus(root, reveal: false);
        Tell(root, _documents.Press(root, x, y, clicks, modifiers, snapshot));
        return true;
    }

    private bool DocumentPointerMove(float x, float y, PresentationSnapshot? snapshot)
    {
        int root = _documents.Dragged;
        LastCommands = 0;
        if (!_documents.Drag(x, y, snapshot, focused: root == _focus.Node, out DocumentNews news))
        {
            return false;
        }

        Tell(root, news);
        return true;
    }

    private EditResult DocumentText(in PlatformEvent input)
    {
        int root = _focus.Node;
        DocumentAnswer answer = _documents.Type(root, in input);
        Tell(root, answer.News);
        return answer.Result;
    }

    private EditResult DocumentKey(in PlatformEvent input, ITextInputHost? host)
    {
        LastCommands = 0;
        int root = _focus.Node;
        DocumentAnswer answer = _documents.Key(root, in input, host);
        if (answer.News == DocumentNews.Left)
        {
            // Escape is the command it or what it's in binds it to, or closes the dialog or popup it is in.
            if (_popups.IsInTop(root)
                || TakesKey(root, input.Key)
                || BindsAround(root, input.Key, input.Modifiers))
            {
                return EditResult.None;
            }

            SetFocus(-1);
            return EditResult.Handled;
        }

        Tell(root, answer.News);
        return answer.Result;
    }

    // Accessibility ---------------------------------------------------------------------------------------

    /// <summary>The state of a live document, or null.</summary>
    public DocumentState? DocumentOf(int visualId)
    {
        int node = _nodes.OfVisual(visualId);
        bool isDocument = node >= 0
            && _nodes[node].Alive
            && !_nodes[node].Disabled
            && _nodes[node].Part == DocumentPart.Document;
        return isDocument ? _documents.At(node) : null;
    }

    /// <summary>
    /// After an assistive technology changed a document's text or selection: tell the app, move the caret.
    /// </summary>
    public void DocumentEdited(int visualId, bool changed)
    {
        int node = _nodes.OfVisual(visualId);
        if (node < 0 || _nodes[node].Part != DocumentPart.Document)
        {
            return;
        }

        if (changed)
        {
            QueueMessage(_clicks[node]);
        }

        if (_focus.Node == node)
        {
            _documents.Sync(node, focused: true);
        }
    }

    // Each link as a link under the editor, named by its text and carrying its address; its visual is the span
    // that starts it.
    private void DescribeDocumentLinks(
        int root,
        int self,
        int depth,
        List<SemanticNode> list,
        System.Text.StringBuilder name)
    {
        DocumentState document = _documents.At(root)!;
        for (int i = 0, length = document.Length; i < length; i++)
        {
            if ((document.MarksAt(i) & RichMark.Link) == 0)
            {
                continue;
            }

            (int start, int end) = document.LinkRange(i);
            int span = _documents.SpanAt(root, start);
            if (span >= 0)
            {
                list.Add(SemanticOf(span, self, depth, Role.Link, name, list) with
                {
                    Name = document.Text[start..end].ToString().Replace(DocumentState.LineBreak, ' '),
                    LinkStart = start,
                    LinkEnd = end,
                    Uri = document.LinkAt(start),
                });
            }

            i = Math.Max(i, end - 1);
        }
    }

    /// <summary>A screen reader's "jump" on a link in a document: as Ctrl+click on it.</summary>
    private bool TryActivateDocumentLink(int node, out bool deliver, out TMsg message)
    {
        deliver = false;
        message = default;
        int root = _documents.Above(node);
        if (root < 0 || !_nodes[node].IsSpan || !_documents.FollowSpan(root, node))
        {
            return false;
        }

        deliver = _nodes[root].HasLinkMessage;
        message = _linkMessages[root];
        return true;
    }
}
