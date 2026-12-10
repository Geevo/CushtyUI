// The rich editor's formatting toolbar and its link dialog, shared by the Rich editor and Editor pages: marks,
// blocks, indents, a link, clear formatting, undo and redo, each on the document the page gives it.

using GpuCs;
using GpuCs.Imaging;
using GpuCs.Text;
using GpuCs.UI;

/// <summary>A toolbar for the document <paramref name="document"/> gives as each press comes: a page with tabs gives
/// the open one.</summary>
public sealed partial class RichToolbar(GalleryApp app, Func<RichTextState> document) : UiView
{
    /// <summary>Each block kind's name, by its value: for a status line saying where the caret is.</summary>
    internal static readonly string[] BlockNames =
    [
        "Paragraph", "Bulleted list", "Numbered list", "Quote", "Code block", "Heading 1", "Heading 2", "Heading 3",
    ];

    private readonly GalleryApp _app = app;
    private readonly Func<RichTextState> _document = document;
    private readonly TextEditor _address = new();
    private LinkView? _link;

    /// <summary>Whether the link dialog is open; the page shows it with <c>Show(toolbar.Link)</c>.</summary>
    public bool LinkOpen { get; private set; }

    /// <summary>The link dialog, a view of its own: the page shows it where its dialogs go while
    /// <see cref="LinkOpen"/>.</summary>
    public UiView Link => _link ??= new LinkView(this);

    private RichTextState Document => _document();

    // Presses on the toolbar leave the focus in the editor, so its caret and selection stay where they are.
    protected override void Render()
    {
        RichTextState document = Document;
        RichBlock block = document.BlockAt(document.Caret);
        bool inLink = document.LinkAt(document.Caret) != null;
        bool canOutdent = block.IsList && block.Level > 0;
        bool canIndent = block.IsList && block.Level < RichTextState.MaxLevel;
        using (Row().Gap(2).ItemsCenter().WrapItems().KeepsFocus())
        {
            MarkTool(1, RichMark.Bold, Look.Bold, "Bold");
            MarkTool(2, RichMark.Italic, Look.Italic, "Italic");
            MarkTool(3, RichMark.Underline, Look.Underline, "Underline");
            MarkTool(4, RichMark.Strikethrough, Look.Strike, "Strikethrough");
            MarkTool(5, RichMark.Code, Look.CodeMark, "Code");
            ToolGap(6);
            BlockTool(7, Look.List, "Bulleted list", RichBlockKind.Bullet, block);
            BlockTool(8, Look.Numbered, "Numbered list", RichBlockKind.Numbered, block);
            BlockTool(9, Look.Quote, "Quote", RichBlockKind.Quote, block);
            BlockTool(10, Look.CodeBlock, "Code block", RichBlockKind.Code, block);
            Tool(11, Look.Outdent, "Outdent", OutdentCommand, false).Disabled(!canOutdent);
            Tool(12, Look.Indent, "Indent", IndentCommand, false).Disabled(!canIndent);
            ToolGap(13);
            Tool(14, Look.Link, inLink ? "Edit link" : "Link", OpenLinkCommand, inLink);
            Tool(15, Look.Eraser, "Clear formatting", ClearFormattingCommand, false);
            ToolGap(16);
            Tool(17, Look.Undo, "Undo", UndoCommand, false).Disabled(!document.CanUndo);
            Tool(18, Look.Redo, "Redo", RedoCommand, false).Disabled(!document.CanRedo);
        }
    }

    private void MarkTool(int key, RichMark mark, VectorPath icon, string name)
    {
        RichMarkState state = Document.MarkState(mark);
        bool on = state == RichMarkState.On;
        bool mixed = state == RichMarkState.Mixed;
        Element tool = Tool(key, icon, name, ToggleMarkCommand(mark), on, mixed);
        if (mixed)
        {
            tool.Checked(null);
        }
    }

    // A block's button, lit when the caret's block is that kind.
    private void BlockTool(int key, VectorPath icon, string name, RichBlockKind kind, RichBlock block) =>
        Tool(key, icon, name, ToggleBlockCommand(kind), block.Kind == kind);

