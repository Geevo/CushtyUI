#:package Microsoft.CodeAnalysis.CSharp@4.12.0
#:property ManagePackageVersionsCentrally=false
// Writes the generated element calls (Ui.Settings.g.cs, UiComponents.g.cs and the rest below): each element call with
// what the element is as named arguments.
//
// A call takes what the element is: its own content (a Text's text, a Button's command and label), and its id, role
// and name, `ui.Button(SaveCommand, "Save", id: "save")`. How it's laid out, how it looks and what it does are chained
// after it, `ui.Row(id: note.Id).Gap(10).Fill(theme.Surface)`. The calls are written once here, so their identity
// settings can't drift apart. A container (a Row, a Card) opens as it's made and `using` closes it.
// Run from the repository root after changing a list below:
//   dotnet run eng/ui-settings.cs
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

const int Columns = 120;
const string Handler = "[InterpolatedStringHandlerArgument(\"\")] ref UiTextHandler<TMsg> ";

// What every element call takes besides its own parameters: its name, its type, and what it does to the element
// `element` when given, in Ui itself and in a component, which sees only Element's public setters.
Setting[] settings =
[
    new("id", "ElementId?", "element.SetId(id.Value.Value)", "element.Id(id.Value)"),
    new("role", "Role?", "element.Role(role.Value)", "element.Role(role.Value)"),
    new("label", "UiLabel<TMsg>", "label.ApplyTo(element)", "label.ApplyTo(element)"), // nothing when none was given
];

// Where a call was made, a parameter a line.
string[] callerParameters =
[
    "[CallerFilePath] string callerFile = \"\"",
    "[CallerLineNumber] int callerLine = 0",
    "[CallerMemberName] string callerMember = \"\"",
];
string[] callerArguments = ["callerFile: callerFile", "callerLine: callerLine", "callerMember: callerMember"];

// Calls that give their element an id themselves, so CUSHTY004 doesn't ask for one in a loop.
string[] setsId = ["TableRow", "TreeItem"];

// The setters a value that may be absent goes to: the name and the type it takes. Each gets an overload taking the
// type as nullable that does nothing for null, so a setting worked out in a local stays in the chain,
// `.TextColor(error ? theme.Danger : null)`.
(string Name, string Type)[] optional =
[
    ("Width", "Length"), ("Height", "Length"), ("Size", "Length"), ("MinWidth", "float"), ("MaxWidth", "float"),
    ("MinHeight", "float"), ("MaxHeight", "float"), ("WidthOfParent", "float"), ("HeightOfParent", "float"),
    ("MaxWidthOfParent", "float"), ("MaxHeightOfParent", "float"),
    ("Pad", "Edges"), ("Margin", "Edges"), ("Gap", "float"), ("AlignItems", "Align"), ("Justify", "Justify"),
    ("AlignSelf", "Align"), ("Columns", "int"), ("Pin", "PinPosition"), ("Fill", "ColorF"),
    ("Gradient", "GradientFill"), ("HoverFill", "ColorF"), ("PressedFill", "ColorF"), ("HoverTextColor", "ColorF"),
    ("PressedTextColor", "ColorF"), ("HoverBorder", "ColorF"), ("DragOverFill", "ColorF"), ("DragOverBorder", "ColorF"),
    ("DragOverBorder", "Outline"), ("HoverBorder", "Outline"), ("Radius", "float"), ("Border", "Outline"),
    ("Shadow", "BoxShadow"), ("Opacity", "float"), ("FocusRing", "bool"), ("Scroll", "ScrollMode"),
    ("ScrollsItself", "ScrollMode"), ("Transition", "Transition"), ("Animate", "SpringSpec"), ("FontSize", "float"),
    ("Font", "FontId"), ("TextColor", "ColorF"), ("Ellipsis", "EllipsisAt"), ("TabSize", "int"),
    ("LineHeight", "float"), ("LetterSpacing", "float"), ("TextAlign", "TextAlign"), ("OnClick", "TMsg"),
    ("OnChange", "TMsg"), ("OnDismiss", "TMsg"), ("OnDoubleClick", "TMsg"), ("OnFocusChange", "TMsg"),
    ("OnFileDrop", "TMsg"), ("Cursor", "PointerCursor"), ("HitTest", "bool"),
];

// The setters that take nothing and turn something on: each gets an overload taking a bool that does nothing for
// false, `.Center(centred)`. A shorthand for one value of several (`.Small()`, `.ItemsCenter()`) has none: a value
// worked out from state takes the long form, `.TextSize(size)`, `.AlignItems(align)`.
string[] switches =
[
    "FillWidth", "FillHeight", "Grow", "Share", "Center", "Clip", "ShowOnHover", "HideOnHover", "Scrollbars",
    "WindowDrag", "Italic", "Muted", "Snap", "NaturalWidth",
];

