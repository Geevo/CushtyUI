using System.Globalization;
using System.Runtime.InteropServices;

namespace CushtyUI.Platform.Cocoa;

// The element objects: CushtyUI's own NSAccessibilityElement, each answering for one element of the tree by the id it
// was made for. One that has left the tree answers nothing.
internal sealed unsafe partial class CocoaAccessibilityBridge
{
    private static nint ElementClass()
    {
        if (s_elementClass != 0)
        {
            return s_elementClass;
        }

        Objc.Load();
        nint type = Objc.NewClass("NSAccessibilityElement", "CushtyAccessibilityElement");
        Getter(type, "accessibilityRole", &GetRole);
        Getter(type, "accessibilitySubrole", &GetSubrole);
        Getter(type, "accessibilityRoleDescription", &GetRoleDescription);
        Getter(type, "accessibilityLabel", &GetLabel);
        Getter(type, "accessibilityValue", &GetValue);
        Getter(type, "accessibilityHelp", &GetHelp);
        Getter(type, "accessibilityIdentifier", &GetIdentifier);
        Getter(type, "accessibilityParent", &GetParent);
        Getter(type, "accessibilityChildren", &GetChildren);
        Getter(type, "accessibilityWindow", &GetWindow);
        Getter(type, "accessibilityTopLevelUIElement", &GetWindow);
        Getter(type, "accessibilityMinValue", &GetMinValue);
        Getter(type, "accessibilityMaxValue", &GetMaxValue);
        Getter(type, "accessibilitySelectedText", &GetSelectedText);
        Flag(type, "isAccessibilityElement", &IsElement);
        Flag(type, "isAccessibilityEnabled", &IsEnabled);
        Flag(type, "isAccessibilityFocused", &IsFocused);
        Flag(type, "isAccessibilitySelected", &IsSelected);
        Flag(type, "isAccessibilityExpanded", &IsExpanded);
        Flag(type, "accessibilityPerformPress", &Press);
        Flag(type, "accessibilityPerformIncrement", &Increment);
        Flag(type, "accessibilityPerformDecrement", &Decrement);
        Objc.AddMethod(
            type, "accessibilityFrame", (delegate* unmanaged<nint, nint, NSRect>)&GetFrame, "{CGRect=dddd}@:");
        Objc.AddMethod(
            type, "accessibilityNumberOfCharacters", (delegate* unmanaged<nint, nint, nint>)&GetCharacterCount, "q@:");
        Objc.AddMethod(
            type, "accessibilitySelectedTextRange", (delegate* unmanaged<nint, nint, NSRange>)&GetSelectedRange,
            "{_NSRange=QQ}@:");
        Objc.AddMethod(
            type, "setAccessibilitySelectedTextRange:", (delegate* unmanaged<nint, nint, NSRange, void>)&Select,
            "v@:{_NSRange=QQ}");
        Objc.AddMethod(type, "setAccessibilityValue:", (delegate* unmanaged<nint, nint, nint, void>)&SetValue, "v@:@");
        Objc.AddMethod(
            type, "setAccessibilityFocused:", (delegate* unmanaged<nint, nint, byte, void>)&SetFocused, "v@:c");
        Objc.AddMethod(
            type, "setAccessibilityExpanded:", (delegate* unmanaged<nint, nint, byte, void>)&SetExpanded, "v@:c");
        Objc.AddMethod(
            type, "isAccessibilitySelectorAllowed:", (delegate* unmanaged<nint, nint, nint, byte>)&Allowed, "c@::");
        Objc.Register(type);
        return s_elementClass = type;
    }

    private static void Getter(nint type, string selector, delegate* unmanaged<nint, nint, nint> method) =>
        Objc.AddMethod(type, selector, method, "@@:");

    private static void Flag(nint type, string selector, delegate* unmanaged<nint, nint, byte> method) =>
        Objc.AddMethod(type, selector, method, "c@:");

