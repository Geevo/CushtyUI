# Drives a CushtyUI app over AT-SPI as a screen reader would, from outside the process.
# Usage: python3 -I AtSpiCheck.py <bus name of the app> [settings|naming|disabled]. Exit 77: no AT-SPI here (skip).
import os, sys, time
try:
    import gi, warnings
    warnings.simplefilter("ignore", DeprecationWarning)
    gi.require_version('Atspi', '2.0')
    from gi.repository import Atspi, GLib
except Exception as e:
    print("skip:", e)
    sys.exit(77)

# How long an app may take to answer before a call fails, 0.8 s unless set: with the machine busy, an app that works is
# quiet for longer now and then (a 3 s pause ended this check).
Atspi.set_timeout(10000, 15000)

bus = sys.argv[1]
mode = sys.argv[2] if len(sys.argv) > 2 else "settings"
events = []

def ours(o):
    try:
        return o.get_process_id() == os.getppid()
    except Exception:
        return False

def on_event(e):
    try:
        name = e.source.get_name()
    except Exception:
        name = "?"
    if ours(e.source):
        line = f"{e.type} {e.detail1} {name!r}"
        if isinstance(e.any_data, str):
            line += f" {e.any_data!r}"
        events.append(line)

listener = Atspi.EventListener.new(on_event)
for t in ["object:state-changed:focused", "object:state-changed:checked", "object:property-change:accessible-value",
          "object:text-changed", "object:children-changed", "object:text-caret-moved"]:
    listener.register(t)

def pump(seconds=0.3):
    ctx = GLib.MainContext.default()
    end = time.time() + seconds
    while time.time() < end:
        while ctx.iteration(False):
            pass
        time.sleep(0.01)

def owner(a):
    # libatspi has no getter for an application's bus name; the D-Bus daemon maps it to a process,
    # and the app is the process that started this script.
    try:
        return bus if a.get_process_id() == os.getppid() else None
    except GLib.Error:
        return None

def find_app():
    for _ in range(100):
        desk = Atspi.get_desktop(0)
        for i in range(desk.get_child_count()):
            a = desk.get_child_at_index(i)
            if a is not None and owner(a) == bus:
                return a
        time.sleep(0.05)
    raise SystemExit(f"app {bus} never appeared on the desktop")

def states(o):
    return " ".join(sorted(s.value_nick for s in o.get_state_set().get_states()))

def walk(o, d, out):
    out.append("  " * d + f"{o.get_role_name()} {o.get_name()!r} [{states(o)}]")
    for i in range(o.get_child_count()):
        walk(o.get_child_at_index(i), d + 1, out)

def find(o, name, role=None):
    if o.get_name() == name and (role is None or o.get_role_name() == role):
        return o
    for i in range(o.get_child_count()):
        r = find(o.get_child_at_index(i), name, role)
        if r is not None:
            return r
    return None

def check(cond, what):
    if not cond:
        print("FAIL:", what)
        sys.exit(1)

app = find_app()
dump = []
walk(app, 0, dump)
print("\n".join(dump))
check(app.get_role_name() == "application", "the root is an application")
check(app.get_toolkit_name() == "CushtyUI", "toolkit name")

def related(o, kind):
    for r in o.get_relation_set():
        if r.get_relation_type() == kind:
            return [r.get_target(i) for i in range(r.get_n_targets())]
    return []

if mode == "naming":
    R = Atspi.RelationType
    sliders = [find(app, "Volume", "slider"), find(app, "Zoom", "slider")]
    check(all(s is not None for s in sliders), "both sliders are named by their own row's label")
    for s, label in zip(sliders, ["Volume", "Zoom"]):
        targets = related(s, R.LABELLED_BY)
        check(len(targets) == 1 and targets[0].get_name() == label and targets[0].get_role_name() == "label",
              f"{label} slider is labelled by its label")
        back = related(targets[0], R.LABEL_FOR)
        check(any(b.get_role_name() == "slider" and b.get_name() == label for b in back), f"{label} label is the label for its slider")
    check(find(app, "Explicit", "slider") is not None, "Label() wins over LabelledBy")
    check(find(app, "Full name", "entry") is not None, "LabelledBy wins over the placeholder")
    check(find(app, "Search", "entry") is not None, "the placeholder is the fallback name")
    icon = find(app, "Delete", "button")
    check(icon is not None and icon.get_description() == "", "a tooltip names an icon button, and is not said twice")
    check(find(app, "Help").get_description() == "Opens the manual", "a tooltip describes text")
    save = find(app, "Save", "button")
    check(save.get_description() == "Writes to disk", "DescribedBy gives the description")
    d = related(save, R.DESCRIBED_BY)
    check(len(d) == 1 and d[0].get_name() == "Writes to disk", "Save is described by the hint")
    check(related(d[0], R.DESCRIPTION_FOR)[0].get_name() == "Save", "the hint is the description for Save")
    check(find(app, "Go", "button").get_description() == "Starts the run", "Description() is the description")
    print("OK")
    sys.exit(0)

