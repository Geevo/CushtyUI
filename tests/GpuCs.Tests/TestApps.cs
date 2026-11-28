using System.Numerics;
using GpuCs.Compositing;
using GpuCs.Desktop;
using GpuCs.Diagnostics;
using GpuCs.Imaging;
using GpuCs.Motion;
using GpuCs.Platform;
using GpuCs.Text;
using GpuCs.Text.FreeType;
using GpuCs.UI;
using SceneT = GpuCs.Scene.Scene;

namespace GpuCs.Tests;

/// <summary>A UiApp whose render and update are supplied by the test.</summary>
internal sealed class SceneApp(Action<Ui<Msg>> render, Action<Msg>? update = null) : UiApp<Msg>
{
    protected override void Render(Ui<Msg> ui) => render(ui);
    protected override void Update(UiContext ui, Msg message) => update?.Invoke(message);
    public void Rerender() => Invalidate();
}

internal static class Scenes
{
    public static readonly ColorF Panel = new(0.13f, 0.14f, 0.17f);
    public static readonly ColorF Accent = new(0.30f, 0.55f, 1f);

    /// <summary>Rounded boxes, borders, opacity, a clipped scroll container and nested clipping.</summary>
    public static void Shapes(Ui<Msg> ui) => Shapes(ui, 0, 0);

    public static void Shapes(Ui<Msg> ui, float dx, float dy)
    {
        ui.Root.Padding(new Edges(16 + dx, 16 + dy, 16, 16)).Gap(12);
        using (ui.Row().Gap(12).Begin())
        {
            ui.Box().Size(60, 60).Fill(Accent);
            ui.Box().Size(60, 60).Fill(Accent).Radius(12);
            ui.Box().Size(60, 60).Fill(Panel).Radius(30).Border(3, new ColorF(1, 0.6f, 0.2f));
            ui.Box().Size(60, 60).Fill(new ColorF(0.2f, 0.85f, 0.4f)).Opacity(0.5f).Radius(6);
            ui.Box().Size(61.5f, 33.25f).Fill(new ColorF(0.9f, 0.3f, 0.3f)).Radius(4); // fractional size
        }

        using (ui.Column().Key(1).Width(200).Height(90).Fill(Panel).Radius(8).Padding(8).Gap(6).Scroll().Begin())
        {
            for (int i = 0; i < 6; i++)
            {
                ui.Box().Height(24).Fill(new ColorF(0.25f + i * 0.1f, 0.3f, 0.5f)).Radius(4);
            }
        }
    }

    /// <summary>
    /// Drop shadows (blur, offset, spread, none-blur, on a translucent card) and linear and radial gradients.
    /// </summary>
    public static void Effects(Ui<Msg> ui) => Effects(ui, 0, 0);

    public static void Effects(Ui<Msg> ui, float dx, float dy)
    {
        ui.Root.Padding(new Edges(24 + dx, 24 + dy, 24, 24)).Gap(28).Fill(new ColorF(0.93f, 0.94f, 0.96f));
        var ink = new ColorF(0.05f, 0.08f, 0.15f, 0.35f);
        using (ui.Row().Gap(28).Begin())
        {
            ui.Box().Size(70, 60).Fill(ColorF.White).Radius(10).Shadow(0, 4, 16, ink);
            ui.Box().Size(70, 60).Fill(ColorF.White).Radius(2).Shadow(6, 6, 0, ink);
            ui.Box().Size(70, 60).Fill(ColorF.White).Radius(30).Shadow(0, 0, 8, new ColorF(0.3f, 0.55f, 1f, 0.8f), 4);
            // No shadow under it.
            ui.Box().Size(70, 60).Fill(new ColorF(1, 1, 1, 0.3f)).Radius(10).Shadow(0, 8, 24, ink);
        }

        using (ui.Row().Gap(28).Begin())
        {
            ui.Box()
                .Size(70, 60)
                .LinearGradient(new ColorF(0.30f, 0.55f, 1f), new ColorF(0.55f, 0.2f, 0.85f))
                .Radius(10);
            ui.Box().Size(70, 60).LinearGradient(new ColorF(1f, 0.6f, 0.2f), new ColorF(0.9f, 0.2f, 0.4f, 0f), 90);
            ui.Box()
                .Size(70, 60)
                .RadialGradient(ColorF.White, new ColorF(0.2f, 0.7f, 0.5f))
                .Radius(30)
                .Border(2, new ColorF(0.1f, 0.4f, 0.3f));
            ui.Box()
                .Size(70, 60)
                .LinearGradient(new ColorF(0.13f, 0.14f, 0.17f), new ColorF(0.25f, 0.27f, 0.33f), 45)
                .Radius(8)
                .Shadow(0, 6, 12, ink);
        }
    }

