#!/usr/bin/env python3
"""Writes src/GpuCs/UI/Ui.Settings.g.cs: each element call with its settings as named arguments.

`ui.Row(gap: 10, fill: theme.Surface)` is the same as `ui.Row().Gap(10).Fill(theme.Surface)`. The calls are written
once here, the settings once, and every call gets every setting, so they can't drift apart. A container (a Row, a
Card) opens as it's made and `using` closes it. Run it after changing a list below:

    python3 eng/ui-settings.py
"""

import re
import pathlib

# A setting: its name, its type, and what it does to the element `element` when given.
# A bool is given when true; anything else when it has a value.
SETTINGS = [
    ("key", "ElementKey?", "element.SetKey(key.Value.Value)"),
    ("role", "Role?", "element.Role(role.Value)"),
    ("label", "string?", "element.Label(label)"),
    ("tooltip", "string?", "element.Tooltip(tooltip)"),
    ("width", "Length?", "element.Width(width.Value)"),
    ("height", "Length?", "element.Height(height.Value)"),
    ("size", "Length?", "element.Size(size.Value, size.Value)"),
    ("minWidth", "float?", "element.MinWidth(minWidth.Value)"),
    ("maxWidth", "float?", "element.MaxWidth(maxWidth.Value)"),
    ("minHeight", "float?", "element.MinHeight(minHeight.Value)"),
    ("maxHeight", "float?", "element.MaxHeight(maxHeight.Value)"),
    ("maxWidthOfParent", "float?", "element.MaxWidthOfParent(maxWidthOfParent.Value)"),
    ("maxHeightOfParent", "float?", "element.MaxHeightOfParent(maxHeightOfParent.Value)"),
    ("fillWidth", "bool", "element.FillWidth()"),
    ("fillHeight", "bool", "element.FillHeight()"),
    ("grow", "bool", "element.Grow()"),
    ("share", "bool", "element.Share()"),
    ("shrink", "bool?", "element.Shrink(shrink.Value)"),
    ("padding", "Edges?", "element.Padding(padding.Value)"),
    ("margin", "Edges?", "element.Margin(margin.Value)"),
    ("gap", "float?", "element.Gap(gap.Value)"),
    ("alignItems", "Align?", "element.AlignItems(alignItems.Value)"),
    ("justify", "Justify?", "element.Justify(justify.Value)"),
    ("alignSelf", "Align?", "element.AlignSelf(alignSelf.Value)"),
    ("center", "bool", "element.Center()"),
    ("wrapItems", "bool", "element.WrapItems()"),
    ("columns", "int?", "element.Columns(columns.Value)"),
    ("absolute", "(float X, float Y)?", "element.Absolute(absolute.Value.X, absolute.Value.Y)"),
    ("pin", "PinPosition?", "element.Pin(pin.Value.X, pin.Value.Y, pin.Value.Dx, pin.Value.Dy)"),
    ("fill", "ColorF?", "element.Fill(fill.Value)"),
    ("gradient", "GradientFill?", "element.Gradient(gradient.Value)"),
    ("hoverFill", "ColorF?", "element.HoverFill(hoverFill.Value)"),
    ("pressedFill", "ColorF?", "element.PressedFill(pressedFill.Value)"),
    ("radius", "float?", "element.Radius(radius.Value)"),
    ("border", "Outline?", "element.Border(border.Value.Widths, border.Value.Color)"),
    ("shadow", "BoxShadow?", "element.Shadow(shadow.Value)"),
    ("clip", "bool", "element.Clip()"),
    ("opacity", "float?", "element.Opacity(opacity.Value)"),
    ("showOnHover", "bool", "element.ShowOnHover()"),
    ("hideOnHover", "bool", "element.HideOnHover()"),
    ("focusRing", "bool?", "element.FocusRing(focusRing.Value)"),
    ("morph", "ElementKey?", "element.SetMorph(morph.Value.Value)"),
    ("scroll", "ScrollMode?", "element.Scroll(scroll.Value)"),
    ("scrollsItself", "ScrollMode?", "element.ScrollsItself(scrollsItself.Value)"),
    ("scrollbars", "bool", "element.Scrollbars()"),
    ("stickToEnd", "bool", "element.StickToEnd()"),
    ("transition", "Transition?", "element.Transition(transition.Value)"),
    ("animate", "SpringSpec?", "element.Animate(animate.Value)"),
    ("fontSize", "float?", "element.FontSize(fontSize.Value)"),
    ("font", "FontId?", "element.Font(font.Value)"),
    ("bold", "bool", "element.Bold()"),
    ("textColor", "ColorF?", "element.TextColor(textColor.Value)"),
    ("wrap", "bool", "element.Wrap()"),
    ("ellipsis", "bool", "element.Ellipsis()"),
    ("ellipsisAt", "EllipsisAt?", "element.Ellipsis(ellipsisAt.Value)"),
    ("tabSize", "int?", "element.TabSize(tabSize.Value)"),
    ("lineHeight", "float?", "element.LineHeight(lineHeight.Value)"),
    ("letterSpacing", "float?", "element.LetterSpacing(letterSpacing.Value)"),
    ("textAlign", "TextAlign?", "element.TextAlign(textAlign.Value)"),
    ("onClick", "TMsg?", "element.OnClick(onClick.Value)"),
    ("onChange", "TMsg?", "element.OnChange(onChange.Value)"),
    ("onDismiss", "TMsg?", "element.OnDismiss(onDismiss.Value)"),
    ("onDoubleClick", "TMsg?", "element.OnDoubleClick(onDoubleClick.Value)"),
    ("onFocusChange", "TMsg?", "element.OnFocusChange(onFocusChange.Value)"),
    ("onFileDrop", "TMsg?", "element.OnFileDrop(onFileDrop.Value)"),
    ("onDrag", "(PointerDrag Drag, TMsg Moved)?", "element.OnDrag(onDrag.Value.Drag, onDrag.Value.Moved)"),
    ("cursor", "PointerCursor?", "element.Cursor(cursor.Value)"),
    ("hitTest", "bool?", "element.HitTest(hitTest.Value)"),
    ("windowDrag", "bool", "element.WindowDrag()"),
    ("error", "string?", "element.Error(error)"),
    ("disabled", "bool", "element.Disabled()"),
    ("busy", "bool", "element.Busy()"),
]