if mode == "windows":
    def frames():
        return [app.get_child_at_index(i) for i in range(app.get_child_count())]
    def names():
        return [f.get_name() for f in frames()]
    def wait(cond, seconds=3):
        end = time.time() + seconds
        while time.time() < end and not cond():
            pump(0.05)
    def act(frame, name):
        return find(frame, name, "button").get_action_iface().do_action(0)
    check(names() == ["Main"], f"one frame, the main window: {names()}")
    check(frames()[0].get_role_name() == "frame", "it is a frame")
    check("active" in states(frames()[0]), "the main window is active")
    act(frames()[0], "Open settings")
    wait(lambda: names() == ["Main", "Settings"])
    check(names() == ["Main", "Settings"], f"a second frame for the settings window: {names()}")
    main, settings = frames()
    check(find(main, "Apply") is None and find(settings, "Apply") is not None, "each frame holds its own window's elements")
    check("active" in states(settings) and "active" not in states(main), "the new window is the active one")
    check(settings.get_index_in_parent() == 1, "the settings frame is the application's second child")
    toggle = find(settings, "Dark mode", "toggle button") or find(settings, "Dark mode")
    check(toggle is not None and toggle.get_action_iface().do_action(0), "Dark mode toggled in the second window")
    check(act(settings, "Apply"), "Apply pressed in the second window")
    wait(lambda: find(frames()[0], "Applied 1") is not None)
    check(find(frames()[0], "Applied 1") is not None, "the main window heard about it")
    act(frames()[0], "Open dialog")
    wait(lambda: len(frames()) == 3)
    check(names() == ["Main", "Settings", "Confirm"], f"the dialog's frame: {names()}")
    check(not act(frames()[0], "Count"), "the main window takes no actions while the dialog is open")
    check(act(frames()[2], "OK"), "OK pressed in the dialog")
    wait(lambda: len(frames()) == 2)
    check(names() == ["Main", "Settings"], f"the dialog's frame went: {names()}")
    check(act(frames()[0], "Count"), "the main window takes actions again")
    pump(0.5)
    for line in events:
        print("event", line)
    print("OK")
    sys.exit(0)

if mode == "shortcuts":
    save = find(app, "Save", "button")
    act = save.get_action_iface()
    binding = Atspi.Action.get_key_binding(act, 0)
    check(binding == ";;<Control>s", f"Save's key binding: {binding!r}")
    check(Atspi.Action.get_key_binding(find(app, "Message 0", "button").get_action_iface(), 0) == "", "a row has none")
    check(act.do_action(0), "Save's action")
    pump()
    print("OK")
    sys.exit(0)

if mode == "links":
    para = find(app, "Read the release notes or the guide before you upgrade.", "label")
    check(para is not None, "the paragraph is a label with its whole text")
    ht = para.get_hypertext_iface()
    check(ht is not None, "the paragraph has Hypertext")
    check(Atspi.Hypertext.get_n_links(ht) == 2, "two links")
    text = Atspi.Text.get_text(para.get_text_iface(), 0, -1)
    for k, want in enumerate(["release notes", "the guide"]):
        link = Atspi.Hypertext.get_link(ht, k)
        start, end = Atspi.Hyperlink.get_start_index(link), Atspi.Hyperlink.get_end_index(link)
        check(text[start:end] == want, f"link {k} covers {text[start:end]!r}")
        obj = Atspi.Hyperlink.get_object(link, 0)
        check(obj.get_role_name() == "link" and obj.get_name() == want, f"link {k} object: {obj.get_role_name()} {obj.get_name()!r}")
        check(Atspi.Hypertext.get_link_index(ht, start + 1) == k, f"offset {start + 1} is in link {k}")
        check("focusable" in states(obj), f"link {k} is focusable")
    check(Atspi.Hypertext.get_link_index(ht, 1) == -1, "offset 1 is in no link")
    guide = find(app, "the guide", "link")
    act = guide.get_action_iface()
    check(Atspi.Action.get_action_name(act, 0) == "jump", "a link jumps")
    check(act.do_action(0), "activating the guide")
    pump()
    print("OK")
    sys.exit(0)

if mode == "selection":
    # The test selected "beta gamma" of the first label and "Read" of the paragraph before starting this.
    label = find(app, "Alpha beta gamma", "label")
    check(label is not None, "the label")
    check("selectable-text" in states(label), f"selectable text: {states(label)}")
    t = label.get_text_iface()
    check(Atspi.Text.get_n_selections(t) == 1, "one selection in the label")
    r = Atspi.Text.get_selection(t, 0)
    check((r.start_offset, r.end_offset) == (6, 16), f"label selection {r.start_offset}..{r.end_offset}")
    para = find(app, "Read the release notes before you upgrade.", "label")
    r = Atspi.Text.get_selection(para.get_text_iface(), 0)
    check((r.start_offset, r.end_offset) == (0, 4), f"paragraph selection {r.start_offset}..{r.end_offset}")
    last = find(app, "Last line", "label")
    check(Atspi.Text.get_n_selections(last.get_text_iface()) == 0, "nothing selected in the last label")
    outside = find(app, "Not selectable", "label")
    check("selectable-text" not in states(outside), "text outside is not selectable")
    print("OK")
    sys.exit(0)