    /// <summary>Labels at several sizes and weights, a wrapped paragraph and an ellipsis.</summary>
    public static void Text(Ui<Msg> ui) => Text(ui, 0, 0);

    public static void Text(Ui<Msg> ui, float dx, float dy)
    {
        ui.Root.Padding(new Edges(16 + dx, 16 + dy, 16, 16)).Gap(8);
        ui.Text("Headless golden — Quick brown fox 0123456789").FontSize(12);
        ui.Text("Headless golden — Quick brown fox 0123456789");
        ui.Text("Semibold 20 px: Ωμέγα Кириллица").FontSize(20).Bold();
        ui.Text("A wrapped paragraph that runs over several lines because the box it sits in is only two hundred and "
                + "sixty pixels wide.")
            .Width(260)
            .Wrap();
        ui.Text("An ellipsis cuts this long single line off at the end of its box")
            .Width(220)
            .Ellipsis()
            .TextColor(new ColorF(0.7f, 0.75f, 0.85f));
    }

    /// <summary>
    /// Paragraphs of styled runs: sizes, weights, italic, colours, lines, a wrapped link, right to left in left to
    /// right.
    /// </summary>
    public static void RichText(Ui<Msg> ui)
    {
        ui.Root.Padding(16).Gap(12).Selectable();
        var link = new ColorF(0.45f, 0.7f, 1f);
        using (ui.Paragraph().Width(360).Wrap().Begin())
        {
            ui.Span("Mixed ");
            ui.Span("large bold ").FontSize(24).Bold();
            ui.Span("italic ").Italic();
            ui.Span("bold italic ").Bold().Italic();
            ui.Span("small ").FontSize(10);
            ui.Span("coloured").TextColor(new ColorF(1f, 0.6f, 0.3f));
            ui.Span(" and ");
            ui.Span("struck out").Strikethrough();
            ui.Span(" on one baseline.");
        }

        using (ui.Paragraph().Width(260).Wrap().Begin())
        {
            ui.Span("A paragraph with ");
            ui.Span("an inline link that wraps onto the next line").Underline().TextColor(link).OnClick(Msg.Toggle)
                .Fill(new ColorF(0.3f, 0.5f, 1f, 0.18f)).Radius(3);
            ui.Span(" followed by plain text.");
        }

        using (ui.Paragraph().Width(360).FontSize(16).Begin())
        {
            ui.Span("Hebrew ");
            ui.Span("שלום ").Bold();
            ui.Span("עולם").Underline().TextColor(link);
            ui.Span(" inside English.");
        }

        ui.Text("A label after the paragraphs").Key(20);
        ui.Text("and another label below it").Key(21);
    }

    /// <summary>
    /// Selects from inside the second paragraph to inside the last label: across a wrapped link, the right-to-left
    /// paragraph and a label, as a drag does.
    /// </summary>
    public static void SelectAcrossRichText(HeadlessHost host, SceneApp app)
    {
        host.Settle();
        int from = app.Tree.ChildAt(ElementTree<Msg>.RootVisualId, 1);
        int to = app.Tree.FindChild(ElementTree<Msg>.RootVisualId, 21);
        Vector2 start = PointAt(host, app, from, 6), end = PointAt(host, app, to, 7);
        host.DragTo(start.X, start.Y, end.X, end.Y);
        host.PointerMove(390, 290); // off the text, so nothing shows hover
        host.Settle();
    }

    private static Vector2 PointAt(HeadlessHost host, SceneApp app, int visual, int offset)
    {
        host.Compositor.TryGetBounds(visual, host.Now, out RectF bounds);
        Text.TextLayout layout = app.Tree.GetTextLayout(visual)!;
        int line = layout.LineOf(offset);
        return new Vector2(
            bounds.X + layout.CaretX(offset, line),
            bounds.Y + layout.Lines[line].Top + layout.Lines[line].Height / 2);
    }

    public static readonly SliderState Volume = new(0, 100, 35);
    public static readonly TextEditor Field = new("Typed text");
    public static readonly TextEditor Empty = new();

