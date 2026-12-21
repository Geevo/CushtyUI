#!/usr/bin/env python3
"""Writes src/GpuCs.Primitives/UI/Ui.Settings.g.cs: each element call with what the element is as named arguments.

A call takes what the element is: its own content (a Text's text, a Button's command and label), and its id, role
and name, `ui.Button(SaveCommand, "Save", id: "save")`. How it's laid out, how it looks and what it does are chained after
it, `ui.Row(id: note.Id).Gap(10).Fill(theme.Surface)`. The calls are written once here, so their identity settings can't
drift apart. A container (a Row, a Card) opens as it's made and `using` closes it. Run it after changing a list below:

    python3 eng/ui-settings.py
"""

import re
import pathlib

# What every element call takes besides its own parameters: its name, its type, and what it does to the element
# `element` when given.
SETTINGS = [
    ("id", "ElementId?", "element.SetId(id.Value.Value)"),
    ("role", "Role?", "element.Role(role.Value)"),
    ("label", "UiLabel<TMsg>", "label.ApplyTo(element)"),  # does nothing when none was given
]


def setting_parameter(setting, type_, msg_type="TMsg", owner='""'):
    """
    A setting's parameter, left out by default. A label takes a string or $"..." formatted into the render's text,
    label: $"Remove {name}", from the Ui its handler is made with: the method's own (owner "") or its ui parameter.
    """
    declared = type_.replace("TMsg", msg_type)
    if type_.startswith("UiLabel"):
        return f"[InterpolatedStringHandlerArgument({owner})] {declared} {setting} = default"
    return f"{declared} {setting} = {'false' if type_ == 'bool' else 'null'}"

# An element call: its name, its own parameters (declaration, then how they're passed on), whether it opens, and
# the attributes its first parameter carries. Each one's body is the method named <Name>Core.
# Calls that give their element an id themselves, so GPUCS004 doesn't ask for one in a loop.
SETS_ID = {"TableRow"}

# The setters a value that may be absent goes to: its name, the type it takes, and how a given value is passed on.
# Each gets an overload taking the type as nullable that does nothing for null, so a setting worked out in a local
# stays in the chain, `.TextColor(error ? theme.Danger : null)`.
OPTIONAL = [
    ("Width", "Length", "value"), ("Height", "Length", "value"), ("Size", "Length", "value"),
    ("MinWidth", "float", "value"), ("MaxWidth", "float", "value"), ("MinHeight", "float", "value"),
    ("MaxHeight", "float", "value"), ("MaxWidthOfParent", "float", "value"), ("MaxHeightOfParent", "float", "value"),
    ("Pad", "Edges", "value"), ("Margin", "Edges", "value"), ("Gap", "float", "value"),
    ("AlignItems", "Align", "value"), ("Justify", "Justify", "value"),
    ("AlignSelf", "Align", "value"), ("Columns", "int", "value"), ("Pin", "PinPosition", "value"),
    ("Fill", "ColorF", "value"), ("Gradient", "GradientFill", "value"), ("HoverFill", "ColorF", "value"),
    ("PressedFill", "ColorF", "value"), ("HoverTextColor", "ColorF", "value"),
    ("PressedTextColor", "ColorF", "value"), ("HoverBorder", "ColorF", "value"), ("DragOverFill", "ColorF", "value"),
    ("DragOverBorder", "ColorF", "value"), ("DragOverBorder", "Outline", "value"),
    ("HoverBorder", "Outline", "value"), ("Radius", "float", "value"), ("Border", "Outline", "value"),
    ("Shadow", "BoxShadow", "value"), ("Opacity", "float", "value"), ("FocusRing", "bool", "value"),
    ("Scroll", "ScrollMode", "value"), ("ScrollsItself", "ScrollMode", "value"),
    ("Transition", "Transition", "value"), ("Animate", "SpringSpec", "value"), ("FontSize", "float", "value"),
    ("Font", "FontId", "value"), ("TextColor", "ColorF", "value"), ("Ellipsis", "EllipsisAt", "value"),
    ("TabSize", "int", "value"), ("LineHeight", "float", "value"), ("LetterSpacing", "float", "value"),
    ("TextAlign", "TextAlign", "value"), ("OnClick", "TMsg", "value"), ("OnChange", "TMsg", "value"),
    ("OnDismiss", "TMsg", "value"), ("OnDoubleClick", "TMsg", "value"), ("OnFocusChange", "TMsg", "value"),
    ("OnFileDrop", "TMsg", "value"), ("Cursor", "PointerCursor", "value"), ("HitTest", "bool", "value"),
]