// The calls that live in CushtyUI.Components: extension methods on Ui<TMsg>, and forwarders on View and App.
HashSet<string> componentNames =
[
    "Card", "ActionBar", "Avatar", "Progress", "ProgressRing", "Spinner", "Skeleton", "Badge", "Terminal", "WebView",
    "Button", "Checkbox", "RadioGroup", "Radio", "Switch", "ListBox", "ListItem", "TabPanel",
    "DialogTitle", "MessageBox", "Confirm",
    "Tabs", "Tab", "Segmented", "Segment", "Slider",
    "MenuBar", "MenuTitle", "MenuButton", "Menu", "MenuItem", "MenuCheck", "MenuHeading", "MenuSeparator", "SubMenu",
    "ContextMenu", "TitleBar",
    "Expander", "Accordion", "Banner", "BannerWithContent", "Toasts",
    "Select", "ComboBox", "Chip", "ChipField", "CommandPalette", "Results", "ResultList", "Result",
    "NumberField", "DecimalField", "PasswordField", "SearchField", "DateField", "TimeField", "ColorField",
    "Field",
    "Split", "TreeView", "TreeItems", "TreeItem", "Table", "TableRow", "Drawer", "DrawerButton",
    "CodeEditor", "RichText", "CodeBlock", "MarkdownTable", "Markdown", "RichTextEditor",
];