    /// <summary>Popups, sliders, checkboxes, switches and tooltips in a fixed state.</summary>
    public static void Controls(Ui<Msg> ui)
    {
        ui.Root.Padding(16).Gap(10);
        ui.Checkbox(true, Msg.Toggle, "Checked box").Key(1);
        ui.Checkbox(false, Msg.Toggle, "Unchecked box").Key(2);
        ui.Switch(true, Msg.Toggle, "Switch on").Key(3);
        ui.Switch(false, Msg.Toggle, "Switch off").Key(4);
        ui.Slider(Volume, Msg.Inner).Key(5).Width(240);
        ui.TextField(Field).Key(6).Width(240);
        ui.TextField(Empty, "Placeholder").Key(7).Width(240);
    }
}

public readonly record struct SubMsg(int Act, int Arg = 0); // 0 close the submenu, 1 open submenu Arg, 2 pick

public readonly record struct BMsg(BAct Act, int Arg = 0);

/// <summary>
/// Menus and dialogs together: a menu bar (File, Edit, View with checks and a Theme submenu), a segmented
/// control, a button behind any dialog, and a message box or a confirm.
/// </summary>
internal sealed class BarApp : UiApp<BMsg>
{
    public const int Width = 640, Height = 400;
    public static readonly string[] Titles = ["File", "Edit", "View"];
    public static readonly string[] ThemeNames = ["System", "Light", "Dark"];
    public static readonly string[] Views = ["Edit", "Preview", "Split"];

    public int Menu = -1, Sub = -1, View, ThemeIndex, News, Saves, Quits, Discards, Closes, Behinds, BehindMenus;
    public bool Wrap = true;
    public BAct Asking; // About, Confirm (primary) or Discard (destructive)
    public BMsg Last;
    public readonly GpuCs.Text.TextEditor Note = new("") { Multiline = true };

    public void Ask(BAct what)
    {
        Asking = what;
        Invalidate();
    }

    protected override void Render(Ui<BMsg> ui)
    {
        ui.Root.Fill(ui.Theme.Background);
        ui.Shortcut(Keys.S, KeyModifiers.Ctrl, new BMsg(BAct.Save));
        using (ui.MenuBar().Key(1).Begin())
        {
            for (int menu = 0; menu < Titles.Length; menu++)
            {
                using (ui.MenuTitle(
                        Menu == menu,
                        new BMsg(Menu == menu ? BAct.CloseMenu : BAct.OpenMenu, menu),
                        Titles[menu])
                    .Key(menu)
                    .Begin())
                {
                    if (Menu == menu)
                    {
                        MenuOf(ui, menu);
                    }
                }
            }
        }

        using (ui.Row().Key(2).Padding(12).Gap(12).AlignItems(Align.Center).Begin())
        {
            ui.Button(new BMsg(BAct.Behind), "Behind").Key(1).OnContextMenu(new BMsg(BAct.BehindMenu));
            using (ui.Segmented().Key(2).Label("View").Begin())
            {
                for (int view = 0; view < Views.Length; view++)
                {
                    ui.Segment(View == view, new BMsg(BAct.View, view), Views[view]).Key(view);
                }
            }

            ui.Button(new BMsg(BAct.Behind, 1), "After").Key(3);
        }

        switch (Asking)
        {
            case BAct.About:
                ui.MessageBox("About", "A test of dialogs.", new BMsg(BAct.Close)).Key(3);
                break;
            case BAct.Confirm:
                ui.Confirm(
                        "Save changes?",
                        "The document has changes.",
                        "Save",
                        new BMsg(BAct.Save),
                        new BMsg(BAct.Close))
                    .Key(3);
                break;
            case BAct.Note:
                using (ui.Dialog().Key(3).OnDismiss(new BMsg(BAct.Close)).Label("Note").Begin())
                {
                    ui.DialogTitle("Note");
                    ui.TextField(Note).Key(1).Height(80).Label("Text");
                    using (ui.Row().Key(2).Gap(8).Begin())
                    {
                        ui.Button(new BMsg(BAct.Save), "Add", ButtonKind.Primary).Key(1).Default();
                        ui.Button(new BMsg(BAct.Close), "Cancel").Key(2);
                    }
                }

                break;
            case BAct.Discard:
                ui.Confirm(
                        "Discard changes?",
                        "They will be lost.",
                        "Discard",
                        new BMsg(BAct.Discard),
                        new BMsg(BAct.Close),
                        ButtonKind.Destructive)
                    .Key(3);
                break;
        }
    }