# An element call: its name, its own parameters (declaration, then how they're passed on), whether it opens, and
# the attributes its first parameter carries. Each one's body is the method named <Name>Core.
# Calls that key their element themselves, so GPUCS004 doesn't ask for a key in a loop.
KEYED = {"TableRow"}
# Calls that take only what the element is (its key, role and name): how it's laid out and looks is chained after
# it, `ui.Row(key: id).Gap(8).Fill(theme.Surface)`.
SLIM = {"Row", "Column", "Box"}
IDENTITY = ("key", "role", "label")

CALLS = [
    ("Box", "", "", False),
    ("Row", "", "", True),
    ("Column", "", "", True),
    ("Card", "Axis direction = Axis.Column", "direction", True),
    ("Tabs", "TabLook look = TabLook.Underline", "look", True),
    ("TabPanel", "", "", True),
    ("ActionBar", "TransitionEdge edge = TransitionEdge.Bottom", "edge", True),
    ("Segmented", "", "", True),
    ("Text", "string text", "text", False),
    ("Text", "ReadOnlySpan<char> text", "text", False),
    ("Text", '[InterpolatedStringHandlerArgument("")] ref UiTextHandler<TMsg> text', "ref text", False),
    ("Text", 'IFormatProvider? provider, [InterpolatedStringHandlerArgument("", "provider")] ref UiTextHandler<TMsg> text',
     "provider, ref text", False),
    ("Icon", "GpuCs.Imaging.VectorPath path", "path", False),
    ("Button", "TMsg click, ReadOnlySpan<char> label, ButtonKind kind = ButtonKind.Standard", "click, label, kind", False),
    ("Button",
     "TMsg click, GpuCs.Imaging.VectorPath icon, ReadOnlySpan<char> label = default, ButtonKind kind = ButtonKind.Standard",
     "click, icon, label, kind", False),
    ("Tab", "bool selected, TMsg select, ReadOnlySpan<char> label, GpuCs.Imaging.VectorPath? icon = null",
     "selected, select, label, icon", False),
    ("Segment", "bool selected, TMsg select, ReadOnlySpan<char> label", "selected, select, label", False),
    ("Switch", "bool on, TMsg toggle, ReadOnlySpan<char> text = default, SwitchStyle? style = null", "on, toggle, text, style", False),
    ("TextField", "TextEditor editor, string? placeholder = null", "editor, placeholder", False),
    ("PasswordField", "TextEditor editor, string? placeholder = null", "editor, placeholder", False),
    ("PasswordField", "TextEditor editor, string? placeholder, bool revealed, TMsg toggleReveal",
     "editor, placeholder, revealed, toggleReveal", False),
    ("NumberField", "NumberState state, TMsg changed", "state, changed", False),
    ("DateField", "DateState state, TMsg changed", "state, changed", False),
    ("ColorField", "ColorState state, TMsg changed", "state, changed", False),
    ("Grid", "", "", True),
    ("Paragraph", "", "", True),
    ("Paragraph", "StyledText text, ReadOnlySpan<SpanLook> looks", "text, looks", False,
     "StyledSpans(element, text, looks)"),
    ("Span", "string text", "text", False),
    ("Span", "ReadOnlySpan<char> text", "text", False),
    ("Span", '[InterpolatedStringHandlerArgument("")] ref UiTextHandler<TMsg> text', "ref text", False),
    ("Spacer", "float weight = 1", "weight", False),
    ("Image", "ImageSource source", "source", False),
    ("Plot", "PlotSeries series, float lineWidth = 2, float area = 0", "series, lineWidth, area", False),
    ("Progress", "float fraction", "fraction", False),
    ("Progress", "", "", False),
    ("ProgressRing", "float fraction, float thickness = 10, ColorF? from = null, ColorF? to = null",
     "fraction, thickness, from, to", True),
    ("Spinner", "", "", False),
    ("Skeleton", "", "", False),
    ("Badge", "ReadOnlySpan<char> text, NoticeKind kind = NoticeKind.Info", "text, kind", False),
    ("Banner", "NoticeKind kind, ReadOnlySpan<char> text", "kind, text", False),
    ("Banner", "NoticeKind kind, ReadOnlySpan<char> text, TMsg close", "kind, text, close", False),
    ("Banner", "NoticeKind kind", "kind", False),
    ("Banner", "NoticeKind kind, TMsg close", "kind, close", False),
    ("Checkbox", "bool isChecked, TMsg toggle, ReadOnlySpan<char> label = default", "isChecked, toggle, label", False),
    ("RadioGroup", "", "", True),
    ("Radio", "bool selected, TMsg select, ReadOnlySpan<char> label = default", "selected, select, label", False),
    ("Slider", "SliderState state, TMsg changed", "state, changed", False),
    ("Select", "SelectState state, SelectOption[] options, TMsg changed", "state, options, changed", False),
    ("ComboBox",
     "ComboState state, IReadOnlyList<string> suggestions, TMsg changed, string? placeholder = null, "
     + "IReadOnlyList<string>? descriptions = null",
     "state, suggestions, changed, placeholder, descriptions", False),
    ("Chip", "string label", "label", False),
    ("Chip", "string label, TMsg remove", "label, remove", False),
    ("ChipField", "ChipState state, IReadOnlyList<string> suggestions, TMsg changed, string? placeholder = null",
     "state, suggestions, changed, placeholder", False),
    ("RichTextEditor", "RichTextState state, TMsg changed, RichTextStyle style = default, string? placeholder = null",
     "state, changed, style, placeholder", False),
    ("RichTextEditor",
     "RichTextState state, TMsg changed, TMsg link, RichTextStyle style = default, string? placeholder = null",
     "state, changed, link, style, placeholder", False),
    ("RichText", "RichTextState state, RichTextStyle style = default", "state, style", False),
    ("RichText", "RichTextState state, TMsg link, RichTextStyle style = default", "state, link, style", False),
    ("Markdown", "MarkdownDocument document, RichTextStyle style = default", "document, style", False),
    ("Markdown", "MarkdownDocument document, TMsg link, RichTextStyle style = default", "document, link, style",
     False),
    ("CodeBlock", "string code, string language = \"\", RichTextStyle style = default", "code, language, style", False),
    ("MarkdownTable", "MarkdownTable table, RichTextStyle style = default", "table, style", False),
    ("MarkdownTable", "MarkdownTable table, TMsg link, RichTextStyle style = default", "table, link, style", False),
    ("Terminal",
     "TerminalBuffer buffer, TerminalColors colors, FontId font, FontId bold, float fontSize = 13, bool cursor = true",
     "buffer, colors, font, bold, fontSize, cursor", False),
    ("TreeView", "TreeState state, TreeRow[] rows, int count, TMsg changed", "state, rows, count, changed", False),
    ("Table", "TableState state, int count, TMsg changed", "state, count, changed", True),
    ("TableRow", "TableState state, int row", "state, row", True),
    ("Split", "SplitState state, TMsg changed", "state, changed", True),
    ("Expander", "bool open, TMsg toggle, ReadOnlySpan<char> title", "open, toggle, title", True),
    ("Accordion", "", "", True),
    ("Toasts", "ToastState state, TMsg changed", "state, changed", False),
    ("Popup", "PopupPlacement placement = PopupPlacement.Below", "placement", True),
    ("ContextMenu", "", "", True),
    ("Dialog", "", "", True),
    ("DialogTitle", "ReadOnlySpan<char> title", "title", False),
    ("DragPreview", "", "", True),
    ("DropGap", "", "", False),
    ("MenuBar", "", "", True),
    ("MenuTitle", "bool open, TMsg toggle, ReadOnlySpan<char> label", "open, toggle, label", True),
    ("Menu", "PopupPlacement placement = PopupPlacement.Below", "placement", True),
    ("MenuItem",
     "TMsg click, ReadOnlySpan<char> label, KeyChord shortcut = default, GpuCs.Imaging.VectorPath? icon = null",
     "click, label, shortcut, icon", False),
    ("MenuCheck",
     "bool isChecked, TMsg toggle, ReadOnlySpan<char> label, KeyChord shortcut = default, "
     "GpuCs.Imaging.VectorPath? icon = null",
     "isChecked, toggle, label, shortcut, icon", False),
    ("MenuHeading", "ReadOnlySpan<char> heading", "heading", False),
    ("MenuSeparator", "", "", False),
    ("SubMenu", "bool open, TMsg toggle, ReadOnlySpan<char> label, GpuCs.Imaging.VectorPath? icon = null",
     "open, toggle, label, icon", True),
    ("TitleBar", "", "", True),
    ("ListBox", "", "", True),
    ("ListItem", "bool selected, TMsg select", "selected, select", True),
    ("Field", "string label, string? error = null, string? hint = null", "label, error, hint", True),
    ("MessageBox", "ReadOnlySpan<char> title, ReadOnlySpan<char> text, TMsg ok", "title, text, ok", False),
    ("Confirm",
     "ReadOnlySpan<char> title, ReadOnlySpan<char> text, ReadOnlySpan<char> confirmLabel, TMsg confirm, TMsg cancel, "
     "ButtonKind kind = ButtonKind.Primary",
     "title, text, confirmLabel, confirm, cancel, kind", False),
]