// The element calls. Each one's body is the method named <Name>Core.
Call[] elementCalls =
[
    new("Box"),
    new("Divider"),
    new("ShortcutKeys", "KeyChord chord", "chord"),
    new("VDivider"),
    new("Line", "float x0, float y0, float x1, float y1, ColorF? color = null, float width = 2",
        "x0, y0, x1, y1, color, width"),
    new("Arrow", "float x0, float y0, float x1, float y1, ColorF? color = null, float width = 2",
        "x0, y0, x1, y1, color, width"),
    new("Row", Opens: true),
    new("Column", Opens: true),
    new("Content", "string title", "title", Opens: true),
    new("Card", "Axis direction = Axis.Column", "direction", Opens: true),
    new("Tabs", "TabLook look = TabLook.Underline", "look", Opens: true),
    new("TabPanel", Opens: true),
    new("ActionBar", "TransitionEdge edge = TransitionEdge.Bottom", "edge", Opens: true),
    new("Segmented", Opens: true),
    new("Text", "string text", "text"),
    new("Text", "ReadOnlySpan<char> text", "text"),
    new("Text", Handler + "text", "ref text"),
    new("Text",
        "IFormatProvider? provider, [InterpolatedStringHandlerArgument(\"\", "
        + "\"provider\")] ref UiTextHandler<TMsg> text",
        "provider, ref text"),
    new("Text", "Phrase text", "text"),
    new("Icon", "CushtyUI.Imaging.VectorPath path", "path"),
    new("Button", "ReadOnlySpan<char> text, TMsg click, ButtonKind kind = ButtonKind.Standard", "click, text, kind"),
    new("Button",
        "CushtyUI.Imaging.VectorPath icon, ReadOnlySpan<char> text, TMsg click, ButtonKind kind = ButtonKind.Standard",
        "click, icon, text, kind"),
    new("Button",
        "CushtyUI.Imaging.VectorPath icon, TMsg click, ButtonKind kind = ButtonKind.Standard",
        "click, icon, default, kind"),
    new("Tab",
        "ReadOnlySpan<char> label, bool selected, TMsg select, CushtyUI.Imaging.VectorPath? icon = null, int count = 0",
        "selected, select, label, icon, count"),
    new("Tab",
        "ReadOnlySpan<char> label, bool selected, TMsg select, TMsg close, bool unsaved = false, "
        + "CushtyUI.Imaging.VectorPath? icon = null",
        "selected, select, close, label, unsaved, icon"),
    new("Segment", "ReadOnlySpan<char> label, bool selected, TMsg select", "selected, select, label"),
    new("Switch",
        "ReadOnlySpan<char> text, bool on, TMsg toggle, SwitchStyle? style = null",
        "on, toggle, text, style"),
    new("Switch", "bool on, TMsg toggle, SwitchStyle? style = null", "on, toggle, default, style"),
    new("TextField", "TextEditor editor, string? placeholder = null", "editor, placeholder"),
    new("PasswordField", "TextEditor editor, string? placeholder = null", "editor, placeholder"),
    new("PasswordField",
        "TextEditor editor, string? placeholder, bool revealed, TMsg toggleReveal",
        "editor, placeholder, revealed, toggleReveal"),
    new("SearchField", "TextEditor editor, string? placeholder = null", "editor, placeholder"),
    new("NumberField", "NumberState state, TMsg changed", "state, changed"),
    new("DecimalField", "DecimalState state, TMsg changed", "state, changed"),
    new("CodeEditor",
        "CodeEditorState state, TMsg changed, string? placeholder = null",
        "state, changed, placeholder"),
    new("DateField", "DateState state, TMsg changed", "state, changed"),
    new("TimeField", "TimeState state, TMsg changed", "state, changed"),
    new("ColorField", "ColorState state, TMsg changed", "state, changed"),
    new("Grid", Opens: true),
    new("Paragraph", Opens: true),
    new("Paragraph",
        "StyledText text, ReadOnlySpan<SpanLook> looks",
        "text, looks", Returns: "StyledSpans(element, text, looks)"),
    new("Span", "string text", "text"),
    new("Span", "ReadOnlySpan<char> text", "text"),
    new("Span", Handler + "text", "ref text"),
    new("Span", "Phrase text", "text"),
    new("Spacer", "float weight = 1", "weight"),
    new("Image", "ImageSource source", "source"),
    new("GpuSurface", "Func<IGpuSurface> create, object? state = null, bool animate = false", "create, state, animate"),
    new("Plot", "PlotSeries series, float lineWidth = 2, float area = 0", "series, lineWidth, area, fade",
        Last: "bool fade = true"),
    new("Progress", "float fraction, ColorF? color = null", "fraction, color"),
    new("Progress", "ColorF? color = null", "color"),
    new("ProgressRing",
        "float fraction, float thickness = 10, ColorF? from = null, ColorF? to = null",
        "fraction, thickness, from, to", Opens: true),
    new("Spinner"),
    new("Skeleton"),
    new("Badge", "ReadOnlySpan<char> text, NoticeKind kind = NoticeKind.Info", "text, kind"),
    new("Avatar",
        "ReadOnlySpan<char> name, ColorF color, float size = 32, AvatarLook look = AvatarLook.Solid",
        "name, color, size, look"),
    new("Banner", "NoticeKind kind, ReadOnlySpan<char> text", "kind, text"),
    new("Banner", "NoticeKind kind, ReadOnlySpan<char> text, TMsg close", "kind, text, close"),
    new("Banner", "NoticeKind kind", "kind"),
    new("Banner", "NoticeKind kind, TMsg close", "kind, close"),
    new("BannerWithContent",
        "NoticeKind kind, ReadOnlySpan<char> text = default, TMsg? close = null",
        "kind, text, close", Opens: true),
    new("Checkbox", "ReadOnlySpan<char> label, bool isChecked, TMsg toggle", "isChecked, toggle, label"),
    new("Checkbox", "bool isChecked, TMsg toggle", "isChecked, toggle, default"),
    new("RadioGroup", Opens: true),
    new("Radio", "ReadOnlySpan<char> label, bool selected, TMsg select", "selected, select, label"),
    new("Radio", "bool selected, TMsg select", "selected, select, default"),
    new("Slider", "SliderState state, TMsg changed", "state, changed"),
    new("Select", "SelectState state, SelectOption[] options, TMsg changed", "state, options, changed"),
    new("ComboBox",
        "ComboState state, IReadOnlyList<string> suggestions, TMsg changed, string? placeholder = null, "
        + "IReadOnlyList<string>? descriptions = null",
        "state, suggestions, changed, placeholder, descriptions"),
    new("CommandPalette",
        "PaletteState state, IReadOnlyList<PaletteCommand<TMsg>> commands, TMsg close, "
        + "string? placeholder = null, PaletteStyle style = default, PaletteWords words = default",
        "state, commands, close, placeholder, style, words"),
    new("Results", "ResultsState state", "state", Opens: true),
    new("ResultList", Opens: true),
    new("Result",
        "ResultsState state, ReadOnlySpan<char> text, TMsg open, CushtyUI.Imaging.VectorPath? icon = null",
        "state, text, open, icon"),
    new("Chip", "string label", "label"),
    new("Chip", "string label, TMsg remove", "label, remove"),
    new("ChipField",
        "ChipState state, IReadOnlyList<string> suggestions, TMsg changed, string? placeholder = null",
        "state, suggestions, changed, placeholder"),
    new("RichTextEditor",
        "RichTextState state, TMsg changed, RichTextStyle style = default, string? placeholder = null",
        "state, changed, style, placeholder"),
    new("RichTextEditor",
        "RichTextState state, TMsg changed, TMsg link, RichTextStyle style = default, string? placeholder = null",
        "state, changed, link, style, placeholder"),
    new("RichText", "RichTextState state, RichTextStyle style = default", "state, style"),
    new("RichText", "RichTextState state, TMsg link, RichTextStyle style = default", "state, link, style"),
    new("Markdown",
        "MarkdownDocument document, RichTextStyle style = default, Func<MarkdownPart, bool>? codeBlocks = null",
        "document, style, codeBlocks"),
    new("Markdown",
        "MarkdownDocument document, TMsg link, RichTextStyle style = default, Func<MarkdownPart, "
        + "bool>? codeBlocks = null",
        "document, link, style, codeBlocks"),
    new("CodeBlock", "string code, string language = \"\", RichTextStyle style = default", "code, language, style"),
    new("MarkdownTable", "MarkdownTable table, RichTextStyle style = default", "table, style"),
    new("MarkdownTable", "MarkdownTable table, TMsg link, RichTextStyle style = default", "table, link, style"),
    new("Terminal",
        "TerminalBuffer buffer, TerminalColors colors, FontId font, FontId bold, float fontSize = 13, "
        + "bool cursor = true",
        "buffer, colors, font, bold, fontSize, cursor"),
    new("WebView", "WebViewState state, TMsg changed", "state, changed"),
    new("TreeView", "TreeState state, TreeRow[] rows, int count, TMsg changed", "state, rows, count, changed"),
    new("TreeItems", "TreeState state, TreeRow[] rows, int count, TMsg changed", "state, rows, count, changed", Opens: true),
    new("TreeItem", "TreeState state, int row", "state, row", Opens: true),
    new("Table", "TableState state, int count, TMsg changed", "state, count, changed", Opens: true),
    new("TableRow", "TableState state, int row", "state, row", Opens: true),
    new("Split", "SplitState state, TMsg changed", "state, changed", Opens: true),
    new("Drawer", "DrawerState state, TMsg toggle", "state, toggle", Opens: true),
    new("DrawerButton", "DrawerState state, TMsg toggle", "state, toggle"),
    new("Expander", "ReadOnlySpan<char> title, bool open, TMsg toggle", "open, toggle, title", Opens: true),
    new("Accordion", Opens: true),
    new("Toasts", "ToastState state, TMsg changed", "state, changed"),
    new("Popup", "PopupPlacement placement = PopupPlacement.Below", "placement", Opens: true),
    new("ContextMenu", Opens: true),
    new("Dialog", Opens: true),
    new("DialogTitle", "ReadOnlySpan<char> title", "title"),
    new("DragPreview", Opens: true),
    new("DropGap"),
    new("TrayIcon", "CushtyUI.Imaging.VectorPath icon, ReadOnlySpan<char> name, TMsg? click = null",
        "icon, name, click", Opens: true),
    new("TrayIcon", "ImageSource icon, ReadOnlySpan<char> name, TMsg? click = null",
        "icon, name, click", Opens: true),
    new("MenuBar", Opens: true),
    new("MenuTitle", "ReadOnlySpan<char> label, bool open, TMsg toggle", "open, toggle, label", Opens: true),
    new("MenuButton",
        "ReadOnlySpan<char> label, bool open, TMsg toggle, ColorF? color = null, float chevron = 12",
        "open, toggle, label, color, chevron", Opens: true),
    new("Menu", "PopupPlacement placement = PopupPlacement.Below", "placement", Opens: true),
    new("MenuItem",
        "ReadOnlySpan<char> label, TMsg click, KeyChord shortcut = default, CushtyUI.Imaging.VectorPath? icon = null",
        "click, label, shortcut, icon"),
    new("MenuCheck",
        "ReadOnlySpan<char> label, bool isChecked, TMsg toggle, KeyChord shortcut = default, "
        + "CushtyUI.Imaging.VectorPath? icon = null",
        "isChecked, toggle, label, shortcut, icon"),
    new("MenuHeading", "ReadOnlySpan<char> heading", "heading"),
    new("MenuSeparator"),
    new("SubMenu",
        "ReadOnlySpan<char> label, bool open, TMsg toggle, CushtyUI.Imaging.VectorPath? icon = null",
        "open, toggle, label, icon", Opens: true),
    new("TitleBar", Opens: true),
    new("ListBox", Opens: true),
    new("ListItem", "bool selected, TMsg select", "selected, select", Opens: true),
    new("Field", "string label, string? error = null, string? hint = null", "label, error, hint", Opens: true),
    new("MessageBox", "ReadOnlySpan<char> title, ReadOnlySpan<char> text, TMsg ok", "title, text, ok"),
    new("Confirm",
        "ReadOnlySpan<char> title, ReadOnlySpan<char> text, ReadOnlySpan<char> confirmLabel, TMsg confirm, "
        + "TMsg cancel, ButtonKind kind = ButtonKind.Primary",
        "title, text, confirmLabel, confirm, cancel, kind"),
];