    // The element an object answers for, while it's in the tree.
    private static bool TryNode(nint self, out CocoaAccessibilityBridge bridge, out int index)
    {
        index = -1;
        if (s_bridge is not { } current)
        {
            bridge = null!;
            return false;
        }

        bridge = current;
        return bridge._ids.TryGetValue(self, out int visualId) && bridge.Current.TryGet(visualId, out index);
    }

    private static SemanticNode NodeAt(CocoaAccessibilityBridge bridge, int index) => bridge._snapshot.Nodes[index];

    // ---- Roles -------------------------------------------------------------------------------------------------

    // AppKit's role and subrole for each of the tree's roles; null where there is no subrole.
    internal static (string Role, string? Subrole) RoleOf(SemanticNode node) => node.Role switch
    {
        Role.Button => ("AXButton", null),
        Role.Link => ("AXLink", null),
        Role.Checkbox => ("AXCheckBox", null),
        Role.Switch => ("AXCheckBox", "AXSwitch"),
        Role.RadioButton => ("AXRadioButton", null),
        Role.RadioGroup => ("AXRadioGroup", null),
        Role.Slider => ("AXSlider", null),
        Role.SpinButton => ("AXIncrementor", null),
        Role.ProgressBar => ("AXProgressIndicator", null),
        Role.Separator => ("AXSplitter", null),
        Role.TextField => node.MultiLine ? ("AXTextArea", null) : ("AXTextField", null),
        Role.PasswordText => ("AXTextField", "AXSecureTextField"),
        Role.ComboBox => ("AXComboBox", null),
        Role.Text => ("AXStaticText", null),
        Role.Heading => ("AXHeading", null),
        Role.Image => ("AXImage", null),
        Role.List or Role.ListBox => ("AXList", null),
        Role.Option => ("AXStaticText", null),
        Role.ListItem => ("AXGroup", null),
        Role.ScrollView => ("AXScrollArea", null),
        Role.Menu => ("AXMenu", null),
        Role.MenuBar => ("AXMenuBar", null),
        Role.MenuItem or Role.CheckMenuItem or Role.RadioMenuItem => ("AXMenuItem", null),
        Role.TabList => ("AXTabGroup", null),
        Role.Tab => ("AXRadioButton", "AXTabButton"),
        Role.Tree => ("AXOutline", null),
        Role.TreeItem => ("AXRow", "AXOutlineRow"),
        Role.Table => ("AXTable", null),
        Role.TableRow => ("AXRow", "AXTableRow"),
        Role.TableCell or Role.ColumnHeader => ("AXCell", null),
        Role.ToolBar => ("AXToolbar", null),
        Role.Tooltip => ("AXGroup", "AXUserInterfaceTooltip"),
        Role.Dialog => ("AXGroup", "AXApplicationDialog"),
        Role.Alert => ("AXGroup", "AXApplicationAlertDialog"),
        Role.Status or Role.Notification => ("AXGroup", "AXApplicationStatus"),
        Role.Log => ("AXGroup", "AXApplicationLog"),
        Role.Document => ("AXGroup", "AXDocument"),
        Role.Article => ("AXGroup", "AXDocumentArticle"),
        Role.Main => ("AXGroup", "AXLandmarkMain"),
        Role.Navigation => ("AXGroup", "AXLandmarkNavigation"),
        Role.Region => ("AXGroup", "AXLandmarkRegion"),
        Role.Complementary => ("AXGroup", "AXLandmarkComplementary"),
        _ => ("AXGroup", null),
    };

    // What a press does something to: a click on it, as the app's own input.
    private static bool Pressable(Role role) => role is Role.Button or Role.Link or Role.MenuItem
        or Role.CheckMenuItem or Role.RadioMenuItem or Role.Checkbox or Role.Switch or Role.RadioButton or Role.Tab
        or Role.Option or Role.ComboBox or Role.TreeItem or Role.ListItem or Role.TableRow;

