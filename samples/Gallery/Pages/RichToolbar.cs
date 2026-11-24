// The rich editor's formatting toolbar and its link dialog, shared by the Rich editor and Editor pages: marks,
// blocks, indents, a link, clear formatting, undo and redo, each on the document the page gives it.

using GpuCs;
using GpuCs.Desktop;
using GpuCs.Imaging;
using GpuCs.Text;
using GpuCs.UI;

/// <summary>A toolbar for the document <paramref name="document"/> gives as each press comes: a page with tabs gives
/// the open one.</summary>
public sealed partial class RichToolbar(GalleryApp app, Func<RichTextState> document)
{
    /// <summary>Each block kind's name, by its value: for a status line saying where the caret is.</summary>
    internal static readonly string[] BlockNames =
    [
        "Paragraph", "Bulleted list", "Numbered list", "Quote", "Code block", "Heading 1", "Heading 2", "Heading 3",
    ];

    private readonly GalleryApp _app = app;
    private readonly Func<RichTextState> _document = document;
    private readonly TextEditor _address = new();

    /// <summary>Whether the link dialog is open; the page shows it with <see cref="LinkDialog"/>.</summary>
    public bool LinkOpen { get; private set; }

    private RichTextState Document => _document();

    // Presses on the toolbar leave the focus in the editor, so its caret and selection stay where they are.
    public void Render(Ui<Command> ui)
    {
        RichTextState document = Document;
        RichBlock block = document.BlockAt(document.Caret);
        bool inLink = document.LinkAt(document.Caret) != null;
        bool canOutdent = block.IsList && block.Level > 0;
        bool canIndent = block.IsList && block.Level < RichTextState.MaxLevel;
        using (ui.Row(key: 1, gap: 2, alignItems: Align.Center, wrapItems: true).KeepsFocus())
        {
            MarkTool(ui, 1, RichMark.Bold, Look.Bold, "Bold");
            MarkTool(ui, 2, RichMark.Italic, Look.Italic, "Italic");
            MarkTool(ui, 3, RichMark.Underline, Look.Underline, "Underline");
            MarkTool(ui, 4, RichMark.Strikethrough, Look.Strike, "Strikethrough");
            MarkTool(ui, 5, RichMark.Code, Look.CodeMark, "Code");
            ToolGap(ui, 6);
            BlockTool(ui, 7, Look.List, "Bulleted list", RichBlockKind.Bullet, block);
            BlockTool(ui, 8, Look.Numbered, "Numbered list", RichBlockKind.Numbered, block);
            BlockTool(ui, 9, Look.Quote, "Quote", RichBlockKind.Quote, block);
            BlockTool(ui, 10, Look.CodeBlock, "Code block", RichBlockKind.Code, block);
            Tool(ui, 11, Look.Outdent, "Outdent", OutdentCommand, false).Disabled(!canOutdent);
            Tool(ui, 12, Look.Indent, "Indent", IndentCommand, false).Disabled(!canIndent);
            ToolGap(ui, 13);
            Tool(ui, 14, Look.Link, inLink ? "Edit link" : "Link", OpenLinkCommand, inLink);
            Tool(ui, 15, Look.Eraser, "Clear formatting", ClearFormattingCommand, false);
            ToolGap(ui, 16);
            Tool(ui, 17, Look.Undo, "Undo", UndoCommand, false).Disabled(!document.CanUndo);
            Tool(ui, 18, Look.Redo, "Redo", RedoCommand, false).Disabled(!document.CanRedo);
        }
    }

    private void MarkTool(Ui<Command> ui, int key, RichMark mark, VectorPath icon, string name)
    {
        RichMarkState state = Document.MarkState(mark);
        bool on = state == RichMarkState.On;
        bool mixed = state == RichMarkState.Mixed;
        Element<Command> tool = Tool(ui, key, icon, name, ToggleMarkCommand(mark), on, mixed);
        if (mixed)
        {
            tool.Checked(null);
        }
    }

    // A block's button, lit when the caret's block is that kind.
    private void BlockTool(
        Ui<Command> ui, int key, VectorPath icon, string name, RichBlockKind kind, RichBlock block) =>
        Tool(ui, key, icon, name, ToggleBlockCommand(kind), block.Kind == kind);

    // A toolbar button: lit in the accent when on, a faint wash when only part of the selection has it.
    private static Element<Command> Tool(
        Ui<Command> ui, int key, VectorPath icon, string name, Command click, bool on, bool mixed = false)
    {
        Theme theme = ui.Theme;
        ColorF fill;
        ColorF iconColor;
        if (on)
        {
            fill = theme.Accent.WithAlpha(theme.IsDark ? 0.24f : 0.14f);
            iconColor = theme.AccentText;
        }
        else if (mixed)
        {
            fill = theme.Accent.WithAlpha(0.07f);
            iconColor = theme.AccentText.WithAlpha(0.7f);
        }
        else
        {
            fill = ColorF.Transparent;
            iconColor = theme.Text;
        }

        using (Element<Command> button = ui.Column(
            key: key,
            role: Role.Button,
            label: name,
            tooltip: name,
            size: 34,
            center: true,
            radius: 8,
            fill: fill,
            hoverFill: on ? fill : theme.Hover,
            pressedFill: theme.Pressed,
            onClick: click).Checked(on))
        {
            ui.Icon(icon, key: 1, role: Role.Decoration, size: 18, textColor: iconColor);
            return button;
        }
    }

    private static void ToolGap(Ui<Command> ui, int key)
    {
        using (ui.Column(key: key, role: Role.Decoration, padding: (6, 0)))
        {
            ui.Box(key: 1, width: 1, height: 20, fill: ui.Theme.Border);
        }
    }

    public void LinkDialog(Ui<Command> ui)
    {
        Theme theme = ui.Theme;
        RichTextState document = Document;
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

        using (ui.Dialog(key: 901, onDismiss: CancelLinkCommand).LabelledBy("gpu-cs.dialog.title"))
        {
            ui.DialogTitle(editing ? "Edit the link" : "Add a link");
            ui.Text(explanation, key: 2, wrap: true, textColor: theme.MutedText);
            ui.TextField(_address, "https://", key: "address", label: "Address", fillWidth: true);
            bool empty = _address.Text.Trim().Length == 0;
            using (ui.Row(key: 5, gap: 8))
            {
                if (editing)
                {
                    ui.Button(RemoveLinkCommand, "Remove", key: 1, minWidth: 80);
                }

                ui.Box(key: 2, grow: true);
                ui.Button(CancelLinkCommand, "Cancel", key: 3, minWidth: 80);
                ui.Button(
                    SaveLinkCommand,
                    editing ? "Save" : "Add",
                    ButtonKind.Primary,
                    key: 4,
                    minWidth: 80,
                    disabled: empty).Default();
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
            _app.Toasts.Show($"Would open {address}", NoticeKind.Info);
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