if mode == "choices":
    def text(o):
        t = o.get_text_iface()
        return Atspi.Text.get_text(t, 0, Atspi.Text.get_character_count(t))
    # Radio group: a grouping of radio buttons, one checked; clicking another checks it.
    group = find(app, "Size", "grouping")
    check(group is not None and group.get_child_count() == 3, "Size is a grouping of 3 radios")
    medium = find(app, "Medium", "radio button")
    check("checked" in states(medium) and "checkable" in states(medium), f"Medium checked: {states(medium)}")
    check(Atspi.Action.get_action_name(find(app, "Large", "radio button").get_action_iface(), 0) == "click", "radios click")
    find(app, "Large", "radio button").get_action_iface().do_action(0)
    pump()
    check("checked" in states(find(app, "Large", "radio button")), "Large checked by its action")
    check("checked" not in states(find(app, "Medium", "radio button")), "Medium no longer checked")
    # Select: a collapsed combo box showing its value; pressing it opens a list box of list items.
    combo = find(app, "Country", "combo box")
    check(combo is not None, "Country is a combo box")
    st = states(combo).split()
    check("collapsed" in st and "expandable" in st and "expanded" not in st, f"Country collapsed: {st}")
    check(text(combo) == "Brazil", f"the combo box's text is its value: {text(combo)!r}")
    check(Atspi.Action.get_action_name(combo.get_action_iface(), 0) == "press", "the combo box presses")
    combo.get_action_iface().do_action(0)
    pump()
    combo = find(app, "Country", "combo box")
    check("expanded" in states(combo).split(), f"Country expanded: {states(combo)}")
    brazil = find(app, "Brazil", "list item")
    check(brazil is not None and "selected" in states(brazil), "Brazil is the selected list item")
    check(brazil.get_parent().get_parent().get_role_name() == "list box", "options sit in a list box")
    check("focused" in states(brazil), f"opened by a screen reader: focus is on the selected option: {states(brazil)}")
    find(app, "Canada", "list item").get_action_iface().do_action(0)
    pump()
    combo = find(app, "Country", "combo box")
    check("collapsed" in states(combo).split() and text(combo) == "Canada", f"Canada picked: {text(combo)!r} {states(combo)}")
    check(find(app, "Brazil", "list item") is None, "the list closed")
    # Tabs: a page tab list; clicking a tab selects it.
    tabs = find(app, "Folders", "page tab list")
    check(tabs is not None, "Folders is a page tab list")
    check("selected" in states(find(app, "Inbox", "page tab")), "Inbox selected")
    find(app, "Sent", "page tab").get_action_iface().do_action(0)
    pump()
    check("selected" in states(find(app, "Sent", "page tab")), "Sent selected by its action")
    check("selected" not in states(find(app, "Inbox", "page tab")), "Inbox no longer selected")
    check(find(app, "Sent", "panel") is not None, "the tab panel is named after its tab")
    # Progress: a determinate bar's value, and an indeterminate spinner.
    up = find(app, "Upload", "progress bar")
    v = up.get_value_iface()
    check((v.get_minimum_value(), v.get_maximum_value(), v.get_current_value()) == (0, 1, 0.4), "progress range and value")
    spin = find(app, "Loading", "progress bar")
    check("indeterminate" in states(spin) and "busy" in states(spin), f"the spinner is busy: {states(spin)}")
    print("OK")
    sys.exit(0)