// Controls that keep their own value (a NumberState, a SliderState, a SplitState, a TableState's sort and selection)
// and so need no command to work: in an app whose messages are commands they can be given none,
// `ui.DateField(holiday, label: "Holiday from")`, and the window renders again when they change, as after any
// command. The default command does nothing, so leaving it out has no other effect. An app with messages of its own
// still passes one, as its default message may be a real one.
QuietCall[] quietCalls =
[
    new("NumberField", "NumberState state", "state"),
    new("DecimalField", "DecimalState state", "state"),
    new("CodeEditor", "CodeEditorState state, string? placeholder = null", "state", "placeholder: placeholder"),
    new("DateField", "DateState state", "state"),
    new("TimeField", "TimeState state", "state"),
    new("ColorField", "ColorState state", "state"),
    new("Slider", "SliderState state", "state"),
    new("Select", "SelectState state, SelectOption[] options", "state, options"),
    new("Split", "SplitState state", "state"),
    new("Table", "TableState state, int count", "state, count"),
    new("WebView", "WebViewState state", "state"),
];

ILookup<string, MethodDeclarationSyntax> coreMethods = ReadCoreMethods();
Call[] calls = [.. elementCalls.SelectMany(WithFormatted)];
Call[] primitiveCalls = [.. calls.Where(call => !componentNames.Contains(call.Name))];
Call[] componentCalls = [.. calls.Where(call => componentNames.Contains(call.Name))];
if (quietCalls.FirstOrDefault(quiet => !componentNames.Contains(quiet.Name)) is { } stray)
{
    throw new InvalidOperationException($"{stray.Name} isn't a component: only those have calls with no command.");
}

WriteUi();
WriteComponents();
WriteOptional();
WriteHost("src/CushtyUI/UI/UiView.Elements.g.cs", "UiView<TMsg>", "TMsg", primitiveCalls);
WriteHost("src/CushtyUI/App/UiApp.Elements.g.cs", "UiApp<TMsg>", "TMsg", primitiveCalls);
WriteHost("src/CushtyUI.Components/View.Elements.g.cs", "View<TMsg>", "TMsg", componentCalls);
WriteHost("src/CushtyUI.Components/View.Command.Elements.g.cs", "View", "Command", componentCalls);
WriteHost("src/CushtyUI.Components/App.Elements.g.cs", "App<TMsg>", "TMsg", componentCalls);
WriteHost("src/CushtyUI.Components/App.Command.Elements.g.cs", "App", "Command", componentCalls);
WriteQuietComponents();
WriteQuietHost("src/CushtyUI.Components/View.QuietFields.g.cs", "View");
WriteQuietHost("src/CushtyUI.Components/App.QuietFields.g.cs", "App");