# Controls that keep their own value (a NumberState, a SliderState, a SplitState, a TableState's sort and
# selection) and so need no command to work: in an app whose
# messages are commands they can be given none, `ui.DateField(holiday, label: "Holiday from")`, and the window renders
# again when they change, as after any command. The default command does nothing, so leaving it out has no other
# effect. An app with messages of its own still passes one, as its default message may be a real one.
QUIET = [
    ("NumberField", "NumberState state", "state"),
    ("DateField", "DateState state", "state"),
    ("ColorField", "ColorState state", "state"),
    ("Slider", "SliderState state", "state"),
    ("Select", "SelectState state, SelectOption[] options", "state, options"),
    ("Split", "SplitState state", "state"),
    ("Table", "TableState state, int count", "state, count"),
]

CALLER = ('[CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0, '
          '[CallerMemberName] string callerMember = ""')
# The same, a parameter a line, for QuietFields, whose lines would run past 120 columns.
CALLER_PARTS = ['[CallerFilePath] string callerFile = ""', '[CallerLineNumber] int callerLine = 0',
                '[CallerMemberName] string callerMember = ""']


def core_cref(name, declaration):
    """The cref of a call's Core method, whose docs the generated call shows."""
    types = []
    for part in split_parameters(declaration):
        part = re.sub(r"^\s*\[[^\]]*\]\s*", "", part).split("=")[0].strip()
        type_ = part.rsplit(None, 1)[0].replace("<", "{").replace(">", "}")
        types.append(type_)
    types += ["string", "int", "string"]
    return f"{name}Core({', '.join(types)})"