if mode == "menus":
    def by_role(o, role):
        if o.get_role_name() == role:
            return o
        for i in range(o.get_child_count()):
            r = by_role(o.get_child_at_index(i), role)
            if r is not None:
                return r
        return None
    def act(o):
        o.get_action_iface().do_action(0)
        pump()
    # The bar: a menu bar of collapsed titles that open menus.
    bar = by_role(app, "menu bar")
    check(bar is not None and bar.get_child_count() == 3, "a menu bar of 3 titles")
    view = find(app, "View", "menu item")
    st = states(view).split()
    check("collapsed" in st and "expandable" in st and "has-popup" in st, f"View is collapsed with a popup: {st}")
    check(Atspi.Action.get_action_name(view.get_action_iface(), 0) == "click", "titles click")
    act(view)
    view = find(app, "View", "menu item")
    check("expanded" in states(view).split(), f"View expanded: {states(view)}")
    menu = find(app, "View", "menu")
    check(menu is not None and menu.get_parent().get_name() == "View", "its menu hangs from the title, named after it")
    wrap = find(app, "Wrap", "check menu item")
    st = states(wrap).split()
    check("checkable" in st and "checked" in st, f"Wrap is a checked check menu item: {st}")
    check(Atspi.Action.get_action_name(wrap.get_action_iface(), 0) == "toggle", "a check menu item toggles")
    theme = find(app, "Theme", "menu item")
    check("collapsed" in states(theme).split() and "has-popup" in states(theme).split(), f"Theme opens a submenu: {states(theme)}")
    act(theme)
    check("expanded" in states(find(app, "Theme", "menu item")).split(), "Theme expanded")
    dark = find(app, "Dark", "check menu item")
    check(dark is not None and dark.get_parent().get_role_name() == "menu", "the submenu's items")
    act(dark)
    check(find(app, "Wrap", "check menu item") is None, "picking closed the menus")
    check("collapsed" in states(find(app, "View", "menu item")).split(), "View collapsed again")
    # A message box: an alert named by its title and described by its text, with OK the default button.
    act(find(app, "View", "menu item"))
    act(find(app, "About", "menu item"))
    alert = find(app, "About", "alert")
    check(alert is not None, "About is an alert")
    check(alert.get_description() == "A test of dialogs.", f"described by its text: {alert.get_description()!r}")
    ok = find(alert, "OK", "button")
    check(ok is not None and "is-default" in states(ok).split(), f"OK is the default button: {states(ok) if ok else None}")
    check("focused" in states(ok).split(), "OK has the focus")
    act(ok)
    check(find(app, "About", "alert") is None, "OK closed it")
    # The segmented control: radio buttons in a grouping.
    group = find(app, "View", "grouping")
    check(group is not None and group.get_child_count() == 3, "View is a grouping of 3 radios")
    act(find(app, "Split", "radio button"))
    check("checked" in states(find(app, "Split", "radio button")).split(), "Split checked by its action")
    print("OK")
    sys.exit(0)

if mode == "lists":
    def act(o):
        o.get_action_iface().do_action(0)
        pump()
    # The splitter's divider: a separator with a value, which can be set.
    sep = find(app, "Panes", "separator")
    check(sep is not None, "the divider is a separator named after its split")
    v = sep.get_value_iface()
    check((v.get_minimum_value(), v.get_current_value()) == (120, 200), f"divider range and value: {v.get_minimum_value()}, {v.get_current_value()}")
    v.set_current_value(240)
    pump()
    check(find(app, "Panes", "separator").get_value_iface().get_current_value() == 240, "setting the divider moves it")
    # The tree: tree items with levels, expandable and selectable.
    tree = find(app, "Folders", "tree")
    check(tree is not None, "a tree named Folders")
    alpha = find(tree, "Alpha", "tree item")
    st = states(alpha).split()
    check("expandable" in st and "collapsed" in st and "selectable" in st, f"Alpha is a collapsed folder: {st}")
    check(alpha.get_attributes().get("level") == "1", f"Alpha is at level 1: {alpha.get_attributes()}")
    act(find(tree, "Beta", "tree item"))
    check("selected" in states(find(tree, "Beta", "tree item")).split(), "clicking Beta selects it")
    check("selected" not in states(find(tree, "Alpha", "tree item")).split(), "and only Beta")
    # The table: column headers that sort, rows of cells that select.
    table = find(app, "Files", "table")
    check(table is not None, "a table named Files")
    size = find(table, "Size", "table column header")
    check(size is not None, "a Size column header")
    act(size)
    check(find(table, "Size", "table column header").get_description() == "sorted ascending", "clicking Size sorts by it")
    cell = find(table, "file000003", "table cell")
    check(cell is not None and cell.get_parent().get_role_name() == "table row", "cells sit in table rows")
    check("selectable" in states(cell.get_parent()).split(), "rows are selectable")
    act(cell.get_parent())
    check("selected" in states(find(table, "file000003", "table cell").get_parent()).split(), "clicking a row selects it")
    print("OK")
    sys.exit(0)