// Ui<TMsg>'s own calls.
void WriteUi()
{
    List<string> lines = Heading("each element call with its settings as named arguments", "CushtyUI.Imaging");
    lines.AddRange(["public sealed partial class Ui<TMsg>", "{"]);
    foreach (Call call in primitiveCalls)
    {
        lines.AddRange(HelpOf(call, []));
        AddMarkers(lines, call, inlined: false);
        Setting[] own = SettingsOf(call.Parameters);
        lines.Add($"    public {Kind(call.Opens)}<TMsg> {call.Name}(");
        lines.Add(OnePerLine(
            [
                .. Split(call.Parameters),
                .. own.Select(setting => Parameter(setting, "TMsg", "")),
                .. Split(call.Last),
                .. callerParameters,
            ],
            "        ") + ")");
        AddBody(lines, call, own, call.Forward, setting => setting.Action, "Open(element)");
        lines.Add("");
    }

    lines.Add("}");
    Write("src/CushtyUI/UI/Ui.Settings.g.cs", lines);
}

// The components' calls, extension methods on Ui<TMsg>.
void WriteComponents()
{
    List<string> lines = Heading("component extension methods on Ui<TMsg>", "CushtyUI.Imaging");
    lines.AddRange(["public static partial class UiComponents", "{"]);
    foreach (Call call in componentCalls)
    {
        lines.AddRange(HelpOf(call, ["Ui{TMsg}"]));
        AddMarkers(lines, call, inlined: true);
        Setting[] own = SettingsOf(call.Parameters);
        IEnumerable<string> parameters =
            Split(call.Parameters).Select(part => part.Replace("Argument(\"\")", "Argument(\"ui\")"));
        lines.Add($"    public static {Kind(call.Opens)}<TMsg> {call.Name}<TMsg>(");
        lines.Add(OnePerLine(
            [
                "this Ui<TMsg> ui",
                .. parameters,
                .. own.Select(setting => Parameter(setting, "TMsg", "ui")),
                .. callerParameters,
            ],
            "        ") + ") where TMsg : struct");
        string forward = Regex.Replace(call.Forward, @"\bFormat\(", "ui.Format(");
        forward = forward == "" ? "ui" : "ui, " + forward;
        AddBody(lines, call, own, forward, setting => setting.ComponentAction, "ui.Open(element)");
        lines.Add("");
    }

    Close(lines);
    Write("src/CushtyUI.Components/UiComponents.g.cs", lines);
}

// A page's or an app's bare calls, forwarded onto the Ui it is rendering into.
void WriteHost(string path, string type, string message, Call[] hosted)
{
    List<string> lines = Heading("element builders forwarded onto the active Ui<TMsg>", "CushtyUI.Imaging");
    lines.AddRange([$"public abstract partial class {type}", "{"]);
    foreach (Call call in hosted)
    {
        Setting[] own = SettingsOf(call.Parameters);
        bool isComponent = componentNames.Contains(call.Name);
        AddInheritdoc(lines, HostCref(call, own, isComponent, message, hosted));
        AddMarkers(lines, call, inlined: true, remarks: false);
        lines.Add($"    protected {Kind(call.Opens)}<{message}> {call.Name}(");
        lines.Add(OnePerLine(
            [
                .. Split(call.Parameters).Select(part => part.Replace("TMsg", message)),
                .. own.Select(setting => Parameter(setting, message, "")),
                .. Split(call.Last),
                .. callerParameters,
            ],
            "        ") + ")");
        string[] arguments =
        [
            .. Split(call.Parameters).Select(Declared.Parse)
                .Select(parameter => parameter.IsRef ? $"ref {parameter.Name}" : parameter.Name),
            .. Split(call.Last).Select(Declared.Parse).Select(parameter => $"{parameter.Name}: {parameter.Name}"),
            .. NamedArguments(own),
        ];
        AddCall(lines, $"        => CurrentUi.{call.Name}(", arguments, ");");
        lines.Add("");
    }

    Close(lines);
    Write(path, lines);
}

// The quiet calls on Ui<Command>.
void WriteQuietComponents()
{
    List<string> lines = Heading("the controls an app of commands can give no command");
    lines.Add("""
        /// <summary>
        /// A control that keeps its own value, given no command: the window renders again when it changes, as after any
        /// command, and nothing else happens. Give it one, <c>ui.DateField(holiday, HolidayChangedCommand)</c>, to run
        /// code of your own when it changes.
        /// </summary>
        public static class QuietComponents
        {
        """);
    foreach (QuietCall quiet in quietCalls)
    {
        AddQuietCall(lines, quiet, inlined: false, "public static", "ui", ["this Ui<Command> ui", quiet.Parameters]);
    }

    Close(lines);
    Write("src/CushtyUI.Components/QuietComponents.g.cs", lines);
}

// The quiet calls, bare, on a page or an app of commands.
void WriteQuietHost(string path, string type)
{
    List<string> lines = Heading("stateful controls given no command on Command hosts");
    lines.AddRange([$"public abstract partial class {type}", "{"]);
    foreach (QuietCall quiet in quietCalls)
    {
        AddQuietCall(lines, quiet, inlined: true, "protected", "CurrentUi", Split(quiet.Parameters));
    }

    Close(lines);
    Write(path, lines);
}

