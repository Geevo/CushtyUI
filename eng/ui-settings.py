#!/usr/bin/env python3
"""Writes src/GpuCs/UI/Ui.Settings.g.cs: each element call with its settings as named arguments.

`ui.Row(gap: 10, fill: theme.Surface)` is the same as `ui.Row().Gap(10).Fill(theme.Surface)`. The calls are written
once here, the settings once, and every call gets every setting, so they can't drift apart. A container (a Row, a
Card) opens as it's made and `using` closes it. Run it after changing a list below:

    python3 eng/ui-settings.py
"""

import pathlib

# A setting: its name, its type, and what it does to the element `e` when given.
# A bool is given when true; anything else when it has a value.
SETTINGS = [
    ("key", "ElementKey?", "e.SetKey(key.Value.Value)"),
    ("role", "Role?", "e.Role(role.Value)"),
    ("label", "string?", "e.Label(label)"),
    ("tooltip", "string?", "e.Tooltip(tooltip)"),
    ("width", "Length?", "e.Width(width.Value)"),
    ("height", "Length?", "e.Height(height.Value)"),
    ("size", "Length?", "e.Size(size.Value, size.Value)"),
    ("minWidth", "float?", "e.MinWidth(minWidth.Value)"),
    ("maxWidth", "float?", "e.MaxWidth(maxWidth.Value)"),
    ("minHeight", "float?", "e.MinHeight(minHeight.Value)"),
    ("maxHeight", "float?", "e.MaxHeight(maxHeight.Value)"),
    ("fillWidth", "bool", "e.FillWidth()"),
    ("fillHeight", "bool", "e.FillHeight()"),
    ("grow", "bool", "e.Grow()"),
    ("share", "bool", "e.Share()"),
    ("shrink", "bool", "e.Shrink()"),
    ("padding", "Edges?", "e.Padding(padding.Value)"),
    ("gap", "float?", "e.Gap(gap.Value)"),
    ("alignItems", "Align?", "e.AlignItems(alignItems.Value)"),
    ("justify", "Justify?", "e.Justify(justify.Value)"),
    ("alignSelf", "Align?", "e.AlignSelf(alignSelf.Value)"),
    ("center", "bool", "e.Center()"),
    ("wrapItems", "bool", "e.WrapItems()"),
    ("fill", "ColorF?", "e.Fill(fill.Value)"),
    ("hoverFill", "ColorF?", "e.HoverFill(hoverFill.Value)"),
    ("pressedFill", "ColorF?", "e.PressedFill(pressedFill.Value)"),
    ("radius", "float?", "e.Radius(radius.Value)"),
    ("border", "Outline?", "e.Border(border.Value.Widths, border.Value.Color)"),
    ("shadow", "BoxShadow?", "e.Shadow(shadow.Value)"),
    ("clip", "bool", "e.Clip()"),
    ("opacity", "float?", "e.Opacity(opacity.Value)"),
    ("scroll", "ScrollMode?", "e.Scroll(scroll.Value)"),
    ("scrollbars", "bool", "e.Scrollbars()"),
    ("transition", "Transition?", "e.Transition(transition.Value)"),
    ("animate", "SpringSpec?", "e.Animate(animate.Value)"),
    ("fontSize", "float?", "e.FontSize(fontSize.Value)"),
    ("bold", "bool", "e.Bold()"),
    ("textColor", "ColorF?", "e.TextColor(textColor.Value)"),
    ("wrap", "bool", "e.Wrap()"),
    ("ellipsis", "bool", "e.Ellipsis()"),
    ("lineHeight", "float?", "e.LineHeight(lineHeight.Value)"),
    ("textAlign", "TextAlign?", "e.TextAlign(textAlign.Value)"),
    ("onClick", "TMsg?", "e.OnClick(onClick.Value)"),
    ("onChange", "TMsg?", "e.OnChange(onChange.Value)"),
    ("disabled", "bool", "e.Disabled()"),
]

# An element call: its name, its own parameters (declaration, then how they're passed on), whether it opens, and
# the attributes its first parameter carries. Each one's body is the method named <Name>Core.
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
    ("Switch", "bool on, TMsg toggle, ReadOnlySpan<char> text = default", "on, toggle, text", False),
    ("TextField", "TextEditor editor, string? placeholder = null", "editor, placeholder", False),
    ("PasswordField", "TextEditor editor, string? placeholder = null", "editor, placeholder", False),
    ("PasswordField", "TextEditor editor, string? placeholder, bool revealed, TMsg toggleReveal",
     "editor, placeholder, revealed, toggleReveal", False),
    ("NumberField", "NumberState state, TMsg changed", "state, changed", False),
    ("DateField", "DateState state, TMsg changed", "state, changed", False),
    ("ColorField", "ColorState state, TMsg changed", "state, changed", False),
]