# The setters that take nothing and turn something on: each gets an overload taking a bool that does nothing for
# false, `.Center(centred)`. A shorthand for one value of several (`.Small()`, `.ItemsCenter()`) has none: a value
# worked out from state takes the long form, `.TextSize(size)`, `.AlignItems(align)`.
SWITCHES = [
    "FillWidth", "FillHeight", "Grow", "Share", "Center", "Clip", "ShowOnHover", "HideOnHover", "Scrollbars",
    "WindowDrag", "Italic", "Muted", "Snap", "NaturalWidth",
]

# Component calls live in GpuCs.Components (extension methods on Ui<TMsg> + View/App forwarders).
COMPONENT_NAMES = {
    "Card", "ActionBar", "Avatar", "Progress", "ProgressRing", "Spinner", "Skeleton", "Badge", "Terminal", "WebView",
    "Button", "Checkbox", "RadioGroup", "Radio", "Switch", "ListBox", "ListItem", "TabPanel",
    "DialogTitle", "MessageBox", "Confirm",
    "Tabs", "Tab", "Segmented", "Segment", "Slider",
    "MenuBar", "MenuTitle", "MenuButton", "Menu", "MenuItem", "MenuCheck", "MenuHeading", "MenuSeparator", "SubMenu",
    "ContextMenu", "TitleBar",
    "Expander", "Accordion", "Banner", "BannerWithContent", "Toasts",
    "Select", "ComboBox", "Chip", "ChipField", "CommandPalette", "Results", "ResultList", "Result",
    "NumberField", "PasswordField", "SearchField", "DateField", "ColorField", "Field",
    "Split", "TreeView", "Table", "TableRow", "Drawer", "DrawerButton",
    "CodeEditor", "RichText", "CodeBlock", "MarkdownTable", "Markdown", "RichTextEditor",
}