    private void MenuOf(Ui<BMsg> ui, int menu)
    {
        using (ui.Menu().OnDismiss(new BMsg(BAct.CloseMenu)).Begin())
        {
            switch (menu)
            {
                case 0:
                    ui.MenuItem(new BMsg(BAct.New), "New", new KeyChord(Keys.N, KeyModifiers.Ctrl)).Key(1);
                    ui.MenuItem(new BMsg(BAct.Save), "Save", new KeyChord(Keys.S, KeyModifiers.Ctrl)).Key(2);
                    ui.MenuSeparator();
                    ui.MenuItem(new BMsg(BAct.Quit), "Quit").Key(3);
                    break;
                case 1:
                    ui.MenuItem(new BMsg(BAct.None), "Undo").Key(1).Disabled();
                    ui.MenuItem(new BMsg(BAct.None, 1), "Redo").Key(2);
                    ui.MenuItem(new BMsg(BAct.None, 2), "Replace").Key(3);
                    ui.MenuItem(new BMsg(BAct.None, 3), "Reformat").Key(4);
                    break;
                case 2:
                    ui.MenuCheck(Wrap, new BMsg(BAct.Wrap), "Wrap").Key(1);
                    using (ui.SubMenu(Sub == 0, new BMsg(Sub == 0 ? BAct.CloseSub : BAct.OpenSub, 0), "Theme")
                        .Key(2)
                        .Begin())
                    {
                        if (Sub == 0)
                        {
                            using (ui.Menu(PopupPlacement.Right).OnDismiss(new BMsg(BAct.CloseSub)).Begin())
                            {
                                for (int theme = 0; theme < ThemeNames.Length; theme++)
                                {
                                    ui.MenuCheck(ThemeIndex == theme, new BMsg(BAct.Theme, theme), ThemeNames[theme])
                                        .Key(theme);
                                }
                            }
                        }
                    }

                    ui.MenuItem(new BMsg(BAct.About), "About").Key(3);
                    break;
            }
        }
    }

    protected override void Update(UiContext ui, BMsg message)
    {
        Last = message;
        if (message.Act is not (BAct.OpenMenu or BAct.OpenSub or BAct.CloseSub))
        {
            Menu = -1;
            Sub = -1;
        }

        switch (message.Act)
        {
            case BAct.OpenMenu:
                Menu = message.Arg;
                Sub = -1;
                break;
            case BAct.OpenSub:
                Sub = message.Arg;
                break;
            case BAct.CloseSub:
                Sub = -1;
                break;
            case BAct.New:
                News++;
                break;
            case BAct.Save:
                Saves++;
                Asking = BAct.None;
                break;
            case BAct.Quit:
                Quits++;
                break;
            case BAct.Wrap:
                Wrap = !Wrap;
                break;
            case BAct.Theme:
                ThemeIndex = message.Arg;
                break;
            case BAct.About:
                Asking = BAct.About;
                break;
            case BAct.View:
                View = message.Arg;
                break;
            case BAct.Discard:
                Discards++;
                Asking = BAct.None;
                break;
            case BAct.Close:
                Closes++;
                Asking = BAct.None;
                break;
            case BAct.Behind:
                Behinds++;
                break;
            case BAct.BehindMenu:
                BehindMenus++;
                break;
        }
    }
}

internal static class MenuBarHost
{
    public static HeadlessHost Open(BarApp app, FontLibrary fonts, float scale = 1) =>
        new(app, new HeadlessOptions { Width = BarApp.Width, Height = BarApp.Height, Scale = scale, Fonts = fonts });

    public static void ClickOn(HeadlessHost host, SemanticNode node) =>
        host.Click(node.Bounds.X + node.Bounds.Width / 2, node.Bounds.Y + node.Bounds.Height / 2);

    public static void MoveOver(HeadlessHost host, SemanticNode node) =>
        host.PointerMove(node.Bounds.X + node.Bounds.Width / 2, node.Bounds.Y + node.Bounds.Height / 2);

    public static string Focused(HeadlessHost host)
    {
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Is(SemanticState.Focused))
            {
                return node.Name;
            }
        }

        return "";
    }

    public static bool Has(HeadlessHost host, string name, Role role)
    {
        foreach (SemanticNode node in host.Semantics())
        {
            if (node.Role == role && node.Name == name)
            {
                return true;
            }
        }

        return false;
    }
}