if mode == "fields":
    def act(o):
        o.get_action_iface().do_action(0)
        pump()
    # A number field: a spin button with a range, a value that can be set, and editable text.
    q = find(app, "Quantity", "spin button")
    check(q is not None, "Quantity is a spin button")
    v = q.get_value_iface()
    check((v.get_minimum_value(), v.get_maximum_value(), v.get_current_value()) == (0, 20, 3), f"its range and value: {v.get_minimum_value()}, {v.get_maximum_value()}, {v.get_current_value()}")
    check("editable" in states(q).split(), "it is editable")
    v.set_current_value(25)
    pump()
    q = find(app, "Quantity", "spin button")
    check(q.get_value_iface().get_current_value() == 20, "setting it clamps to the range")
    check(Atspi.Text.get_text(q.get_text_iface(), 0, -1) == "20", "and its text follows")
    # A password: password text, read as dots.
    p = find(app, "Password", "password text")
    check(p is not None, "Password is password text")
    check(Atspi.Text.get_text(p.get_text_iface(), 0, -1) == "", "empty to start")
    check(find(app, "Show password", "button") is not None, "a Show password button")
    # A date field: a combo box showing the date, which opens a calendar of day cells.
    d = find(app, "Start date", "combo box")
    check(d is not None and Atspi.Text.get_text(d.get_text_iface(), 0, -1) == "14 Nov 2026", "Start date is a combo box showing the date")
    check("expanded" not in states(d).split(), "collapsed")
    act(d)
    d = find(app, "Start date", "combo box")
    check("expanded" in states(d).split(), "pressing it opens the calendar")
    cal = find(app, "Calendar", "dialog")
    check(cal is not None, "a calendar dialog")
    days = find(cal, "Days", "table")
    check(days is not None, "a table of days")
    check(find(days, "Monday", "table column header") is not None, "named columns")
    cell = find(days, "Saturday, 14 November 2026", "table cell")
    check(cell is not None and "selected" in states(cell).split(), "the value's day is a selected cell")
    check("focused" in states(cell).split(), "and has the focus")
    act(find(days, "Friday, 20 November 2026", "table cell"))
    d = find(app, "Start date", "combo box")
    check("expanded" not in states(d).split(), "picking a day closes it")
    check(find(app, "Calendar", "dialog") is None, "and the calendar goes")
    # A colour field: a combo box that opens a picker with a square and sliders.
    c = find(app, "Accent", "combo box")
    check(c is not None, "Accent is a combo box")
    act(c)
    pad = find(app, "Saturation and brightness", "slider")
    check(pad is not None, "the picker's square is a slider")
    pv = pad.get_value_iface()
    pv.set_current_value(0)
    pump()
    check(find(app, "Saturation and brightness", "slider").get_value_iface().get_current_value() == 0, "setting it takes the saturation out")
    hue = find(app, "Hue", "slider")
    check(hue is not None and hue.get_value_iface().get_maximum_value() == 360, "a hue slider, 0 to 360")
    check(find(app, "Opacity", "slider") is not None, "an opacity slider")
    check(find(app, "Hex", "entry") is not None, "a hex field")
    print("OK")
    sys.exit(0)

def find_role(o, role):
    if o.get_role_name() == role:
        return o
    for i in range(o.get_child_count()):
        r = find_role(o.get_child_at_index(i), role)
        if r is not None:
            return r
    return None

def wait_event(prefix, seconds=5):
    end = time.time() + seconds
    while time.time() < end:
        for e in events:
            if e.startswith(prefix):
                return e
        pump(0.05)
    return None

if mode == "spelling":
    # A checked field holding "teh cat sat": "teh" is misspelled, and stops being once it is fixed.
    e = find(app, "Subject", "entry")
    check(e is not None, "the field is an entry")
    t = e.get_text_iface()
    text = Atspi.Text.get_text(t, 0, -1)
    check(text == "teh cat sat", f"its text: {text!r}")
    check(Atspi.Text.get_text_attribute_value(t, 1, "invalid") == "spelling", f"teh is misspelled: {Atspi.Text.get_text_attribute_value(t, 1, 'invalid')!r}")
    check(Atspi.Text.get_text_attribute_value(t, 5, "invalid") in (None, ""), "cat is not")
    run = Atspi.Text.get_attribute_run(t, 1, False)
    start, end = (run.start_offset, run.end_offset) if hasattr(run, "start_offset") else (run[1], run[2])
    check((start, end) == (0, 3), f"the run covers teh: {start}..{end}")
    et = e.get_editable_text_iface()
    check(Atspi.EditableText.delete_text(et, 0, 3), "deleting teh")
    check(Atspi.EditableText.insert_text(et, 0, "the", 3), "typing the")
    pump(0.3)
    t = e.get_text_iface()
    text = Atspi.Text.get_text(t, 0, -1)
    check(text == "the cat sat", f"after fixing: {text!r}")
    check(Atspi.Text.get_text_attribute_value(t, 1, "invalid") in (None, ""), f"the squiggle's attribute is gone: {Atspi.Text.get_text_attribute_value(t, 1, 'invalid')!r}")
    print("OK")
    sys.exit(0)