def own_names(declaration):
    names = set()
    for part in declaration.split(","):
        part = part.split("=")[0].strip()
        if part:
            names.add(part.split()[-1])
    return names


def split_parameters(declaration):
    """A declaration's parameters, split at the commas between them (not those inside <>, () or [])."""
    depth = 0
    part = ""
    parts = []
    for ch in declaration:
        if ch in "<([":
            depth += 1
        elif ch in ">)]":
            depth -= 1
        if ch == "," and depth == 0:
            parts.append(part.strip())
            part = ""
        else:
            part += ch
    if part.strip():
        parts.append(part.strip())
    return parts


def packed(items, indent, end, width=120):
    """Items joined with commas, as many to a line as fit in the width, each line starting at the indent."""
    lines = []
    line = indent
    for index, item in enumerate(items):
        text = item + ("," if index < len(items) - 1 else end)
        if line != indent and len(line) + 1 + len(text) > width:
            lines.append(line)
            line = indent
        line += text if line == indent else " " + text
    lines.append(line)
    return "\n".join(lines)


def main():
    root = pathlib.Path(__file__).resolve().parent.parent
    out = []
    write = out.append
    write("// <auto-generated/> by eng/ui-settings.py: each element call with its settings as named arguments.")
    write("// Change the lists there and run it again, not this file.")
    write("#nullable enable")
    write("using System.Runtime.CompilerServices;")
    write("using GpuCs.Imaging;")
    write("using GpuCs.Motion;")
    write("using GpuCs.Platform;")
    write("using GpuCs.Text;")
    write("")
    write("namespace GpuCs.UI;")
    write("")
    write("public sealed partial class Ui<TMsg>")
    write("{")
    caller = split_parameters(CALLER)
    for name, declaration, forward, opens, *finish in CALLS:
        own = own_names(declaration)
        settings = [s for s in SETTINGS if s[0] not in own]
        if name in SLIM:
            settings = [s for s in settings if s[0] in IDENTITY]
        parameters = split_parameters(declaration)
        parameters += [f"{type_} {setting} = {'false' if type_ == 'bool' else 'null'}" for setting, type_, _ in settings]
        parameters += caller
        core_args = (forward + ", " if forward else "") + "callerFile, callerLine, callerMember"
        apply_args = ["element"] + [
            setting if setting not in own else ("false" if type_ == "bool" else "null")
            for setting, type_, _ in SETTINGS]
        # Kept to 120 columns: the file's own usings name VectorPath, and a call made once needs no parameter types.
        cref = core_cref(name, declaration)
        if len(cref) > 120 - len('    /// <inheritdoc cref=""/>'):
            cref = cref.replace("GpuCs.Imaging.", "")
        if len(cref) > 120 - len('    /// <inheritdoc cref=""/>') and [call[0] for call in CALLS].count(name) == 1:
            cref = f"{name}Core"
        write(f'    /// <inheritdoc cref="{cref}"/>')
        if name in KEYED:
            write("    [Keyed]")
        if opens:
            write("    [Opens]")
        write(f"    public Element<TMsg> {name}(")
        write("        " + ",\n        ".join(parameters) + ")")
        write("    {")
        core_call = f"        Element<TMsg> element = {name}Core({core_args});"
        if len(core_call) > 120:
            write(f"        Element<TMsg> element = {name}Core(")
            write(packed(split_parameters(core_args), "            ", ");"))
        else:
            write(core_call)
        if name in SLIM:
            for index, (setting, type_, action) in enumerate(settings):
                test = f"{setting} != null" if type_ == "string?" else f"{setting}.HasValue"
                write("")
                write(f"        if ({test})")
                write("        {")
                write(f"            {action};")
                write("        }")
            write("")
        else:
            write("        Apply(")
            write(packed(apply_args, "            ", ");"))
        if finish:
            write(f"        return {finish[0]};")
        else:
            write("        return Open(element);" if opens else "        return element;")
        write("    }")
        write("")
    write("    private static void Apply(")
    write("        Element<TMsg> element,")
    write("        " + ",\n        ".join(f"{type_} {setting}" for setting, type_, _ in SETTINGS) + ")")
    write("    {")
    for index, (setting, type_, action) in enumerate(SETTINGS):
        test = setting if type_ == "bool" else (f"{setting} != null" if type_ in ("string?",) else f"{setting}.HasValue")
        if index > 0:
            write("")
        write(f"        if ({test})")
        write("        {")
        write(f"            {action};")
        write("        }")
    write("    }")
    write("}")
    (root / "src/GpuCs/UI/Ui.Settings.g.cs").write_text("\n".join(out) + "\n")
    write_quiet(root)