void AddQuietCall(
    List<string> lines, QuietCall quiet, bool inlined, string modifiers, string target, string[] parameters)
{
    Setting[] own = SettingsOf(quiet.Parameters);
    AddInheritdoc(lines, $"UiComponents.{quiet.Name}{{TMsg}}");
    bool opens = elementCalls.Any(call => call.Name == quiet.Name && call.Opens);
    if (opens)
    {
        lines.Add("    [Opens]");
    }

    if (inlined)
    {
        lines.Add("    [MethodImpl(MethodImplOptions.AggressiveInlining)]");
    }

    string owner = target == "ui" ? "ui" : "";
    lines.Add($"    {modifiers} {Kind(opens)}<Command> {quiet.Name}(");
    lines.Add(OnePerLine(
        [.. parameters, .. own.Select(setting => Parameter(setting, "Command", owner)), .. callerParameters],
        "        ") + ")");
    lines.Add($"        => {target}.{quiet.Name}(");
    lines.Add($"            {quiet.Forward},");
    lines.Add("            default(Command),");
    if (quiet.Rest != "")
    {
        lines.Add($"            {quiet.Rest},");
    }

    lines.Add(OnePerLine(NamedArguments(own), "            ") + ");");
    lines.Add("");
}

// Element's setters again for a value that may be absent, and the switches for a bool.
void WriteOptional()
{
    List<string> lines =
    [
        "// <auto-generated/> by eng/ui-settings.cs: each setter's overload for a value that may be absent.",
        "// Change the lists there and run it again, not this file.",
        "#nullable enable",
        "using CushtyUI.Motion;",
        "using CushtyUI.Platform;",
        "using CushtyUI.Text;",
        "",
        "namespace CushtyUI;",
        "",
        "public readonly partial struct Element<TMsg>",
        "{",
    ];
    // The setters these stand for, where they take a large value by reference or have more to give.
    string[] byReference = ["BoxShadow", "Transition", "SpringSpec"];
    Dictionary<string, string> given = new()
    {
        ["Grow"] = "float",
        ["Share"] = "float",
        ["Scrollbars"] = "float, bool",
    };
    foreach ((string name, string type) in optional)
    {
        string taken = byReference.Contains(type) ? $"in {type}" : type;
        lines.Add($"""
                /// <summary>As <see cref="{name}({taken})"/> when <paramref name="value"/> has one; null leaves the
                /// element as it is.</summary>
                public Element<TMsg> {name}({type}? value) => value.HasValue ? {name}(value.Value) : this;

            """);
    }

    foreach (string name in switches)
    {
        lines.Add($"""
                /// <summary>As <see cref="{name}({given.GetValueOrDefault(name)})"/> when <paramref name="on"/> is true; false leaves the element
                /// as it is.</summary>
                public Element<TMsg> {name}(bool on) => on ? {name}() : this;

            """);
    }

    Close(lines);
    Write("src/CushtyUI/UI/Element.Optional.g.cs", lines);
}

// A file's first lines, with any usings of its own in their place in the alphabet.
List<string> Heading(string what, params string[] ownUsings)
{
    string[] usings = ["CushtyUI.Motion", "CushtyUI.Platform", "CushtyUI.Text", .. ownUsings];
    return
    [
        $"// <auto-generated/> by eng/ui-settings.cs: {what}.",
        "// Change the lists there and run it again, not this file.",
        "#nullable enable",
        "using System.Runtime.CompilerServices;",
        .. usings.Order(StringComparer.Ordinal).Select(name => $"using {name};"),
        "",
        "namespace CushtyUI;",
        "",
    ];
}

// What a call says of itself: that it opens, gives its own id, and is inlined.
void AddMarkers(List<string> lines, Call call, bool inlined, bool remarks = true)
{
    if (call.Opens && remarks)
    {
        lines.Add("    /// <remarks>Opens a child scope. Put its children in a <c>using</c> block.</remarks>");
    }

    if (setsId.Contains(call.Name))
    {
        lines.Add("    [SetsId]");
    }

    if (call.Opens)
    {
        lines.Add("    [Opens]");
    }

    if (inlined)
    {
        lines.Add("    [MethodImpl(MethodImplOptions.AggressiveInlining)]");
    }
}

// A call's body: the element from its Core method, each setting given applied to it, and the element returned.
void AddBody(
    List<string> lines, Call call, Setting[] own, string forward, Func<Setting, string> actionOf, string open)
{
    lines.Add("    {");
    AddCall(
        lines,
        $"        Element<TMsg> element = {call.Name}Core(",
        [.. Split(forward), "callerFile", "callerLine", "callerMember"],
        ");");
    foreach (Setting setting in own)
    {
        lines.Add("");
        if (setting.IsLabel)
        {
            lines.Add($"        {actionOf(setting)};");
        }
        else
        {
            lines.Add($"        if ({setting.Name}.HasValue)");
            lines.Add("        {");
            lines.Add($"            {actionOf(setting)};");
            lines.Add("        }");
        }
    }

    lines.Add("");
    lines.Add($"        return {call.Returns ?? (call.Opens ? open : "element")};");
    lines.Add("    }");
}