    private static bool Ranged(Role role) =>
        role is Role.Slider or Role.ProgressBar or Role.SpinButton or Role.Separator;

    private static bool Steps(Role role) => role is Role.Slider or Role.SpinButton or Role.Separator;

    private static bool Editable(Role role) =>
        role is Role.TextField or Role.PasswordText or Role.ComboBox or Role.SpinButton;

    private static bool Toggles(Role role) => role is Role.Checkbox or Role.Switch or Role.CheckMenuItem;

    [UnmanagedCallersOnly]
    private static nint GetRole(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return Objc.String("AXUnknown");
        }

        return Objc.String(RoleOf(NodeAt(bridge, index)).Role);
    }

    [UnmanagedCallersOnly]
    private static nint GetSubrole(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        return RoleOf(NodeAt(bridge, index)).Subrole is { } subrole ? Objc.String(subrole) : 0;
    }

    [UnmanagedCallersOnly]
    private static nint GetRoleDescription(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        (string role, string? subrole) = RoleOf(NodeAt(bridge, index));
        return Native.RoleDescription(Objc.String(role), subrole == null ? 0 : Objc.String(subrole));
    }

    [UnmanagedCallersOnly]
    private static nint GetLabel(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        string name = NodeAt(bridge, index).Name;
        return name.Length == 0 ? 0 : Objc.String(name);
    }

    [UnmanagedCallersOnly]
    private static nint GetHelp(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        string description = NodeAt(bridge, index).Description;
        return description.Length == 0 ? 0 : Objc.String(description);
    }

    [UnmanagedCallersOnly]
    private static nint GetIdentifier(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        return Objc.String(AutomationId(NodeAt(bridge, index)));
    }

    // ---- Values ------------------------------------------------------------------------------------------------

    /// <summary>
    /// What an element's AXValue is: its text for text (a password's as dots), its number for what has a range, 0,
    /// 1 or 2 (mixed) for what toggles, 1 for the chosen radio button or tab, a heading's level; null otherwise.
    /// </summary>
    internal static object? ValueOf(SemanticNode node)
    {
        Role role = node.Role;
        if (role == Role.PasswordText)
        {
            return new string('•', node.Value?.Length ?? 0);
        }

        if (role is Role.TextField or Role.ComboBox)
        {
            return node.Value ?? "";
        }

        if (Ranged(role))
        {
            return NumberOf(node);
        }

        if (Toggles(role))
        {
            if (node.Is(SemanticState.Mixed))
            {
                return 2;
            }

            return node.Is(SemanticState.Checked) ? 1 : 0;
        }

        if (role is Role.RadioButton or Role.RadioMenuItem or Role.Tab)
        {
            return node.Is(SemanticState.Checked) || node.Is(SemanticState.Selected) ? 1 : 0;
        }

        if (role == Role.Heading)
        {
            return node.Level;
        }

        if (role is Role.Text or Role.Option)
        {
            return node.Name;
        }

        return null;
    }

    private static double NumberOf(SemanticNode node)
    {
        if (!double.IsNaN(node.Number))
        {
            return node.Number;
        }

        return double.TryParse(node.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            ? number
            : node.Min;
    }

    private static nint ToObject(object? value) => value switch
    {
        string text => Objc.String(text),
        int whole => Objc.Send(Objc.Class("NSNumber"), Objc.Sel("numberWithInteger:"), whole),
        double number => Objc.Send(Objc.Class("NSNumber"), Objc.Sel("numberWithDouble:"), number),
        _ => 0,
    };

    [UnmanagedCallersOnly]
    private static nint GetValue(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        return ToObject(ValueOf(NodeAt(bridge, index)));
    }

    [UnmanagedCallersOnly]
    private static nint GetMinValue(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        SemanticNode node = NodeAt(bridge, index);
        return Ranged(node.Role) ? ToObject(node.Min) : 0;
    }

    [UnmanagedCallersOnly]
    private static nint GetMaxValue(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        SemanticNode node = NodeAt(bridge, index);
        return Ranged(node.Role) ? ToObject(node.Max) : 0;
    }

    [UnmanagedCallersOnly]
    private static nint GetCharacterCount(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        return NodeAt(bridge, index).Value?.Length ?? 0;
    }

    // A text field's selection, from its anchor to its caret, as a start and a length.
    internal static NSRange SelectionOf(SemanticNode node)
    {
        if (node.Caret < 0)
        {
            return new NSRange(NSRange.NotFound, 0);
        }

        int anchor = node.Anchor < 0 ? node.Caret : node.Anchor;
        int start = Math.Min(anchor, node.Caret);
        return new NSRange((nuint)start, (nuint)Math.Abs(node.Caret - anchor));
    }

    [UnmanagedCallersOnly]
    private static NSRange GetSelectedRange(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return new NSRange(NSRange.NotFound, 0);
        }

        return SelectionOf(NodeAt(bridge, index));
    }

    [UnmanagedCallersOnly]
    private static nint GetSelectedText(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        SemanticNode node = NodeAt(bridge, index);
        NSRange range = SelectionOf(node);
        if (range.Location == NSRange.NotFound || node.Value == null || node.Role == Role.PasswordText)
        {
            return 0;
        }

        int start = Math.Min((int)range.Location, node.Value.Length);
        int length = Math.Min((int)range.Length, node.Value.Length - start);
        return Objc.String(node.Value.AsSpan(start, length));
    }

    // ---- States ------------------------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static byte IsElement(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        return Exposed(NodeAt(bridge, index).Role) ? (byte)1 : (byte)0;
    }

    [UnmanagedCallersOnly]
    private static byte IsEnabled(nint self, nint selector) => State(self, SemanticState.Disabled) ? (byte)0 : (byte)1;

    [UnmanagedCallersOnly]
    private static byte IsFocused(nint self, nint selector) => State(self, SemanticState.Focused) ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly]
    private static byte IsSelected(nint self, nint selector) =>
        State(self, SemanticState.Selected) ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly]
    private static byte IsExpanded(nint self, nint selector) =>
        State(self, SemanticState.Expanded) ? (byte)1 : (byte)0;

    private static bool State(nint self, SemanticState state) =>
        TryNode(self, out CocoaAccessibilityBridge bridge, out int index) && NodeAt(bridge, index).Is(state);

    // ---- Where it is -------------------------------------------------------------------------------------------

    [UnmanagedCallersOnly]
    private static nint GetParent(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        Snapshot snapshot = bridge._snapshot;
        int parent = snapshot.Nodes[index].Parent;
        if (parent < 0)
        {
            return 0;
        }

        // A window's top elements are its view's children.
        if (snapshot.Nodes[parent].Parent < 0 && bridge.WindowOfRoot(snapshot.Nodes[parent].VisualId) is { } window)
        {
            return window.View;
        }

        return bridge.ElementFor(snapshot.Nodes[parent].VisualId);
    }

    [UnmanagedCallersOnly]
    private static nint GetChildren(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        return bridge.ChildrenOf(index);
    }

    [UnmanagedCallersOnly]
    private static nint GetWindow(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        int root = bridge._snapshot.RootOf(index);
        return bridge.WindowOfRoot(bridge._snapshot.Nodes[root].VisualId) is { } window ? window.Handle : 0;
    }

    [UnmanagedCallersOnly]
    private static NSRect GetFrame(nint self, nint selector)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return default;
        }

        int root = bridge._snapshot.RootOf(index);
        RectF bounds = NodeAt(bridge, index).Bounds;
        if (bridge.WindowOfRoot(bridge._snapshot.Nodes[root].VisualId) is not { } window)
        {
            return new NSRect(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        }

        return window.ToScreen(bounds.X, bounds.Y, bounds.Width, bounds.Height);
    }

    // ---- What a client does ------------------------------------------------------------------------------------

    // The selectors of actions and settings, looked up once AppKit is open.
    private static class Asked
    {
        public static readonly nint Press = Objc.Sel("accessibilityPerformPress");
        public static readonly nint Increment = Objc.Sel("accessibilityPerformIncrement");
        public static readonly nint Decrement = Objc.Sel("accessibilityPerformDecrement");
        public static readonly nint SetValue = Objc.Sel("setAccessibilityValue:");
        public static readonly nint SetFocused = Objc.Sel("setAccessibilityFocused:");
        public static readonly nint SetExpanded = Objc.Sel("setAccessibilityExpanded:");
        public static readonly nint SetSelection = Objc.Sel("setAccessibilitySelectedTextRange:");
    }

    /// <summary>Whether an element takes an action or a setting: each by what its role does.</summary>
    internal static bool Allows(SemanticNode node, nint selector)
    {
        Role role = node.Role;
        bool enabled = !node.Is(SemanticState.Disabled);
        if (selector == Asked.Press)
        {
            return enabled && Pressable(role);
        }

        if (selector == Asked.Increment || selector == Asked.Decrement)
        {
            return enabled && Steps(role);
        }

        if (selector == Asked.SetValue)
        {
            return enabled && (Editable(role) || role == Role.Slider);
        }

        if (selector == Asked.SetSelection)
        {
            return Editable(role);
        }

        if (selector == Asked.SetFocused)
        {
            return node.Is(SemanticState.Focusable);
        }

        if (selector == Asked.SetExpanded)
        {
            return enabled && node.Is(SemanticState.Expandable);
        }

        return true;
    }

    [UnmanagedCallersOnly]
    private static byte Allowed(nint self, nint selector, nint asked)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        return Allows(NodeAt(bridge, index), asked) ? (byte)1 : (byte)0;
    }

    // Runs an action on the element's id once the app thread is between batches.
    private static byte Queue(nint self, Func<ISemanticActions, int, bool> action)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return 0;
        }

        int visualId = NodeAt(bridge, index).VisualId;
        ISemanticActions actions = bridge._actions;
        bridge.Enqueue(() => action(actions, visualId));
        return 1;
    }

    [UnmanagedCallersOnly]
    private static byte Press(nint self, nint selector) => Queue(self, static (actions, id) => actions.Activate(id));

    [UnmanagedCallersOnly]
    private static byte Increment(nint self, nint selector) =>
        Queue(self, static (actions, id) => actions.Step(id, 1));

    [UnmanagedCallersOnly]
    private static byte Decrement(nint self, nint selector) =>
        Queue(self, static (actions, id) => actions.Step(id, -1));

    [UnmanagedCallersOnly]
    private static void SetFocused(nint self, nint selector, byte focused)
    {
        if (focused != 0)
        {
            Queue(self, static (actions, id) => actions.Focus(id));
        }
    }

    [UnmanagedCallersOnly]
    private static void SetExpanded(nint self, nint selector, byte expanded)
    {
        bool expand = expanded != 0;
        Queue(self, (actions, id) => actions.Expand(id, expand));
    }

    [UnmanagedCallersOnly]
    private static void SetValue(nint self, nint selector, nint value)
    {
        if (!TryNode(self, out CocoaAccessibilityBridge bridge, out int index))
        {
            return;
        }

        Role role = NodeAt(bridge, index).Role;
        if (role == Role.Slider)
        {
            double number = Objc.SendDouble(value, Objc.Sel("doubleValue"));
            Queue(self, (actions, id) => actions.SetValue(id, number));
            return;
        }

        string text = Objc.Text(value);
        Queue(self, (actions, id) => actions.SetText(id, text));
    }

    [UnmanagedCallersOnly]
    private static void Select(nint self, nint selector, NSRange range)
    {
        if (range.Location == NSRange.NotFound)
        {
            return;
        }

        int anchor = (int)range.Location;
        int caret = anchor + (int)range.Length;
        Queue(self, (actions, id) => actions.Select(id, anchor, caret));
    }
}