def write_quiet(root):
    out = []
    w = out.append
    w("// <auto-generated/> by eng/ui-settings.py: the controls an app of commands can give no command.")
    w("// Change the lists there and run it again, not this file.")
    w("#nullable enable")
    w("using System.Runtime.CompilerServices;")
    w("using GpuCs.Motion;")
    w("using GpuCs.Platform;")
    w("using GpuCs.Text;")
    w("using GpuCs.UI;")
    w("")
    w("namespace GpuCs.Desktop;")
    w("")
    w("/// <summary>")
    w("/// A control that keeps its own value, given no command: the window renders again when it changes, as after any")
    w("/// command, and nothing else happens. Give it one, <c>ui.DateField(holiday, HolidayChangedCommand)</c>, to run")
    w("/// code of your own when it changes.")
    w("/// </summary>")
    w("public static class QuietFields")
    w("{")
    OPENING = {call[0] for call in CALLS if call[3]}
    for name, declaration, forward in QUIET:
        own = own_names(declaration)
        settings = [s for s in SETTINGS if s[0] not in own]
        parameters = ["this Ui<Command> ui", declaration]
        parameters += [f"{type_.replace('TMsg', 'Command')} {setting} = {'false' if type_ == 'bool' else 'null'}"
                       for setting, type_, _ in settings]
        parameters += CALLER_PARTS
        named = [f"{setting}: {setting}" for setting, _, _ in settings]
        named += ["callerFile: callerFile", "callerLine: callerLine", "callerMember: callerMember"]
        if name in OPENING:
            w("    [Opens]")
        w(f"    public static Element<Command> {name}(")
        w("        " + ",\n        ".join(parameters) + ")")
        w(f"        => ui.{name}(")
        w(f"            {forward},")
        w("            default(Command),")
        w("            " + ",\n            ".join(named) + ");")
        w("")
    w("}")
    (root / "src/GpuCs.Desktop/QuietFields.g.cs").write_text("\n".join(out) + "\n")


main()
