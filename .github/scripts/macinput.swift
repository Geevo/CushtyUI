// Drives a real window on the Mac job as a person would: the system's own mouse, trackpad and keyboard events,
// posted with CGEvent, in points from the top-left of the app's window (its content, under the title bar if it has
// one). The job compiles it once: swiftc -O macinput.swift -o macinput.
//
//   macinput window <owner>                    prints the window's bounds: x y width height
//   macinput move <owner> <x> <y>              the pointer moved to a point of the window
//   macinput click <owner> <x> <y> [right]     a click at a point of the window
//   macinput double <owner> <x> <y>            a double click
//   macinput drag <owner> <x> <y> <dx> <dy>    a press, a drag by dx dy in steps, and a release
//   macinput scroll <owner> <x> <y> <dx> <dy>  a trackpad scroll in pixels, in phases, then momentum
//   macinput wheel <owner> <x> <y> <lines>     a mouse wheel's notches
//   macinput type <text>                       the text, typed as keys
//   macinput key <combo>                       one key with modifiers: cmd+a, shift+tab, return, escape, left
//   macinput notify <name>                     posts a distributed notification, as System Settings does
//   macinput pinch <owner> <x> <y> <amount>    (not posted: CGEvent can't make a magnify gesture)
import CoreGraphics
import Foundation

func windowBounds(_ owner: String) -> CGRect? {
    let options: CGWindowListOption = [.optionOnScreenOnly, .excludeDesktopElements]
    guard let list = CGWindowListCopyWindowInfo(options, kCGNullWindowID) as? [[String: Any]] else { return nil }
    var best: CGRect?
    for info in list {
        guard let name = info[kCGWindowOwnerName as String] as? String, name == owner,
              let layer = info[kCGWindowLayer as String] as? Int, layer == 0,
              let bounds = info[kCGWindowBounds as String] as? [String: Any],
              let rect = CGRect(dictionaryRepresentation: bounds as CFDictionary) else { continue }
        if best == nil || rect.width * rect.height > best!.width * best!.height { best = rect }
    }
    return best
}

func at(_ owner: String, _ x: Double, _ y: Double) -> CGPoint {
    guard let bounds = windowBounds(owner) else {
        FileHandle.standardError.write("no window of \(owner)\n".data(using: .utf8)!)
        exit(1)
    }
    return CGPoint(x: bounds.minX + x, y: bounds.minY + y)
}

let source = CGEventSource(stateID: .hidSystemState)

func post(_ event: CGEvent?) {
    event?.post(tap: .cghidEventTap)
    usleep(8000)
}

func mouse(_ type: CGEventType, _ point: CGPoint, _ button: CGMouseButton = .left, clicks: Int64 = 1) {
    let event = CGEvent(mouseEventSource: source, mouseType: type, mouseCursorPosition: point, mouseButton: button)
    event?.setIntegerValueField(.mouseEventClickState, value: clicks)
    post(event)
}

func click(_ point: CGPoint, right: Bool = false, clicks: Int64 = 1) {
    mouse(.mouseMoved, point)
    usleep(50000)
    let down: CGEventType = right ? .rightMouseDown : .leftMouseDown
    let up: CGEventType = right ? .rightMouseUp : .leftMouseUp
    let button: CGMouseButton = right ? .right : .left
    for click in 1...clicks {
        mouse(down, point, button, clicks: click)
        mouse(up, point, button, clicks: click)
    }
}

let keyCodes: [String: CGKeyCode] = [
    "a": 0, "s": 1, "d": 2, "f": 3, "h": 4, "g": 5, "z": 6, "x": 7, "c": 8, "v": 9, "b": 11, "q": 12, "w": 13,
    "e": 14, "r": 15, "y": 16, "t": 17, "1": 18, "2": 19, "3": 20, "4": 21, "6": 22, "5": 23, "=": 24, "9": 25,
    "7": 26, "-": 27, "8": 28, "0": 29, "]": 30, "o": 31, "u": 32, "[": 33, "i": 34, "p": 35, "l": 37, "j": 38,
    "'": 39, "k": 40, ";": 41, "\\": 42, ",": 43, "/": 44, "n": 45, "m": 46, ".": 47, "`": 50, " ": 49,
    "space": 49, "return": 36, "tab": 48, "backspace": 51, "escape": 53, "delete": 117, "home": 115, "end": 119,
    "pageup": 116, "pagedown": 121, "left": 123, "right": 124, "down": 125, "up": 126, "f1": 122, "f5": 96,
]

