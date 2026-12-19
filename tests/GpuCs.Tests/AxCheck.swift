// A VoiceOver-like client of the Gallery, through the Mac's accessibility API from another process: the window's
// elements walked with their roles and names, a page chosen by pressing its link, the search field focused and typed
// into by setting its value, and an element found by hit testing where it says it is. "OK" at the end; exit 77 when
// this process may not use the API (System Settings, Privacy, Accessibility).
//
//     swift AxCheck.swift <pid>
import ApplicationServices
import Foundation

let pid = pid_t(CommandLine.arguments[1])!
var failed = false

func check(_ condition: Bool, _ what: String) {
    print((condition ? "ok   " : "FAIL ") + what)
    if !condition {
        failed = true
    }
}

func attribute(_ element: AXUIElement, _ name: String) -> AnyObject? {
    var value: AnyObject?
    return AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success ? value : nil
}

func text(_ element: AXUIElement, _ name: String) -> String { attribute(element, name) as? String ?? "" }

func children(_ element: AXUIElement) -> [AXUIElement] { attribute(element, "AXChildren") as? [AXUIElement] ?? [] }

// What a screen reader says an element is called: its description (accessibilityLabel), else its title.
func name(_ element: AXUIElement) -> String {
    let label = text(element, "AXDescription")
    return label.isEmpty ? text(element, "AXTitle") : label
}

func wait(_ seconds: Double, until done: () -> Bool) -> Bool {
    let end = Date().addingTimeInterval(seconds)
    while Date() < end {
        if done() {
            return true
        }
        usleep(100_000)
    }
    return done()
}

if !AXIsProcessTrusted() {
    print("this process may not use the accessibility API")
    exit(77)
}

let app = AXUIElementCreateApplication(pid)
var window: AXUIElement?
_ = wait(30) {
    window = (attribute(app, "AXWindows") as? [AXUIElement])?.first
    return window != nil && !children(window!).isEmpty
}
guard let window else {
    print("FAIL no window with elements")
    exit(1)
}

// The whole tree, each element a line: role (subrole) 'name' = value.
let controls: Set<String> = ["AXButton", "AXCheckBox", "AXRadioButton", "AXSlider", "AXTextField", "AXLink",
                             "AXMenuItem", "AXComboBox", "AXIncrementor"]
var count = 0
var unnamed: [String] = []
func walk(_ element: AXUIElement, _ depth: Int) {
    count += 1
    let role = text(element, "AXRole")
    let subrole = text(element, "AXSubrole")
    let value = attribute(element, "AXValue").map { " = \($0)" } ?? ""
    let indent = String(repeating: "  ", count: depth)
    print("\(indent)\(role)\(subrole.isEmpty ? "" : " (\(subrole))") '\(name(element))'\(value)")
    // The window's own buttons (close, minimize, full screen) are the system's: VoiceOver names them by subrole.
    let systemButton = ["AXCloseButton", "AXMinimizeButton", "AXFullScreenButton", "AXZoomButton"].contains(subrole)
    if controls.contains(role) && name(element).isEmpty && !systemButton {
        unnamed.append(role)
    }
    if depth < 40 {
        for child in children(element) {
            walk(child, depth + 1)
        }
    }
}
walk(window, 0)
check(count > 30, "the window has \(count) elements")
check(unnamed.isEmpty, "every control is named (unnamed: \(unnamed))")

func find(_ element: AXUIElement, _ role: String, _ wanted: String) -> AXUIElement? {
    if text(element, "AXRole") == role && name(element) == wanted {
        return element
    }
    for child in children(element) {
        if let found = find(child, role, wanted) {
            return found
        }
    }
    return nil
}

func findAny(_ wanted: String) -> AXUIElement? {
    for role in ["AXLink", "AXButton", "AXRadioButton", "AXGroup", "AXStaticText", "AXRow"] {
        if let found = find(window, role, wanted) {
            return found
        }
    }
    return nil
}

// The view is a group named as the page shown.
let view = children(window).first { text($0, "AXRole") == "AXGroup" }
check(view != nil, "the window's content is a group: '\(view.map(name) ?? "")'")

// Choosing a page: a press on its entry in the side bar, and the view is named as the new page.
if let fields = findAny("Fields") {
    let actions: CFArray? = {
        var names: CFArray?
        return AXUIElementCopyActionNames(fields, &names) == .success ? names : nil
    }()
    check((actions as? [String])?.contains("AXPress") == true, "'Fields' has AXPress: \(actions as? [String] ?? [])")
    check(AXUIElementPerformAction(fields, "AXPress" as CFString) == .success, "pressed 'Fields'")
    check(wait(5) { view.map(name) == "Fields" }, "the view is now '\(view.map(name) ?? "")'")
} else {
    check(false, "found 'Fields'")
}