CALLS = [
    ("Box", "", "", False),
    ("Divider", "", "", False),
    ("ShortcutKeys", "KeyChord chord", "chord", False),
    ("VDivider", "", "", False),
    ("Row", "", "", True),
    ("Column", "", "", True),
    ("Content", "string title", "title", True),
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
    ("Text", "Phrase text", "text", False),
    ("Icon", "GpuCs.Imaging.VectorPath path", "path", False),
    ("Button", "ReadOnlySpan<char> text, TMsg click, ButtonKind kind = ButtonKind.Standard", "click, text, kind", False),
    ("Button",
     "GpuCs.Imaging.VectorPath icon, ReadOnlySpan<char> text, TMsg click, ButtonKind kind = ButtonKind.Standard",
     "click, icon, text, kind", False),
    ("Button",
     "GpuCs.Imaging.VectorPath icon, TMsg click, ButtonKind kind = ButtonKind.Standard",
     "click, icon, default, kind", False),
    ("Tab", "ReadOnlySpan<char> label, bool selected, TMsg select, GpuCs.Imaging.VectorPath? icon = null, int count = 0",
     "selected, select, label, icon, count", False),
    ("Tab", "ReadOnlySpan<char> label, bool selected, TMsg select, TMsg close, bool unsaved = false, "
     + "GpuCs.Imaging.VectorPath? icon = null",
     "selected, select, close, label, unsaved, icon", False),
    ("Segment", "ReadOnlySpan<char> label, bool selected, TMsg select", "selected, select, label", False),
    ("Switch", "ReadOnlySpan<char> text, bool on, TMsg toggle, SwitchStyle? style = null", "on, toggle, text, style", False),
    ("Switch", "bool on, TMsg toggle, SwitchStyle? style = null", "on, toggle, default, style", False),
    ("TextField", "TextEditor editor, string? placeholder = null", "editor, placeholder", False),
    ("PasswordField", "TextEditor editor, string? placeholder = null", "editor, placeholder", False),
    ("PasswordField", "TextEditor editor, string? placeholder, bool revealed, TMsg toggleReveal",
     "editor, placeholder, revealed, toggleReveal", False),
    ("SearchField", "TextEditor editor, string? placeholder = null", "editor, placeholder", False),
    ("NumberField", "NumberState state, TMsg changed", "state, changed", False),
    ("CodeEditor", "CodeEditorState state, TMsg changed", "state, changed", False),
    ("DateField", "DateState state, TMsg changed", "state, changed", False),
    ("ColorField", "ColorState state, TMsg changed", "state, changed", False),
    ("Grid", "", "", True),
    ("Paragraph", "", "", True),
    ("Paragraph", "StyledText text, ReadOnlySpan<SpanLook> looks", "text, looks", False,
     "StyledSpans(element, text, looks)"),
    ("Span", "string text", "text", False),
    ("Span", "ReadOnlySpan<char> text", "text", False),
    ("Span", '[InterpolatedStringHandlerArgument("")] ref UiTextHandler<TMsg> text', "ref text", False),
    ("Span", "Phrase text", "text", False),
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
    ("Avatar", "ReadOnlySpan<char> name, ColorF color, float size = 32, AvatarLook look = AvatarLook.Solid",
     "name, color, size, look", False),
    ("Banner", "NoticeKind kind, ReadOnlySpan<char> text", "kind, text", False),
    ("Banner", "NoticeKind kind, ReadOnlySpan<char> text, TMsg close", "kind, text, close", False),
    ("Banner", "NoticeKind kind", "kind", False),
    ("Banner", "NoticeKind kind, TMsg close", "kind, close", False),
    ("BannerWithContent", "NoticeKind kind, ReadOnlySpan<char> text = default, TMsg? close = null",
     "kind, text, close", True),
    ("Checkbox", "ReadOnlySpan<char> label, bool isChecked, TMsg toggle", "isChecked, toggle, label", False),
    ("Checkbox", "bool isChecked, TMsg toggle", "isChecked, toggle, default", False),
    ("RadioGroup", "", "", True),
    ("Radio", "ReadOnlySpan<char> label, bool selected, TMsg select", "selected, select, label", False),
    ("Radio", "bool selected, TMsg select", "selected, select, default", False),
    ("Slider", "SliderState state, TMsg changed", "state, changed", False),
    ("Select", "SelectState state, SelectOption[] options, TMsg changed", "state, options, changed", False),
    ("ComboBox",
     "ComboState state, IReadOnlyList<string> suggestions, TMsg changed, string? placeholder = null, "
     + "IReadOnlyList<string>? descriptions = null",
     "state, suggestions, changed, placeholder, descriptions", False),
    ("CommandPalette",
     "PaletteState state, IReadOnlyList<PaletteCommand<TMsg>> commands, TMsg close, string? placeholder = null, "
     "PaletteStyle style = default, PaletteWords words = default",
     "state, commands, close, placeholder, style, words", False),
    ("Results", "ResultsState state", "state", True),
    ("ResultList", "", "", True),
    ("Result", "ResultsState state, ReadOnlySpan<char> text, TMsg open, GpuCs.Imaging.VectorPath? icon = null",
     "state, text, open, icon", False),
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
    ("Markdown", "MarkdownDocument document, RichTextStyle style = default, "
     + "Func<MarkdownPart, bool>? codeBlocks = null", "document, style, codeBlocks", False),
    ("Markdown", "MarkdownDocument document, TMsg link, RichTextStyle style = default, "
     + "Func<MarkdownPart, bool>? codeBlocks = null", "document, link, style, codeBlocks", False),
    ("CodeBlock", "string code, string language = \"\", RichTextStyle style = default", "code, language, style", False),
    ("MarkdownTable", "MarkdownTable table, RichTextStyle style = default", "table, style", False),
    ("MarkdownTable", "MarkdownTable table, TMsg link, RichTextStyle style = default", "table, link, style", False),
    ("Terminal",
     "TerminalBuffer buffer, TerminalColors colors, FontId font, FontId bold, float fontSize = 13, bool cursor = true",
     "buffer, colors, font, bold, fontSize, cursor", False),
    ("WebView", "WebViewState state, TMsg changed", "state, changed", False),
    ("TreeView", "TreeState state, TreeRow[] rows, int count, TMsg changed", "state, rows, count, changed", False),
    ("Table", "TableState state, int count, TMsg changed", "state, count, changed", True),
    ("TableRow", "TableState state, int row", "state, row", True),
    ("Split", "SplitState state, TMsg changed", "state, changed", True),
    ("Drawer", "DrawerState state, TMsg toggle", "state, toggle", True),
    ("DrawerButton", "DrawerState state, TMsg toggle", "state, toggle", False),
    ("Expander", "ReadOnlySpan<char> title, bool open, TMsg toggle", "open, toggle, title", True),
    ("Accordion", "", "", True),
    ("Toasts", "ToastState state, TMsg changed", "state, changed", False),
    ("Popup", "PopupPlacement placement = PopupPlacement.Below", "placement", True),
    ("ContextMenu", "", "", True),
    ("Dialog", "", "", True),
    ("DialogTitle", "ReadOnlySpan<char> title", "title", False),
    ("DragPreview", "", "", True),
    ("DropGap", "", "", False),
    ("MenuBar", "", "", True),
    ("MenuTitle", "ReadOnlySpan<char> label, bool open, TMsg toggle", "open, toggle, label", True),
    ("MenuButton", "ReadOnlySpan<char> label, bool open, TMsg toggle, ColorF? color = null, float chevron = 12",
     "open, toggle, label, color, chevron", True),
    ("Menu", "PopupPlacement placement = PopupPlacement.Below", "placement", True),
    ("MenuItem",
     "ReadOnlySpan<char> label, TMsg click, KeyChord shortcut = default, GpuCs.Imaging.VectorPath? icon = null",
     "click, label, shortcut, icon", False),
    ("MenuCheck",
     "ReadOnlySpan<char> label, bool isChecked, TMsg toggle, KeyChord shortcut = default, "
     "GpuCs.Imaging.VectorPath? icon = null",
     "isChecked, toggle, label, shortcut, icon", False),
    ("MenuHeading", "ReadOnlySpan<char> heading", "heading", False),
    ("MenuSeparator", "", "", False),
    ("SubMenu", "ReadOnlySpan<char> label, bool open, TMsg toggle, GpuCs.Imaging.VectorPath? icon = null",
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
    ("CodeEditor", "CodeEditorState state", "state"),
    ("DateField", "DateState state", "state"),
    ("ColorField", "ColorState state", "state"),
    ("Slider", "SliderState state", "state"),
    ("Select", "SelectState state, SelectOption[] options", "state, options"),
    ("Split", "SplitState state", "state"),
    ("Table", "TableState state, int count", "state, count"),
    ("WebView", "WebViewState state", "state"),
]

HANDLER = '[InterpolatedStringHandlerArgument("")] ref UiTextHandler<TMsg> '
# A formatted twin of a call: its declaration and forward, and the call it twins, whose docs it shows.
TWINS = {}


def with_formatted(calls):
    """
    Each call taking one text as ReadOnlySpan<char>, and a twin taking $"..." straight, as Text does:
    MenuItem($"Add {word}", ...) formats into the render's own text where it needed Format($"...") before; and one
    taking a Phrase, a key of the app's Strings with holes, MenuItem(Strings.AddWord(word), ...). A call
    taking two texts (MessageBox's title and text) keeps Format, since one render's text holds one being formatted.
    """
    result = []
    for call in calls:
        result.append(call)
        name, declaration, forward, *rest = call
        parts = split_parameters(declaration)
        texts = [part for part in parts if part.startswith("ReadOnlySpan<char> ")]
        if name in ("Text", "Span") or len(texts) != 1 or "=" in texts[0]:
            continue
        text = texts[0].split()[1]
        twin_declaration = ", ".join(HANDLER + text if part == texts[0] else part for part in parts)
        twin_forward = ", ".join(
            f"Format(ref {text})" if arg == text else arg for arg in split_parameters(forward))
        TWINS[(name, twin_declaration)] = (declaration, forward)
        result.append((name, twin_declaration, twin_forward, *rest))
        phrase_declaration = ", ".join("Phrase " + text if part == texts[0] else part for part in parts)
        phrase_forward = ", ".join(
            f"Format({text})" if arg == text else arg for arg in split_parameters(forward))
        TWINS[(name, phrase_declaration)] = (declaration, forward)
        result.append((name, phrase_declaration, phrase_forward, *rest))
    return result


def cref_source(name, declaration, forward):
    """The declaration and forward a call's docs are found from: a formatted twin's are its call's."""
    return TWINS.get((name, declaration), (declaration, forward))


CALLER = ('[CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0, '
          '[CallerMemberName] string callerMember = ""')
# The same, a parameter a line, for QuietFields, whose lines would run past 120 columns.
CALLER_PARTS = ['[CallerFilePath] string callerFile = ""', '[CallerLineNumber] int callerLine = 0',
                '[CallerMemberName] string callerMember = ""']


def core_cref(name, declaration, forward):
    """The cref of a call's Core method, whose docs the generated call shows."""
    by_name = {}
    for part in split_parameters(declaration):
        clean = re.sub(r"^\s*\[[^\]]*\]\s*", "", part).split("=")[0].strip()
        type_, pname = clean.rsplit(None, 1)
        by_name[pname] = type_.replace("<", "{").replace(">", "}")
    types = []
    for arg in split_parameters(forward):
        arg_name = arg.replace("ref ", "").strip()
        if arg_name == "default":
            types.append("ReadOnlySpan{char}")
        else:
            types.append(by_name[arg_name])
    types += ["string", "int", "string"]
    return f"{name}Core({', '.join(types)})"


def component_core_cref(name, declaration, forward):
    """XML-doc cref for a component's private *Core<TMsg>(Ui<TMsg>, ...) method."""
    inner = core_cref(name, declaration, forward)
    params = inner[len(f"{name}Core("):-1]
    return f"{name}Core{{TMsg}}(Ui{{TMsg}}, {params})"


def host_cref(owner, name, declaration, settings, is_component):
    """XML-doc cref for a Ui<TMsg> or UiComponents method forwarded by a view/app host."""
    types = ["Ui{TMsg}"] if is_component else []
    for part in split_parameters(declaration):
        clean = re.sub(r"^\s*\[[^\]]*\]\s*", "", part).split("=")[0].strip()
        type_, _ = clean.rsplit(None, 1)
        types.append(type_.replace("<", "{").replace(">", "}").replace("GpuCs.Imaging.", ""))
    for _, type_, _ in settings:
        types.append(type_.replace("<", "{").replace(">", "}"))
    types += ["string", "int", "string"]
    suffix = "{TMsg}" if is_component else ""
    return f"{owner}.{name}{suffix}({', '.join(types)})"


def declaration_args(declaration):
    """Arguments matching declaration's own parameter order (for UiView/UiApp -> Ui forwarding)."""
    args = []
    for part in split_parameters(declaration):
        clean = re.sub(r"^\s*\[[^\]]*\]\s*", "", part).split("=")[0].strip()
        tokens = clean.split()
        pname = tokens[-1]
        args.append(f"ref {pname}" if "ref" in tokens[:-1] else pname)
    return args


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
    calls = with_formatted(CALLS)
    primitive_calls = [c for c in calls if c[0] not in COMPONENT_NAMES]
    component_calls = [c for c in calls if c[0] in COMPONENT_NAMES]
    for name, declaration, forward, opens, *finish in primitive_calls:
        own = own_names(declaration)
        settings = [s for s in SETTINGS if s[0] not in own]
        parameters = split_parameters(declaration)
        parameters += [setting_parameter(setting, type_) for setting, type_, _ in settings]
        parameters += caller
        core_args = (forward + ", " if forward else "") + "callerFile, callerLine, callerMember"
        # Kept to 120 columns: the file's own usings name VectorPath, and a call made once needs no parameter types.
        cref = core_cref(name, *cref_source(name, declaration, forward))
        if len(cref) > 120 - len('    /// <inheritdoc cref=""/>'):
            cref = cref.replace("GpuCs.Imaging.", "")
        if len(cref) > 120 - len('    /// <inheritdoc cref=""/>') and [call[0] for call in CALLS].count(name) == 1:
            cref = f"{name}Core"
        write(f'    /// <inheritdoc cref="{cref}"/>')
        if opens:
            write_scope_remarks(write)
        if name in SETS_ID:
            write("    [SetsId]")
        if opens:
            write("    [Opens]")
        write(f"    public {'Container' if opens else 'Element'}<TMsg> {name}(")
        write("        " + ",\n        ".join(parameters) + ")")
        write("    {")
        core_call = f"        Element<TMsg> element = {name}Core({core_args});"
        if len(core_call) > 120:
            write(f"        Element<TMsg> element = {name}Core(")
            write(packed(split_parameters(core_args), "            ", ");"))
        else:
            write(core_call)
        for setting, type_, action in settings:
            test = f"{setting} != null" if type_ == "string?" else f"{setting}.HasValue"
            write("")
            if type_.startswith("UiLabel"):
                write(f"        {action};")
                continue
            write(f"        if ({test})")
            write("        {")
            write(f"            {action};")
            write("        }")
        write("")
        if finish:
            write(f"        return {finish[0]};")
        else:
            write("        return Open(element);" if opens else "        return element;")
        write("    }")
        write("")
    write("}")
    (root / "src/GpuCs.Primitives/UI/Ui.Settings.g.cs").write_text("\n".join(out) + "\n", newline="\n")
    primitive_quiet = [q for q in QUIET if q[0] not in COMPONENT_NAMES]
    component_quiet = [q for q in QUIET if q[0] in COMPONENT_NAMES]
    write_quiet(root, "src/GpuCs.Primitives/App/QuietFields.g.cs", "QuietFields", primitive_quiet)
    write_quiet(root, "src/GpuCs.Components/QuietComponents.g.cs", "QuietComponents", component_quiet)
    write_optional(root)
    write_host_elements(
        root,
        "src/GpuCs.Primitives/UI/UiView.Elements.g.cs",
        "GpuCs.UI",
        "public abstract partial class UiView<TMsg>",
        "CurrentUi",
        extra_usings=[],
        calls=primitive_calls,
    )
    write_host_elements(
        root,
        "src/GpuCs.Primitives/App/UiApp.Elements.g.cs",
        "GpuCs.UI",
        "public abstract partial class UiApp<TMsg>",
        "CurrentUi",
        extra_usings=[],
        calls=primitive_calls,
    )
    write_components(root, component_calls)
    write_host_elements(
        root,
        "src/GpuCs.Components/View.Elements.g.cs",
        "GpuCs.UI",
        "public abstract partial class View<TMsg>",
        "CurrentUi",
        extra_usings=[],
        calls=component_calls,
    )
    write_host_elements(
        root,
        "src/GpuCs.Components/View.Command.Elements.g.cs",
        "GpuCs.UI",
        "public abstract partial class View",
        "CurrentUi",
        extra_usings=[],
        msg_type="Command",
        calls=component_calls,
    )
    write_host_elements(
        root,
        "src/GpuCs.Components/App.Elements.g.cs",
        "GpuCs.UI",
        "public abstract partial class App<TMsg>",
        "CurrentUi",
        extra_usings=[],
        calls=component_calls,
    )
    write_host_elements(
        root,
        "src/GpuCs.Components/App.Command.Elements.g.cs",
        "GpuCs.UI",
        "public abstract partial class App",
        "CurrentUi",
        extra_usings=[],
        msg_type="Command",
        calls=component_calls,
    )
    write_host_quiet(root, "src/GpuCs.Primitives/App/UiView.QuietFields.g.cs", "public abstract partial class UiView",
                     "CurrentUi", primitive_quiet)
    write_host_quiet(root, "src/GpuCs.Primitives/App/UiApp.QuietFields.g.cs", "public abstract partial class UiApp",
                     "CurrentUi", primitive_quiet)
    write_host_quiet(root, "src/GpuCs.Components/View.QuietFields.g.cs",
                     "public abstract partial class View", "CurrentUi", component_quiet)
    write_host_quiet(root, "src/GpuCs.Components/App.QuietFields.g.cs",
                     "public abstract partial class App", "CurrentUi", component_quiet)


def write_scope_remarks(w):
    w("    /// <remarks>Opens a child scope. Put its children in a <c>using</c> block.</remarks>")


def write_inheritdoc(w, cref):
    line = f'    /// <inheritdoc cref="{cref}"/>'
    if len(line) <= 120:
        w(line)
        return
    head, _, rest = cref.partition("(")
    parts = split_parameters(rest[:-1])
    w(f'    /// <inheritdoc cref="{head}(')
    for idx, part in enumerate(parts):
        suffix = '"/>' if idx == len(parts) - 1 else ","
        if idx == len(parts) - 1:
            part += ")"
        w(f"    ///     {part}{suffix}")


def write_components(root, calls):
    out = [
        "// <auto-generated/> by eng/ui-settings.py: component extension methods on Ui<TMsg>.",
        "// Change the lists there and run it again, not this file.",
        "#nullable enable",
        "using System.Runtime.CompilerServices;",
        "using GpuCs.Imaging;",
        "using GpuCs.Motion;",
        "using GpuCs.Platform;",
        "using GpuCs.Text;",
        "",
        "namespace GpuCs.UI;",
        "",
        "public static partial class UiComponents",
        "{",
    ]
    w = out.append
    for name, declaration, forward, opens, *finish in calls:
        own = own_names(declaration)
        settings = [s for s in SETTINGS if s[0] not in own]
        parameters = ["this Ui<TMsg> ui"]
        parameters += [part.replace('Argument("")', 'Argument("ui")') for part in split_parameters(declaration)]
        parameters += [setting_parameter(setting, type_, owner='"ui"') for setting, type_, _ in settings]
        parameters += CALLER_PARTS
        core_args = "ui, " + re.sub(r"\bFormat\(", "ui.Format(", forward) + (", " if forward else "")
        core_args += "callerFile, callerLine, callerMember"
        cref = component_core_cref(name, *cref_source(name, declaration, forward)).replace("GpuCs.Imaging.", "")
        if len(cref) > 120 - len('    /// <inheritdoc cref=""/>') and [c[0] for c in calls].count(name) == 1:
            cref = f"{name}Core{{TMsg}}"
        write_inheritdoc(w, cref)
        if opens:
            write_scope_remarks(w)
        if name in SETS_ID:
            w("    [SetsId]")
        if opens:
            w("    [Opens]")
        w("    [MethodImpl(MethodImplOptions.AggressiveInlining)]")
        w(f"    public static {'Container' if opens else 'Element'}<TMsg> {name}<TMsg>(")
        w("        " + ",\n        ".join(parameters) + ") where TMsg : struct")
        w("    {")
        core_call = f"        Element<TMsg> element = {name}Core({core_args});"
        if len(core_call) > 120:
            w(f"        Element<TMsg> element = {name}Core(")
            w(packed(split_parameters(core_args), "            ", ");"))
        else:
            w(core_call)
        for setting, type_, action in settings:
            comp_action = "element.Id(id.Value)" if setting == "id" else action
            test = f"{setting} != null" if type_ == "string?" else f"{setting}.HasValue"
            w("")
            if type_.startswith("UiLabel"):
                w(f"        {comp_action};")
                continue
            w(f"        if ({test})")
            w("        {")
            w(f"            {comp_action};")
            w("        }")
        w("")
        if finish:
            w(f"        return {finish[0]};")
        else:
            w("        return ui.Open(element);" if opens else "        return element;")
        w("    }")
        w("")
    while out[-1] == "":
        out.pop()
    w("}")
    (root / "src/GpuCs.Components/UiComponents.g.cs").write_text("\n".join(out) + "\n", newline="\n")


def write_host_elements(root, rel_path, namespace, class_decl, target, extra_usings, msg_type="TMsg", calls=None):
    if calls is None:
        calls = CALLS
    out = []
    w = out.append
    w("// <auto-generated/> by eng/ui-settings.py: element builders forwarded onto the active Ui<TMsg>.")
    w("// Change the lists there and run it again, not this file.")
    w("#nullable enable")
    w("using System.Runtime.CompilerServices;")
    w("using GpuCs.Imaging;")
    w("using GpuCs.Motion;")
    w("using GpuCs.Platform;")
    w("using GpuCs.Text;")
    for u in extra_usings:
        w(u)
    w("")
    w(f"namespace {namespace};")
    w("")
    w(class_decl)
    w("{")
    for name, declaration, forward, opens, *_ in calls:
        own = own_names(declaration)
        settings = [s for s in SETTINGS if s[0] not in own]
        parameters = [p.replace("TMsg", msg_type) for p in split_parameters(declaration)]
        parameters += [setting_parameter(setting, type_, msg_type) for setting, type_, _ in settings]
        parameters += CALLER_PARTS
        args = declaration_args(declaration)
        args += [f"{setting}: {setting}" for setting, _, _ in settings]
        args += ["callerFile: callerFile", "callerLine: callerLine", "callerMember: callerMember"]
        is_component = name in COMPONENT_NAMES
        owner = "UiComponents" if is_component else f"Ui{{{msg_type}}}"
        cref = host_cref(owner, name, cref_source(name, declaration, forward)[0], settings, is_component)
        if not is_component:
            cref = cref.replace("TMsg", msg_type)
        if len(cref) > 120 - len('    /// <inheritdoc cref=""/>') and [c[0] for c in calls].count(name) == 1:
            cref = f"{owner}.{name}{'{TMsg}' if is_component else ''}"
        write_inheritdoc(w, cref)
        if name in SETS_ID:
            w("    [SetsId]")
        if opens:
            w("    [Opens]")
        w("    [MethodImpl(MethodImplOptions.AggressiveInlining)]")
        w(f"    protected {'Container' if opens else 'Element'}<{msg_type}> {name}(")
        w("        " + ",\n        ".join(parameters) + ")")
        call_line = f"        => {target}.{name}({', '.join(args)});"
        if len(call_line) > 120:
            w(f"        => {target}.{name}(")
            w(packed(args, "            ", ");"))
        else:
            w(call_line)
        w("")
    while out[-1] == "":
        out.pop()
    w("}")
    (root / rel_path).write_text("\n".join(out) + "\n", newline="\n")


def write_host_quiet(root, rel_path, class_decl, target, entries):
    if not entries:
        (root / rel_path).unlink(missing_ok=True)
        return
    out = []
    w = out.append
    w("// <auto-generated/> by eng/ui-settings.py: stateful controls given no command on Command hosts.")
    w("// Change the lists there and run it again, not this file.")
    w("#nullable enable")
    w("using System.Runtime.CompilerServices;")
    w("using GpuCs.Motion;")
    w("using GpuCs.Platform;")
    w("using GpuCs.Text;")
    w("using GpuCs.UI;")
    w("")
    w("namespace GpuCs.UI;")
    w("")
    w(class_decl)
    w("{")
    opening = {call[0] for call in CALLS if call[3]}
    for name, declaration, forward in entries:
        own = own_names(declaration)
        settings = [s for s in SETTINGS if s[0] not in own]
        parameters = split_parameters(declaration)
        parameters += [setting_parameter(setting, type_, "Command") for setting, type_, _ in settings]
        parameters += CALLER_PARTS
        named = [f"{setting}: {setting}" for setting, _, _ in settings]
        named += ["callerFile: callerFile", "callerLine: callerLine", "callerMember: callerMember"]
        if name in opening:
            w("    [Opens]")
        w("    [MethodImpl(MethodImplOptions.AggressiveInlining)]")
        w(f"    protected {'Container' if name in opening else 'Element'}<Command> {name}(")
        w("        " + ",\n        ".join(parameters) + ")")
        w(f"        => {target}.{name}(")
        w(f"            {forward},")
        w("            default(Command),")
        w("            " + ",\n            ".join(named) + ");")
        w("")
    while out[-1] == "":
        out.pop()
    w("}")
    (root / rel_path).write_text("\n".join(out) + "\n", newline="\n")


def write_quiet(root, rel_path, class_name, entries):
    if not entries:
        (root / rel_path).unlink(missing_ok=True)
        return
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
    w("namespace GpuCs.UI;")
    w("")
    w("/// <summary>")
    w("/// A control that keeps its own value, given no command: the window renders again when it changes, as after any")
    w("/// command, and nothing else happens. Give it one, <c>ui.DateField(holiday, HolidayChangedCommand)</c>, to run")
    w("/// code of your own when it changes.")
    w("/// </summary>")
    w(f"public static class {class_name}")
    w("{")
    OPENING = {call[0] for call in CALLS if call[3]}
    for name, declaration, forward in entries:
        own = own_names(declaration)
        settings = [s for s in SETTINGS if s[0] not in own]
        parameters = ["this Ui<Command> ui", declaration]
        parameters += [setting_parameter(setting, type_, "Command", '"ui"') for setting, type_, _ in settings]
        parameters += CALLER_PARTS
        named = [f"{setting}: {setting}" for setting, _, _ in settings]
        named += ["callerFile: callerFile", "callerLine: callerLine", "callerMember: callerMember"]
        if name in OPENING:
            w("    [Opens]")
        w(f"    public static {'Container' if name in OPENING else 'Element'}<Command> {name}(")
        w("        " + ",\n        ".join(parameters) + ")")
        w(f"        => ui.{name}(")
        w(f"            {forward},")
        w("            default(Command),")
        w("            " + ",\n            ".join(named) + ");")
        w("")
    while out[-1] == "":
        out.pop()
    w("}")
    (root / rel_path).write_text("\n".join(out) + "\n", newline="\n")


def write_optional(root):
    out = []
    w = out.append
    w("// <auto-generated/> by eng/ui-settings.py: each setter's overload for a value that may be absent.")
    w("// Change the lists there and run it again, not this file.")
    w("#nullable enable")
    w("using GpuCs.Motion;")
    w("using GpuCs.Platform;")
    w("using GpuCs.Text;")
    w("")
    w("namespace GpuCs.UI;")
    w("")
    w("public readonly partial struct Element<TMsg>")
    w("{")
    for name, type_, _ in OPTIONAL:
        w(f'    /// <summary>As <see cref="{name}({type_})"/> when <paramref name="value"/> has one; null leaves the')
        w("    /// element as it is.</summary>")
        w(f"    public Element<TMsg> {name}({type_}? value) => value.HasValue ? {name}(value.Value) : this;")
        w("")
    for name in SWITCHES:
        w(f'    /// <summary>As <see cref="{name}()"/> when <paramref name="on"/> is true; false leaves the element')
        w("    /// as it is.</summary>")
        w(f"    public Element<TMsg> {name}(bool on) => on ? {name}() : this;")
        w("")
    while out[-1] == "":
        out.pop()
    w("}")
    (root / "src/GpuCs.Primitives/UI/Element.Optional.g.cs").write_text("\n".join(out) + "\n", newline="\n")


main()