    // A toolbar button: lit in the accent when on, a faint wash when only part of the selection has it.
    private Element Tool(
        int key, VectorPath icon, string name, Command click, bool on, bool mixed = false)
    {
        ColorF fill;
        ColorF iconColor;
        if (on)
        {
            fill = Colors.Accent.WithAlpha(Colors.IsDark ? 0.24f : 0.14f);
            iconColor = Colors.AccentText;
        }
        else if (mixed)
        {
            fill = Colors.Accent.WithAlpha(0.07f);
            iconColor = Colors.AccentText.WithAlpha(0.7f);
        }
        else
        {
            fill = ColorF.Transparent;
            iconColor = Colors.Text;
        }

        using (Container button = Column(id: key, role: Role.Button, label: name)
            .Size(34).Center()
            .Fill(fill).HoverFill(on ? fill : Colors.Hover).PressedFill(Colors.Pressed).Radius(8)
            .Tooltip(name).OnClick(click).Checked(on))
        {
            Icon(icon).Decorative().Size(18).TextColor(iconColor);
            return button;
        }
    }

    private void ToolGap(int key)
    {
        using (Column(id: key).Decorative().Pad(6, 0))
        {
            Box().Width(1).Height(20).Fill(Colors.Border);
        }
    }

    // The link dialog: the toolbar's address and commands, drawn where the page puts its dialogs.
    private sealed class LinkView(RichToolbar toolbar) : ComponentView
    {
        protected override void Render()
        {
            RichTextState document = toolbar.Document;
            bool editing = document.LinkAt(document.Caret) != null
                || document.LinkAt(document.SelectionStart) != null;
            string explanation;
            if (editing)
            {
                explanation = "The whole link changes, wherever the caret is in it.";
            }
            else if (document.HasSelection)
            {
                explanation = "The selected text links to this address.";
            }
            else
            {
                explanation = "The address goes in at the caret, as a link.";
            }

            using (Dialog().OnDismiss(toolbar.CancelLinkCommand).LabelledBy("gpu-cs.dialog.title"))
            {
                DialogTitle(editing ? "Edit the link" : "Add a link");
                Text(explanation).Muted().Wrap();
                TextField(toolbar._address, "https://", id: "address", label: "Address").FillWidth();
                bool empty = toolbar._address.Text.Trim().Length == 0;
                using (Row().Gap(8))
                {
                    if (editing)
                    {
                        Button("Remove", toolbar.RemoveLinkCommand).MinWidth(80);
                    }

                    Box().Grow();
                    Button("Cancel", toolbar.CancelLinkCommand).MinWidth(80);
                    Button(editing ? "Save" : "Add", toolbar.SaveLinkCommand, ButtonKind.Primary)
                        .MinWidth(80)
                        .Disabled(empty).Default();
                }
            }
        }
    }

    [Command]
    public void ToggleMark(RichMark mark) => Document.ToggleMark(mark);

    [Command]
    private void ToggleBlock(RichBlockKind kind) => Document.ToggleBlock(kind);

    [Command]
    private void Indent() => Document.Indent();

    [Command]
    private void Outdent() => Document.Outdent();

    [Command]
    public void ClearFormatting() => Document.ClearFormatting();

    [Command]
    public void Undo() => Document.Undo();

    [Command]
    public void Redo() => Document.Redo();

    // The editor's link key: Ctrl+click on a link, which a browser would open, or Ctrl+K, the link dialog.
    [Command]
    public void LinkKey()
    {
        RichTextState document = Document;
        if (document.LinkAction == RichLinkAction.Open && document.LinkClicked is { } address)
        {
            _app.Notices.Show($"Would open {address}", NoticeKind.Info);
            return;
        }

        OpenLink();
    }

    [Command]
    public void OpenLink()
    {
        RichTextState document = Document;
        LinkOpen = true;
        string address = document.LinkAt(document.Caret)
            ?? document.LinkAt(document.SelectionStart)
            ?? "https://";
        _address.SetText(address);
        _address.SelectAll();
    }

    [Command]
    private void SaveLink()
    {
        Document.SetLink(_address.Text.Trim().ToString());
        LinkOpen = false;
    }

    [Command]
    private void RemoveLink()
    {
        Document.SetLink(null);
        LinkOpen = false;
    }

    [Command]
    private void CancelLink() => LinkOpen = false;
}