if mode == "rich":
    # A rich-text editor: "<p>Hi <b>Ann</b>, see <a href=...>the notes</a>.</p><ul><li>one</li></ul>".
    e = find(app, "Message", "entry")
    check(e is not None, "the editor is an entry named by its placeholder")
    st = states(e).split()
    check("multi-line" in st and "editable" in st and "single-line" not in st, f"multi-line and editable: {st}")
    t = e.get_text_iface()
    text = Atspi.Text.get_text(t, 0, -1)
    check(text == "Hi Ann, see the notes.\none", f"its text: {text!r}")
    run = Atspi.Text.get_attribute_run(t, 4, False)
    print("run at 4:", run)
    attrs, start, end = run.attributes if hasattr(run, "attributes") else run[0], run.start_offset if hasattr(run, "start_offset") else run[1], run.end_offset if hasattr(run, "end_offset") else run[2]
    check(dict(attrs).get("weight") == "700" and (start, end) == (3, 6), f"Ann is bold: {dict(attrs)} {start}..{end}")
    plain = Atspi.Text.get_attribute_run(t, 1, False)
    print("run at 1:", plain)
    check(Atspi.Text.get_text_attribute_value(t, 4, "weight") == "700", "the weight of Ann")
    check(Atspi.Text.get_text_attribute_value(t, 13, "underline") == "single", "a link is underlined")
    ht = e.get_hypertext_iface()
    check(ht is not None and Atspi.Hypertext.get_n_links(ht) == 1, "one link")
    link = Atspi.Hypertext.get_link(ht, 0)
    s0, s1 = Atspi.Hyperlink.get_start_index(link), Atspi.Hyperlink.get_end_index(link)
    check(text[s0:s1] == "the notes", f"the link covers {text[s0:s1]!r}")
    check(Atspi.Hyperlink.get_uri(link, 0) == "https://cushtyui.test", f"its address: {Atspi.Hyperlink.get_uri(link, 0)!r}")
    obj = Atspi.Hyperlink.get_object(link, 0)
    check(obj.get_role_name() == "link" and obj.get_name() == "the notes", f"the link object: {obj.get_role_name()} {obj.get_name()!r}")
    check(Atspi.Hypertext.get_link_index(ht, 14) == 0 and Atspi.Hypertext.get_link_index(ht, 2) == -1, "link indexes")
    # The caret, moved from outside.
    check(Atspi.Text.set_caret_offset(t, 6), "setting the caret")
    pump()
    check(wait_event("object:text-caret-moved 6") is not None, "a caret move is announced")
    # Typing through EditableText keeps the formatting: after Ann it is bold.
    et = e.get_editable_text_iface()
    check(Atspi.EditableText.insert_text(et, 6, "ie", 2), "inserting")
    pump()
    check(wait_event("object:text-changed:insert 6") is not None, "the insert is announced")
    check(Atspi.EditableText.delete_text(et, 0, 3), "deleting")
    pump()
    text = Atspi.Text.get_text(e.get_text_iface(), 0, -1)
    check(text == "Annie, see the notes.\none", f"after editing: {text!r}")
    # Activating the link: as Ctrl+click.
    obj = find(app, "the notes", "link")
    check(obj is not None and obj.get_action_iface() is not None, f"the link after editing: {states(obj) if obj else None}")
    check(obj.get_action_iface().do_action(0), "jumping to the link")
    pump()
    print("OK")
    sys.exit(0)

if mode == "notices":
    listener.register("object:announcement")
    listener.register("object:state-changed:showing")
    # Banners: a status, and an alert for the error.
    b = find(app, "A new version is ready to install.", "status bar")
    check(b is not None, "the info banner is a status")
    check(find(b, "Restart", "button") is not None and find(b, "Dismiss", "button") is not None, "with its action and Dismiss button")
    check(find(app, "Couldn't reach the server.", "alert") is not None, "the error banner is an alert")
    # An expander: a button that is collapsed, then expanded, and its content shows.
    adv = find(app, "Advanced", "button")
    check(adv is not None and "collapsed" in states(adv).split(), f"Advanced is a collapsed button: {states(adv) if adv else None}")
    check(find(app, "Proxy host", "entry") is None, "its content is left out while shut")
    adv.get_action_iface().do_action(0)
    pump(0.6)
    adv = find(app, "Advanced", "button")
    check("expanded" in states(adv).split(), "pressing it expands it")
    check(find(app, "Proxy host", "entry") is not None, "and its content is there")
    # A toast: announced without the focus moving.
    show = find(app, "Show toast", "button")
    check(show.get_component_iface().grab_focus(), "Show toast takes focus")
    pump()
    events.clear()
    show.get_action_iface().do_action(0)
    said = wait_event("object:announcement")
    check(said is not None and "Message sent." in said, f"the toast is announced: {events}")
    t = find(app, "Message sent.", "notification")
    check(t is not None, "the toast is a notification")
    check("focused" in states(find(app, "Show toast", "button")).split(), "the focus stays where it was")
    undo = find(t, "Undo", "button")
    check(undo is not None, "with its Undo button")
    undo.get_action_iface().do_action(0)
    pump(1)
    check(find(app, "Message sent.", "notification") is None, "Undo closes it")
    print("OK")
    sys.exit(0)