func key(_ combo: String) {
    var flags: CGEventFlags = []
    var name = combo
    let parts = combo.lowercased().split(separator: "+").map(String.init)
    if parts.count > 1 {
        name = parts.last!
        for modifier in parts.dropLast() {
            switch modifier {
            case "cmd": flags.insert(.maskCommand)
            case "shift": flags.insert(.maskShift)
            case "alt", "option": flags.insert(.maskAlternate)
            case "ctrl", "control": flags.insert(.maskControl)
            default: break
            }
        }
    }
    guard let code = keyCodes[name.lowercased()] else {
        FileHandle.standardError.write("no key \(name)\n".data(using: .utf8)!)
        exit(1)
    }
    if name.count == 1, name.uppercased() == name, name.lowercased() != name { flags.insert(.maskShift) }
    let down = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: true)
    down?.flags = flags
    post(down)
    let up = CGEvent(keyboardEventSource: source, virtualKey: code, keyDown: false)
    up?.flags = flags
    post(up)
}

func type(_ text: String) {
    for character in text {
        // A key of the layout where it has one, as a person types; else the character itself.
        if let code = keyCodes[String(character)] {
            key(String(character))
            _ = code
            usleep(20000)
            continue
        }
        let down = CGEvent(keyboardEventSource: source, virtualKey: 0, keyDown: true)
        var units = Array(String(character).utf16)
        down?.keyboardSetUnicodeString(stringLength: units.count, unicodeString: &units)
        post(down)
        let up = CGEvent(keyboardEventSource: source, virtualKey: 0, keyDown: false)
        up?.keyboardSetUnicodeString(stringLength: units.count, unicodeString: &units)
        post(up)
        usleep(20000)
    }
}

func scroll(_ point: CGPoint, _ dx: Int32, _ dy: Int32) {
    mouse(.mouseMoved, point)
    let steps: Int32 = 10
    // A trackpad's: a phase that begins, changes and ends, then momentum that dies away.
    for step in 0..<steps {
        let event = CGEvent(scrollWheelEvent2Source: source, units: .pixel, wheelCount: 2,
                            wheel1: dy / steps, wheel2: dx / steps, wheel3: 0)
        event?.setIntegerValueField(.scrollWheelEventScrollPhase, value: step == 0 ? 1 : 2)
        post(event)
        usleep(16000)
    }
    let end = CGEvent(scrollWheelEvent2Source: source, units: .pixel, wheelCount: 2, wheel1: 0, wheel2: 0, wheel3: 0)
    end?.setIntegerValueField(.scrollWheelEventScrollPhase, value: 4)
    post(end)
    var momentum = dy / steps
    var phase: Int64 = 1
    while abs(momentum) > 1 {
        let event = CGEvent(scrollWheelEvent2Source: source, units: .pixel, wheelCount: 2,
                            wheel1: momentum, wheel2: 0, wheel3: 0)
        event?.setIntegerValueField(.scrollWheelEventMomentumPhase, value: phase)
        post(event)
        phase = 2
        momentum = momentum * 8 / 10
        usleep(16000)
    }
    let stop = CGEvent(scrollWheelEvent2Source: source, units: .pixel, wheelCount: 2, wheel1: 0, wheel2: 0, wheel3: 0)
    stop?.setIntegerValueField(.scrollWheelEventMomentumPhase, value: 3)
    post(stop)
}

let args = CommandLine.arguments
guard args.count >= 2 else { exit(2) }
func number(_ index: Int) -> Double { Double(args[index]) ?? 0 }

switch args[1] {
case "window":
    if let bounds = windowBounds(args[2]) {
        print("\(Int(bounds.minX)) \(Int(bounds.minY)) \(Int(bounds.width)) \(Int(bounds.height))")
    } else {
        print("none")
    }
case "move":
    mouse(.mouseMoved, at(args[2], number(3), number(4)))
case "click":
    click(at(args[2], number(3), number(4)), right: args.count > 5 && args[5] == "right")
case "double":
    click(at(args[2], number(3), number(4)), clicks: 2)
case "drag":
    let start = at(args[2], number(3), number(4))
    mouse(.mouseMoved, start)
    usleep(50000)
    mouse(.leftMouseDown, start)
    let steps = 20.0
    for step in 1...Int(steps) {
        let part = Double(step) / steps
        let point = CGPoint(x: start.x + number(5) * part, y: start.y + number(6) * part)
        mouse(.leftMouseDragged, point)
        usleep(16000)
    }
    mouse(.leftMouseUp, CGPoint(x: start.x + number(5), y: start.y + number(6)))
case "scroll":
    scroll(at(args[2], number(3), number(4)), Int32(number(5)), Int32(number(6)))
case "wheel":
    let point = at(args[2], number(3), number(4))
    mouse(.mouseMoved, point)
    for _ in 0..<Int(abs(number(5))) {
        let notch: Int32 = number(5) < 0 ? -1 : 1
        post(CGEvent(scrollWheelEvent2Source: source, units: .line, wheelCount: 1, wheel1: notch, wheel2: 0,
                     wheel3: 0))
        usleep(30000)
    }
case "type":
    type(args[2])
case "key":
    key(args[2])
case "notify":
    DistributedNotificationCenter.default().postNotificationName(
        NSNotification.Name(args[2]), object: nil, userInfo: nil, deliverImmediately: true)
    usleep(200_000)
default:
    exit(2)
}