internal static class Icons
{
    // Shapes drawn for these tests (not taken from an icon set).
    public static readonly VectorPath Heart =
        VectorPath.Parse("M12 21C12 21 3 14.5 3 8.5A4.5 4.5 0 0 1 12 6A4.5 4.5 0 0 1 21 8.5C21 14.5 12 21 12 21Z");
    public static readonly VectorPath Ring = VectorPath.Parse(
        "M12 2A10 10 0 1 0 12 22A10 10 0 1 0 12 2ZM12 7A5 5 0 1 1 12 17A5 5 0 1 1 12 7Z",
        24,
        FillRule.EvenOdd);
    public static readonly VectorPath Disc =
        VectorPath.Parse("M12 2A10 10 0 1 0 12 22A10 10 0 1 0 12 2ZM12 7A5 5 0 1 0 12 17A5 5 0 1 0 12 7Z");
    public static readonly VectorPath Check =
        VectorPath.Parse("M4 12l5 5L20 6").WithStroke(2.5f, LineCap.Round, LineJoin.Round);
    public static readonly VectorPath Plus = VectorPath.Parse("M12 5v14M5 12h14").WithStroke(2, LineCap.Square);
    public static readonly VectorPath Frame =
        new PathBuilder().Rect(3, 3, 18, 18, 4).Build(24, stroke: new PathStroke(2));
    public static readonly VectorPath Zigzag =
        VectorPath.Parse("M2 18L7 6L12 18L17 6L22 18").WithStroke(2, LineCap.Butt, LineJoin.Miter);
    public static readonly VectorPath Bevel =
        VectorPath.Parse("M2 18L7 6L12 18L17 6L22 18").WithStroke(2, LineCap.Butt, LineJoin.Bevel);
    public static readonly VectorPath Wave = VectorPath.Parse("M3 12Q7.5 3 12 12T21 12").WithStroke(2, LineCap.Round);
    public static readonly VectorPath Star = BuildStar();

    private static VectorPath BuildStar()
    {
        var builder = new PathBuilder();
        for (int i = 0; i < 10; i++)
        {
            float angle = -MathF.PI / 2 + i * MathF.PI / 5, radius = i % 2 == 0 ? 10 : 4.2f;
            float x = 12 + radius * MathF.Cos(angle), y = 12.5f + radius * MathF.Sin(angle);
            if (i == 0)
            {
                builder.MoveTo(x, y);
            }
            else
            {
                builder.LineTo(x, y);
            }
        }

        return builder.Close().Build(24);
    }

    public static readonly VectorPath[] All = [Heart, Star, Ring, Disc, Check, Plus, Frame, Zigzag, Bevel, Wave];

    /// <summary>Every icon at 16, 24 and 48 px on a light row, then in colours on a dark one.</summary>
    public static void Scene(Ui<Msg> ui) => Scene(ui, 0, 0);

    public static void Scene(Ui<Msg> ui, float dx, float dy)
    {
        ui.Root.Padding(new Edges(16 + dx, 16 + dy, 16, 16)).Gap(12).Fill(new ColorF(0.95f, 0.95f, 0.97f));
        var ink = new ColorF(0.1f, 0.12f, 0.18f);
        foreach (float size in (ReadOnlySpan<float>)[16, 24, 48])
        {
            using (ui.Row().Gap(12).Begin())
            {
                foreach (VectorPath path in All)
                {
                    ui.Icon(path).Size(size, size).TextColor(ink).Role(Role.Decoration);
                }
            }
        }

        using (ui.Row().Gap(12).Padding(8).Fill(new ColorF(0.12f, 0.13f, 0.16f)).Radius(8).Begin())
        {
            ui.Icon(Heart).Size(32, 32).TextColor(new ColorF(0.95f, 0.3f, 0.4f)).Label("Favourite");
            ui.Icon(Star).Size(32, 32).TextColor(new ColorF(1f, 0.8f, 0.2f)).Label("Star");
            ui.Icon(Check).Size(32, 32).TextColor(new ColorF(0.3f, 0.85f, 0.5f)).Label("Done");
            // Fitted: centred 32×32.
            ui.Icon(Ring).Size(64, 32).TextColor(new ColorF(0.4f, 0.6f, 1f)).Role(Role.Decoration);
            // Height from the aspect.
            ui.Icon(Wave).Width(60).TextColor(new ColorF(1f, 1f, 1f, 0.6f)).Role(Role.Decoration);
        }
    }
}

public enum Msg { None, Toggle, Remove, Inner }

public enum BAct : byte
{
    None, OpenMenu, CloseMenu, OpenSub, CloseSub, New, Save, Quit, Wrap, Theme, About, View, Confirm, Discard, Close,
    Behind, Note, BehindMenu,
}