if mode == "gallery":
    # Every page of the Gallery, opened from its tab in the sidebar: every control a screen reader meets has a name.
    controls = {"push button", "toggle button", "check box", "radio button", "entry", "password text", "slider",
                "spin button", "combo box", "menu item", "check menu item", "radio menu item", "link", "page tab",
                "list item", "switch", "scroll bar", "tree item", "table row", "table cell"}
    def tabs(o, out):
        if o.get_role_name() == "page tab":
            out.append(o.get_name())
        for i in range(o.get_child_count()):
            tabs(o.get_child_at_index(i), out)
        return out
    def unnamed(o, path, out, seen):
        role = o.get_role_name()
        st = states(o).split()
        seen[0] += 1
        # A table row is read from its cells, as GTK's are, and has no name of its own.
        if (role in controls or "focusable" in st) and role != "table row" and not (o.get_name() or "").strip():
            out.append(f"{path}/{role}")
        for i in range(o.get_child_count()):
            c = o.get_child_at_index(i)
            if c is not None:
                unnamed(c, f"{path}/{role}:{o.get_name()!r}"[-120:], out, seen)
        return out
    pages = tabs(app, [])
    check(len(pages) >= 20, f"the sidebar's pages: {pages}")
    bad = []
    for name in pages:
        find(app, name, "page tab").get_action_iface().do_action(0)
        pump(0.6)
        check("selected" in states(find(app, name, "page tab")).split(), f"{name} opened")
        seen = [0]
        missing = unnamed(app, "", [], seen)
        print(f"page {name}: {seen[0]} nodes, {len(missing)} unnamed")
        bad += [f"{name}: {m}" for m in missing]
    check(not bad, "every control is named:\n" + "\n".join(bad))
    print("OK")
    sys.exit(0)

if mode == "custom":
    # A knob read as a slider: its value in words and numbers, set, incremented and decremented.
    g = find(app, "Bass", "slider")
    check(g is not None, "the knob is a slider")
    v = g.get_value_iface()
    check(v.get_current_value() == 62 and v.get_maximum_value() == 100, f"at 62 of 100: {v.get_current_value()}")
    check(Atspi.Value.get_text(v) == "62 %" if hasattr(Atspi.Value, "get_text") else True, "read as 62 %")
    check(v.set_current_value(75), "set to 75")
    pump()
    check(find(app, "Bass", "slider").get_value_iface().get_current_value() == 75, "the knob turned to 75")
    a = find(app, "Bass", "slider").get_action_iface()
    names = [a.get_action_name(i) for i in range(a.get_n_actions())]
    check("increment" in names and "decrement" in names, f"increment and decrement: {names}")
    a.do_action(names.index("increment"))
    pump()
    check(find(app, "Bass", "slider").get_value_iface().get_current_value() == 76, "incremented")
    a = find(app, "Bass", "slider").get_action_iface()
    a.do_action(names.index("decrement"))
    a.do_action(names.index("decrement"))
    pump()
    check(find(app, "Bass", "slider").get_value_iface().get_current_value() == 74, "decremented twice")
    # Stars read as a radio group of radio buttons, the rating checked; pressing one picks it.
    r = find(app, "Your rating", "grouping")
    check(r is not None and "focusable" in states(r).split(), "the stars are a focusable grouping named Your rating")
    three = find(r, "3 stars", "radio button")
    check(three is not None and "checked" in states(three).split(), "3 stars is checked")
    five = find(r, "5 stars", "radio button")
    check("checked" not in states(five).split(), "5 stars isn't")
    five.get_action_iface().do_action(0)
    pump()
    check("checked" in states(find(app, "5 stars", "radio button")).split(), "pressing 5 stars checks it")
    check("checked" not in states(find(app, "3 stars", "radio button")).split(), "and 3 stars no longer")
    print("OK")
    sys.exit(0)

if mode == "combo":
    listener.register("object:active-descendant-changed")
    c = find(app, "Country", "combo box")
    check(c is not None and "expanded" not in states(c).split(), "Country is a collapsed combo box")
    entry = find(c, "Country", "entry")
    check(entry is not None and "editable" in states(entry).split(), "with an editable text")
    check(find_role(c, "list box") is None, "and no list while closed")
    check(entry.get_component_iface().grab_focus(), "the text takes focus")
    pump()
    check(entry.get_editable_text_iface().set_text_contents("ge"), "set the text")
    pump()
    c = find(app, "Country", "combo box")
    check("expanded" in states(c).split(), "setting the text opens the list")
    lb = find_role(c, "list box")
    check(lb is not None, "a list box of suggestions")
    names = []
    def items(o):
        for k in range(o.get_child_count()):
            ch = o.get_child_at_index(k)
            if ch.get_role_name() == "list item":
                names.append(ch.get_name())
            else:
                items(ch)
    items(lb)
    check(names == ["Germany", "Georgia"], f"the app's matches: {names}")
    # Down (pressed by the test) makes the first the active one, announced from the combo box.
    said = wait_event("object:active-descendant-changed")
    check(said is not None and "'Country'" in said, f"the active suggestion is announced: {events}")
    g = find(app, "Germany", "list item")
    check("selected" in states(g).split(), "and is selected")
    check("focused" in states(find(app, "Country", "entry")).split(), "while the text keeps the focus")
    find(app, "Georgia", "list item").get_action_iface().do_action(0)
    pump()
    c = find(app, "Country", "combo box")
    check("expanded" not in states(c).split(), "picking one closes the list")
    check(Atspi.Text.get_text(c.get_text_iface(), 0, -1) == "Georgia", "and it becomes the text")
    # A chip field: a suggestion taken becomes a chip, read as a list item with a button naming it, "Remove Bob Baker".
    to = find(app, "To", "combo box")
    te = find(to, "To", "entry")
    te.get_component_iface().grab_focus()
    pump()
    te.get_editable_text_iface().set_text_contents("bo")
    pump()
    find(app, "Bob Baker", "list item").get_action_iface().do_action(0)
    pump()
    to = find(app, "To", "combo box")
    chip = find(to, "Bob Baker", "list item")
    check(chip is not None, "the chip is a list item in the field")
    rm = find(chip, "Remove Bob Baker", "button")
    check(rm is not None, "with a button naming it")
    rm.get_action_iface().do_action(0)
    pump()
    check(find(find(app, "To", "combo box"), "Bob Baker", "list item") is None, "Remove takes the chip away")
    print("OK")
    sys.exit(0)