// A call on one line, or with its arguments under it where that is past 120 columns.
void AddCall(List<string> lines, string opening, string[] arguments, string end)
{
    string line = opening + string.Join(", ", arguments) + end;
    if (line.Length <= Columns)
    {
        lines.Add(line);
        return;
    }

    lines.Add(opening);
    lines.Add(Packed(arguments, "            ", end));
}

void AddInheritdoc(List<string> lines, string cref)
{
    if (FitsInheritdoc(cref))
    {
        lines.Add($"    /// <inheritdoc cref=\"{cref}\"/>");
        return;
    }

    int bracket = cref.IndexOf('(');
    string[] types = Split(cref[(bracket + 1)..^1]);
    lines.Add($"    /// <inheritdoc cref=\"{cref[..bracket]}(");
    lines.AddRange(types[..^1].Select(type => $"    ///     {type},"));
    lines.Add($"    ///     {types[^1]})\"/>");
}

static bool FitsInheritdoc(string cref) => $"    /// <inheritdoc cref=\"{cref}\"/>".Length <= Columns;

static bool IsOnlyOne(Call call, Call[] among) => among.Count(other => other.Name == call.Name) == 1;

// The settings a call takes: all but those it has a parameter of its own for.
Setting[] SettingsOf(string parameters)
{
    HashSet<string> own = [.. Split(parameters).Select(part => Declared.Parse(part).Name)];
    return [.. settings.Where(setting => !own.Contains(setting.Name))];
}

// A setting's parameter, left out by default. A label takes a string or $"..." formatted into the render's text,
// label: $"Remove {name}", from the Ui its handler is made with: the method's own (owner "") or its ui parameter.
static string Parameter(Setting setting, string message, string owner)
{
    string type = setting.Type.Replace("TMsg", message);
    return setting.IsLabel
        ? $"[InterpolatedStringHandlerArgument(\"{owner}\")] {type} {setting.Name} = default"
        : $"{type} {setting.Name} = null";
}

string[] NamedArguments(Setting[] own) =>
    [.. own.Select(setting => $"{setting.Name}: {setting.Name}"), .. callerArguments];

static string Kind(bool opens) => opens ? "Container" : "Element";

// A call, and where it takes one text as ReadOnlySpan<char>, a twin taking $"..." straight, as Text does:
// MenuItem($"Add {word}", ...) formats into the render's own text where it needed Format($"...") before; and one taking
// a Phrase, a key of the app's Strings with holes, MenuItem(Strings.AddWord(word), ...). A call taking two texts
// (MessageBox's title and text) keeps Format, since one render's text holds one being formatted.
static IEnumerable<Call> WithFormatted(Call call)
{
    yield return call;
    const string TextType = "ReadOnlySpan<char> ";
    string[] parameters = Split(call.Parameters);
    string[] texts = [.. parameters.Where(part => part.StartsWith(TextType, StringComparison.Ordinal))];
    if (call.Name is "Text" or "Span" || texts.Length != 1 || texts[0].Contains('='))
    {
        yield break;
    }

    string text = texts[0][TextType.Length..];
    yield return Twin(Handler + text, $"Format(ref {text})");
    yield return Twin($"Phrase {text}", $"Format({text})");

    // The twin's docs are the call's.
    Call Twin(string parameter, string argument) => call with
    {
        Parameters = string.Join(", ", parameters.Select(part => part == texts[0] ? parameter : part)),
        Forward = string.Join(", ", Split(call.Forward).Select(part => part == text ? argument : part)),
        DocumentedBy = call,
    };
}

// A call's help: its Core method's, written out. An inheritdoc of it would show nothing in an app's editor, which
// can't see the method, as it isn't public.
string[] HelpOf(Call call, string[] firstTypes)
{
    MethodDeclarationSyntax[] named = [.. coreMethods[$"{call.Name}Core"]];
    string types = CoreTypes(call, firstTypes);
    MethodDeclarationSyntax method = named.FirstOrDefault(core => named.Length == 1 || TypesOf(core) == types)
        ?? throw new InvalidOperationException(
            $"No {call.Name}Core({types}); there is {string.Join("; ", named.Select(TypesOf))}.");
    string[] help =
    [
        .. method.GetLeadingTrivia().ToFullString().Split('\n').Select(line => line.Trim())
            .Where(line => line.StartsWith("///", StringComparison.Ordinal)).Select(line => $"    {line}"),
    ];
    return help.Any(line => line.Contains("<summary>"))
        ? help
        : throw new InvalidOperationException($"{call.Name}Core({types}) has no summary for {call.Name} to show.");
}

static string TypesOf(MethodDeclarationSyntax method) =>
    string.Join(", ", method.ParameterList.Parameters.Select(parameter => Plain(parameter.Type!.ToString())));

static string Plain(string type) => Declared.InCref(type).Replace("CushtyUI.Imaging.", "").Replace("ref ", "");