# Fields that keep their own value (a NumberState, a DateState) and so need no command to work: in an app whose
# messages are commands they can be given none, `ui.DateField(holiday, label: "Holiday from")`, and the window renders
# again when they change, as after any command. The default command does nothing, so leaving it out has no other
# effect. An app with messages of its own still passes one, as its default message may be a real one.
QUIET = [
    ("NumberField", "NumberState state", "state"),
    ("DateField", "DateState state", "state"),
    ("ColorField", "ColorState state", "state"),
]

CALLER = ('[CallerFilePath] string callerFile = "", [CallerLineNumber] int callerLine = 0, '
          '[CallerMemberName] string callerMember = ""')


def own_names(declaration):
    names = set()
    for part in declaration.split(","):
        part = part.split("=")[0].strip()
        if part:
            names.add(part.split()[-1])
    return names


def main():
    root = pathlib.Path(__file__).resolve().parent.parent
    out = []
    w = out.append
    w("// <auto-generated/> by eng/ui-settings.py: each element call with its settings as named arguments.")
    w("// Change the lists there and run it again, not this file.")
    w("#nullable enable")
    w("using System.Runtime.CompilerServices;")
    w("using GpuCs.Motion;")
    w("using GpuCs.Text;")
    w("")
    w("namespace GpuCs.UI;")
    w("")
    w("public sealed partial class Ui<TMsg>")
    w("{")
    for name, declaration, forward, opens in CALLS:
        own = own_names(declaration)
        settings = [s for s in SETTINGS if s[0] not in own]
        parameters = [declaration] if declaration else []
        parameters += [f"{type_} {setting} = {'false' if type_ == 'bool' else 'null'}" for setting, type_, _ in settings]
        parameters.append(CALLER)
        core_args = (forward + ", " if forward else "") + "callerFile, callerLine, callerMember"
        apply_args = ", ".join(
            setting if setting not in own else ("false" if type_ == "bool" else "null")
            for setting, type_, _ in SETTINGS)
        w(f"    public Element<TMsg> {name}(")
        w("        " + ",\n        ".join(parameters) + ")")
        w("    {")
        w(f"        Element<TMsg> e = {name}Core({core_args});")
        w(f"        Apply(e, {apply_args});")
        w("        return Open(e);" if opens else "        return e;")
        w("    }")
        w("")
    w("    private static void Apply(")
    w("        Element<TMsg> e,")
    w("        " + ",\n        ".join(f"{type_} {setting}" for setting, type_, _ in SETTINGS) + ")")
    w("    {")
    for setting, type_, action in SETTINGS:
        test = setting if type_ == "bool" else (f"{setting} != null" if type_ in ("string?",) else f"{setting}.HasValue")
        w(f"        if ({test})")
        w(f"            {action};")
    w("    }")
    w("}")
    (root / "src/GpuCs/UI/Ui.Settings.g.cs").write_text("\n".join(out) + "\n")
    write_quiet(root)


def write_quiet(root):
    out = []
    w = out.append
    w("// <auto-generated/> by eng/ui-settings.py: the fields an app of commands can give no command.")
    w("// Change the lists there and run it again, not this file.")
    w("#nullable enable")
    w("using System.Runtime.CompilerServices;")
    w("using GpuCs.Motion;")
    w("using GpuCs.Text;")
    w("using GpuCs.UI;")
    w("")
    w("namespace GpuCs.Desktop;")
    w("")
    w("/// <summary>")
    w("/// A field that keeps its own value, given no command: the window renders again when it changes, as after any")
    w("/// command, and nothing else happens. Give it one, <c>ui.DateField(holiday, HolidayChangedCommand)</c>, to run")
    w("/// code of your own when it changes.")
    w("/// </summary>")
    w("public static class QuietFields")
    w("{")
    for name, declaration, forward in QUIET:
        own = own_names(declaration)
        settings = [s for s in SETTINGS if s[0] not in own]
        parameters = ["this Ui<Command> ui", declaration]
        parameters += [f"{type_.replace('TMsg', 'Command')} {setting} = {'false' if type_ == 'bool' else 'null'}"
                       for setting, type_, _ in settings]
        parameters.append(CALLER)
        named = [f"{setting}: {setting}" for setting, _, _ in settings]
        named += ["callerFile: callerFile", "callerLine: callerLine", "callerMember: callerMember"]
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