// The search field: focused, typed into by setting its value, read back.
if let search = find(window, "AXTextField", "Search pages") {
    var settable: DarwinBoolean = false
    AXUIElementIsAttributeSettable(search, "AXValue" as CFString, &settable)
    check(settable.boolValue, "the search field's value can be set")
    AXUIElementSetAttributeValue(search, "AXFocused" as CFString, kCFBooleanTrue)
    check(wait(5) {
        guard let focused = attribute(app, "AXFocusedUIElement") else { return false }
        return name(focused as! AXUIElement) == "Search pages"
    }, "the search field has the focus")
    AXUIElementSetAttributeValue(search, "AXValue" as CFString, "butt" as CFString)
    check(wait(5) { text(search, "AXValue") == "butt" }, "its value is '\(text(search, "AXValue"))'")
    check(wait(5) { findAny("Buttons and choices") != nil }, "the side bar shows what matches")
} else {
    check(false, "found the search field")
}

// Hit testing: the element at the middle of a control is it.
if let control = find(window, "AXTextField", "Search pages") {
    var position = CGPoint.zero
    var size = CGSize.zero
    if let value = attribute(control, "AXPosition") {
        AXValueGetValue(value as! AXValue, .cgPoint, &position)
    }
    if let value = attribute(control, "AXSize") {
        AXValueGetValue(value as! AXValue, .cgSize, &size)
    }
    check(size.width > 20 && size.height > 10, "the search field is \(size) at \(position)")
    var hit: AXUIElement?
    let middle = (Float(position.x + size.width / 2), Float(position.y + size.height / 2))
    AXUIElementCopyElementAtPosition(app, middle.0, middle.1, &hit)
    check(hit.map(name) == "Search pages", "the element at its middle is '\(hit.map(name) ?? "none")'")
}

// The editor's menu bar in the Mac's: its titles there, a menu read as it opens with its shortcuts, and an item
// chosen from it done in the app.
if let search = find(window, "AXTextField", "Search pages") {
    AXUIElementSetAttributeValue(search, "AXValue" as CFString, "" as CFString)
}
if let editor = wait(5, until: { findAny("Editor") != nil }) ? findAny("Editor") : nil {
    AXUIElementPerformAction(editor, "AXPress" as CFString)
}
var titles: [String] = []
var bar: AXUIElement?
_ = wait(10) {
    bar = attribute(app, "AXMenuBar").map { $0 as! AXUIElement }
    titles = bar.map { children($0).map { text($0, "AXTitle") } } ?? []
    return titles.contains("Format")
}
check(titles.contains("File") && titles.contains("Format") && titles.contains("Help"), "the menu bar: \(titles)")
func menuItems(_ title: String) -> [AXUIElement] {
    guard let bar, let item = children(bar).first(where: { text($0, "AXTitle") == title }) else { return [] }
    AXUIElementPerformAction(item, "AXPress" as CFString)
    var items: [AXUIElement] = []
    _ = wait(5) {
        items = children(item).flatMap { children($0) }
        return !items.isEmpty
    }
    return items
}
let file = menuItems("File")
let save = file.first { text($0, "AXTitle") == "Save" }
let saveKey = save.map { text($0, "AXMenuItemCmdChar") } ?? ""
let saveMods = save.flatMap { attribute($0, "AXMenuItemCmdModifiers") as? Int } ?? -1
check(save != nil && saveKey == "S" && saveMods == 0, "File has Save, ⌘\(saveKey) (modifiers \(saveMods))")
let saveAs = file.first { text($0, "AXTitle") == "Save as…" }
let saveAsMods = saveAs.flatMap { attribute($0, "AXMenuItemCmdModifiers") as? Int } ?? -1
check(saveAsMods == 1, "Save as… is ⇧⌘S (modifiers \(saveAsMods))")
if let menu = file.first.flatMap({ attribute($0, "AXParent") }) {
    AXUIElementPerformAction(menu as! AXUIElement, "AXCancel" as CFString)
}
let help = menuItems("Help")
if let about = help.first(where: { text($0, "AXTitle") == "About Editor" }) {
    AXUIElementPerformAction(about, "AXPress" as CFString)
    func dialog(_ element: AXUIElement) -> Bool {
        text(element, "AXSubrole").hasSuffix("Dialog") || children(element).contains(where: dialog)
    }
    check(wait(5) { dialog(window) }, "About Editor, chosen in the Mac's menu, opened its dialog")
} else {
    check(false, "Help has About Editor: \(help.map { text($0, "AXTitle") })")
}

print(failed ? "FAILED" : "OK")
exit(failed ? 1 : 0)