// Every method that makes a generated call's element, by its name.
static ILookup<string, MethodDeclarationSyntax> ReadCoreMethods() =>
    new[] { "src/CushtyUI/UI", "src/CushtyUI.Components" }
        .SelectMany(folder => Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
        .Where(file => !file.EndsWith(".g.cs", StringComparison.Ordinal) && !Regex.IsMatch(file, @"[\\/](bin|obj)[\\/]"))
        .SelectMany(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetRoot().DescendantNodes())
        .OfType<MethodDeclarationSyntax>()
        .Where(method => method.Identifier.Text.EndsWith("Core", StringComparison.Ordinal))
        .ToLookup(method => method.Identifier.Text);

// The types of a call's Core method: of what it is passed.
static string CoreTypes(Call call, string[] firstTypes)
{
    Call documented = call.DocumentedBy ?? call;
    var types = Split(documented.Parameters).Concat(Split(documented.Last)).Select(Declared.Parse)
        .ToDictionary(parameter => parameter.Name, parameter => parameter.CrefType);
    IEnumerable<string> passed = Split(documented.Forward).Select(argument => argument.Replace("ref ", ""))
        .Select(argument => argument == "default" ? "ReadOnlySpan{char}" : types[argument]);
    return string.Join(", ", [.. firstTypes, .. passed.Select(Plain), "string", "int", "string"]);
}

// The cref of the Ui<TMsg> or UiComponents method a page's or an app's call forwards to.
static string HostCref(Call call, Setting[] own, bool isComponent, string message, Call[] hosted)
{
    string method = isComponent ? $"UiComponents.{call.Name}{{TMsg}}" : $"Ui{{{message}}}.{call.Name}";
    string[] types =
    [
        .. isComponent ? ["Ui{TMsg}"] : Array.Empty<string>(),
        .. Split((call.DocumentedBy ?? call).Parameters).Select(Declared.Parse)
            .Select(parameter => parameter.CrefType.Replace("CushtyUI.Imaging.", "")),
        .. own.Select(setting => Declared.InCref(setting.Type)),
        .. Split((call.DocumentedBy ?? call).Last).Select(Declared.Parse).Select(parameter => parameter.CrefType),
        "string",
        "int",
        "string",
    ];
    string cref = $"{method}({string.Join(", ", types)})";
    if (!isComponent)
    {
        cref = cref.Replace("TMsg", message);
    }

    return !FitsInheritdoc(cref) && IsOnlyOne(call, hosted) ? method : cref;
}

// A list's items, split at the commas between them, not those inside <>, () or [].
static string[] Split(string list)
{
    var parts = new List<string>();
    int depth = 0;
    int start = 0;
    for (int i = 0; i < list.Length; i++)
    {
        switch (list[i])
        {
            case '<' or '(' or '[':
                depth++;
                break;
            case '>' or ')' or ']':
                depth--;
                break;
            case ',' when depth == 0:
                parts.Add(list[start..i].Trim());
                start = i + 1;
                break;
        }
    }

    if (list[start..].Trim() is { Length: > 0 } last)
    {
        parts.Add(last);
    }

    return [.. parts];
}

static string OnePerLine(string[] items, string indent) => indent + string.Join(",\n" + indent, items);

// Items joined with commas, as many to a line as fit, each line starting at the indent.
static string Packed(string[] items, string indent, string end)
{
    var lines = new List<string>();
    string line = indent;
    for (int i = 0; i < items.Length; i++)
    {
        string text = items[i] + (i < items.Length - 1 ? "," : end);
        if (line != indent && line.Length + 1 + text.Length > Columns)
        {
            lines.Add(line);
            line = indent;
        }

        line += line == indent ? text : " " + text;
    }

    lines.Add(line);
    return string.Join("\n", lines);
}

// The type's closing brace, straight after its last member.
static void Close(List<string> lines)
{
    while (lines[^1] == "")
    {
        lines.RemoveAt(lines.Count - 1);
    }

    lines[^1] = lines[^1].TrimEnd('\r', '\n');
    lines.Add("}");
}

static void Write(string path, List<string> lines)
{
    string text = string.Join("\n", lines).ReplaceLineEndings("\n") + "\n";
    File.WriteAllText(path, text);
    Console.WriteLine($"{path}: {text.Length:N0} bytes");
}

// An element call: its name, its own parameters, how they're passed on to its Core method, whether it opens, what it
// returns where that isn't the element, and the call whose docs it shows where it is a twin of one. Last is a
// parameter added since, after the settings: before them it would take the place of an id given by position.
internal sealed record Call(
    string Name,
    string Parameters = "",
    string Forward = "",
    bool Opens = false,
    string? Returns = null,
    Call? DocumentedBy = null,
    string Last = "");

// A control given no command: its parameters without one, and how they're passed on.
// Forward goes before the command, Rest after it.
internal sealed record QuietCall(string Name, string Parameters, string Forward, string Rest = "");

internal sealed record Setting(string Name, string Type, string Action, string ComponentAction)
{
    public bool IsLabel => Type.StartsWith("UiLabel", StringComparison.Ordinal);
}

// A parameter as declared, without its attribute and default.
internal sealed record Declared(string Type, string Name)
{
    public bool IsRef => Type.StartsWith("ref ", StringComparison.Ordinal);

    public string CrefType => InCref(Type);

    public static Declared Parse(string parameter)
    {
        string plain = Regex.Replace(parameter, @"^\[[^\]]*\]\s*", "").Split('=')[0].Trim();
        int space = plain.LastIndexOf(' ');
        return new Declared(plain[..space], plain[(space + 1)..]);
    }

    // A type as a cref writes it.
    public static string InCref(string type) => type.Replace('<', '{').Replace('>', '}');
}