if mode == "disabled":
    save = find(app, "Save", "button")
    st = states(save).split()
    check("enabled" not in st and "sensitive" not in st and "focusable" not in st, f"Save is disabled: {st}")
    check("enabled" in states(find(app, "Cancel", "button")).split(), "Cancel is enabled")
    try:
        acted = save.get_action_iface().do_action(0)
    except GLib.Error:
        acted = False
    check(not acted, "pressing Save is refused")
    vol = find(app, "Volume", "slider").get_value_iface()
    vol.set_current_value(9)
    pump()
    check(vol.get_current_value() == 5, "setting the disabled slider has no effect")
    check(not find(app, "Save", "button").get_component_iface().grab_focus(), "Save can't take focus")
    logo = find(app, "Logo")
    check(logo is not None and logo.get_role_name() == "image", "the image has the image role")
    print("OK")
    sys.exit(0)

wifi = find(app, "Wi-Fi", "check box")
check(wifi is not None and "checked" in states(wifi), "Wi-Fi is a checked check box")
check(Atspi.Action.get_action_name(wifi.get_action_iface(), 0) == "toggle", "Wi-Fi toggles")
check(wifi.get_component_iface().grab_focus(), "Wi-Fi takes focus")  # as a user would, so Orca speaks the change
pump()
wifi.get_action_iface().do_action(0)
pump()
check("checked" not in states(find(app, "Wi-Fi", "check box")), "Wi-Fi unchecked by its action")

dark = find(app, "Dark mode", "switch")
check(dark.get_component_iface().grab_focus(), "Dark mode takes focus")
pump()
check("focused" in states(dark), "Dark mode focused")

volume = find(app, "Volume", "slider")
volume.get_component_iface().grab_focus()
pump()
v = volume.get_value_iface()
check((v.get_minimum_value(), v.get_maximum_value(), v.get_current_value()) == (0, 100, 35), "slider range and value")
check(v.set_current_value(70), "set the slider")
pump()
check(volume.get_value_iface().get_current_value() == 70, "slider moved to 70")

name = find(app, "Your name", "entry")
check("editable" in states(name), "the field is editable")
name.get_component_iface().grab_focus()
pump()
check(name.get_editable_text_iface().set_text_contents("Ada"), "set the text")
pump()
check(name.get_editable_text_iface().insert_text(3, " Lovelace", 9), "insert text")
pump()
t = name.get_text_iface()
check(Atspi.Text.get_text(t, 0, -1) == "Ada Lovelace", "text reads back")
check(Atspi.Text.get_character_count(t) == 12, "character count")
check(Atspi.Text.set_caret_offset(t, 4), "move the caret")
pump()
check(Atspi.Text.get_caret_offset(t) == 4, "caret at 4")
word = Atspi.Text.get_string_at_offset(t, 5, Atspi.TextGranularity.WORD)
check((word.content, word.start_offset, word.end_offset) == ("Lovelace", 4, 12), f"word at 5: {word.content!r}")

font = find(app, "Font", "button")
font.get_action_iface().do_action(0)
pump()
items = [find(app, f) for f in ["Inter", "Noto Sans", "Source Serif"]]
check(all(i is not None and i.get_role_name() == "menu item" for i in items), "the menu opened with three items")
check(items[0].get_parent().get_role_name() == "menu" and items[0].get_parent().get_name() == "Font", "the menu is named by its opener")
items[2].get_action_iface().do_action(0)
pump()
check(find(app, "Inter", "menu item") is None, "the menu closed after a pick")

save = find(app, "Save", "button")
e = save.get_component_iface().get_extents(Atspi.CoordType.WINDOW)
hit = app.get_child_at_index(0).get_component_iface().get_accessible_at_point(e.x + e.width // 2, e.y + e.height // 2, Atspi.CoordType.WINDOW)
check(hit is not None and hit.get_name() == "Save", "hit test finds Save")
pump(0.5)
for line in events:
    print("event", line)
print("OK")
