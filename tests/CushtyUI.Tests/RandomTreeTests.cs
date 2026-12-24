using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CushtyUI.Hosting;
using CushtyUI.Scene;
using CushtyUI.Text.FreeType;
using SceneT = CushtyUI.Scene.Scene;

namespace CushtyUI.Tests;

// A seeded tree of rows, columns, cards, boxes and text, changed a step at a time: after each step the tree that was
// updated must be the tree a fresh window makes from the same description, in its elements, what a screen reader
// reads and what is drawn. One seed reproduces a failure, and the steps that led to it are in the message.
public partial class RandomTreeTests
{
    [GeneratedRegex(@" (alphagroup|transformgroup)(?= )|(alphagroup|transformgroup),|,(alphagroup|transformgroup)")]
    private static partial Regex GroupFlags();

    [GeneratedRegex(@" #\d+ ")]
    private static partial Regex VisualIds();

    public enum Shape { Wide, Deep, Mixed, Narrow }

    internal enum NodeKind { Column, Row, Card, WrapRow, Scroller, Box, Text }

    internal sealed class TreeNode
    {
        public int Id;
        public NodeKind Kind;
        public string Text = "";
        public float Gap;
        public float Padding;
        public float Width;
        public float Height;
        public int Paint;
        public bool Grow;
        public bool Wrap;
        public List<TreeNode> Children = [];

        public bool IsContainer => Kind is not (NodeKind.Box or NodeKind.Text);

        public TreeNode Copy()
        {
            TreeNode copy = (TreeNode)MemberwiseClone();
            copy.Children = Children.ConvertAll(child => child.Copy());
            return copy;
        }
    }

    // Draws whatever description it is given; the test changes it and asks for a render.
    internal sealed class TreeApp : App<SubMsg>
    {
        public TreeNode Top { get; set; } = new();

        public void Show(TreeNode root)
        {
            Top = root;
            Invalidate();
        }

        protected override void Render()
        {
            Draw(CurrentUi, Top);
        }

        protected override void Update(UiContext ui, SubMsg message)
        {
        }

        private static void Draw(Ui<SubMsg> ui, TreeNode node)
        {
            Theme theme = ui.Theme;
            ColorF? paint = node.Paint switch
            {
                1 => theme.Surface,
                2 => theme.RaisedSurface,
                3 => theme.AccentFill,
                _ => null,
            };
            float? width = node.Width > 0 ? node.Width : null;
            float? height = node.Height > 0 ? node.Height : null;
            switch (node.Kind)
            {
                case NodeKind.Text:
                    {
                        ui.Text(node.Text, id: node.Id)
                            .Width(width ?? Length.Auto).Grow(node.Grow)
                            .Wrap(node.Wrap).Ellipsis(!node.Wrap && width != null);
                        return;
                    }

                case NodeKind.Box:
                    {
                        ui.Box(id: node.Id)
                            .Width(width ?? 24).Height(height ?? 16).Grow(node.Grow)
                            .Fill(paint ?? theme.Border).Radius(node.Paint * 2);
                        return;
                    }
            }

            using (Open(ui, node, paint, width, height))
            {
                foreach (TreeNode child in node.Children)
                {
                    Draw(ui, child);
                }
            }
        }

        private static Container<SubMsg> Open(Ui<SubMsg> ui, TreeNode node, ColorF? paint, float? width, float? height)
        {
            return node.Kind switch
            {
                NodeKind.Row => ui.Row(id: node.Id)
                    .Width(width ?? Length.Auto).Height(height ?? Length.Auto).Grow(node.Grow).Pad(node.Padding)
                    .Gap(node.Gap)
                    .Fill(paint),
                NodeKind.WrapRow => ui.Row(id: node.Id)
                    .Width(width ?? Length.Auto).Height(height ?? Length.Auto).Grow(node.Grow).Pad(node.Padding)
                    .Gap(node.Gap).WrapItems()
                    .Fill(paint),
                NodeKind.Card => ui.Card(id: node.Id)
                    .Width(width ?? Length.Auto).Height(height ?? Length.Auto).Grow(node.Grow)
                    .Pad(node.Padding).Gap(node.Gap),
                NodeKind.Scroller => ui.Column(id: node.Id)
                    .Width(width ?? Length.Auto).Height(height ?? 120).Grow(node.Grow).Pad(node.Padding)
                    .Gap(node.Gap)
                    .Scroll(ScrollMode.Vertical)
                    .Fill(paint),
                _ => ui.Column(id: node.Id)
                    .Width(width ?? Length.Auto).Height(height ?? Length.Auto).Grow(node.Grow).Pad(node.Padding)
                    .Gap(node.Gap)
                    .Fill(paint),
            };
        }
    }

    // Makes and changes descriptions from one seed.
    internal sealed class Maker(int seed)
    {
        private static readonly string[] Words =
        [
            "one", "two", "three", "a longer piece of text that wraps", "Inbox", "Settings", "שלום", "☕ coffee",
            "x", "nothing here", "Quarterly report, final", "12,345",
        ];

        private readonly Random _random = new(seed);
        private int _next = 1;

        public TreeNode Root(Shape shape)
        {
            var root = new TreeNode { Id = _next++, Kind = NodeKind.Column, Gap = 4, Padding = 8 };
            switch (shape)
            {
                case Shape.Wide:
                    {
                        for (int i = 0; i < 40; i++)
                        {
                            root.Children.Add(Leaf());
                        }

                        break;
                    }

                case Shape.Deep:
                    {
                        TreeNode parent = root;
                        for (int level = 0; level < 14; level++)
                        {
                            TreeNode child = Container();
                            parent.Children.Add(child);
                            parent.Children.Add(Leaf());
                            parent = child;
                        }

                        break;
                    }

                case Shape.Narrow:
                    {
                        TreeNode parent = root;
                        for (int level = 0; level < 6; level++)
                        {
                            TreeNode child = Container();
                            parent.Children.Add(child);
                            parent = child;
                        }

                        parent.Children.Add(Text());
                        break;
                    }

                default:
                    {
                        Fill(root, 4);
                        break;
                    }
            }

            return root;
        }

        // A page of about count elements: a scrolled column of cards, each a few levels of what Fill makes.
        public TreeNode Page(int count, float height)
        {
            var root = new TreeNode { Id = _next++, Kind = NodeKind.Column, Gap = 4, Padding = 8 };
            var page = new TreeNode { Id = _next++, Kind = NodeKind.Scroller, Gap = 8, Height = height };
            root.Children.Add(page);
            while (_next < count)
            {
                var card = new TreeNode { Id = _next++, Kind = NodeKind.Card, Gap = 4, Padding = 12 };
                while (card.Children.Count < 8)
                {
                    Fill(card, 3);
                }

                page.Children.Add(card);
            }

            return root;
        }

        private void Fill(TreeNode parent, int depth)
        {
            int count = _random.Next(1, 6);
            for (int i = 0; i < count; i++)
            {
                if (depth > 0 && _random.Next(3) == 0)
                {
                    TreeNode child = Container();
                    Fill(child, depth - 1);
                    parent.Children.Add(child);
                }
                else
                {
                    parent.Children.Add(Leaf());
                }
            }
        }

        private TreeNode Container()
        {
            NodeKind[] kinds = [NodeKind.Column, NodeKind.Row, NodeKind.Card, NodeKind.WrapRow, NodeKind.Scroller];
            var node = new TreeNode { Id = _next++, Kind = kinds[_random.Next(kinds.Length)] };
            Restyle(node);
            return node;
        }

        private TreeNode Leaf() => _random.Next(2) == 0 ? Text() : Box();

        private TreeNode Text()
        {
            var node = new TreeNode { Id = _next++, Kind = NodeKind.Text };
            Restyle(node);
            return node;
        }

        private TreeNode Box()
        {
            var node = new TreeNode { Id = _next++, Kind = NodeKind.Box };
            Restyle(node);
            return node;
        }

        private void Restyle(TreeNode node)
        {
            node.Text = Words[_random.Next(Words.Length)];
            node.Gap = _random.Next(4) * 4;
            node.Padding = _random.Next(3) * 6;
            node.Width = _random.Next(4) == 0 ? _random.Next(2, 20) * 10 : 0;
            node.Height = node.Kind == NodeKind.Box || _random.Next(6) == 0 ? _random.Next(1, 8) * 8 : 0;
            node.Paint = _random.Next(4);
            node.Grow = _random.Next(5) == 0;
            node.Wrap = _random.Next(2) == 0;
        }

        // One change somewhere in the tree, said in a line for the failure message.
        public string Change(TreeNode root)
        {
            var all = new List<(TreeNode Node, TreeNode? Parent)>();
            Walk(root, null, all);
            (TreeNode node, TreeNode? parent) = all[_random.Next(all.Count)];
            List<(TreeNode Node, TreeNode? Parent)> containers = all.FindAll(entry => entry.Node.IsContainer);
            switch (_random.Next(8))
            {
                case 0 or 1:
                    {
                        TreeNode into = containers[_random.Next(containers.Count)].Node;
                        TreeNode added = _random.Next(4) == 0 ? Container() : Leaf();
                        if (added.IsContainer)
                        {
                            Fill(added, 1);
                        }

                        int at = _random.Next(into.Children.Count + 1);
                        into.Children.Insert(at, added);
                        return $"add {added.Kind} #{added.Id} to #{into.Id} at {at}";
                    }

                case 2 when parent != null:
                    {
                        parent.Children.Remove(node);
                        return $"remove #{node.Id} from #{parent.Id}";
                    }

                case 3 when parent != null && parent.Children.Count > 1:
                    {
                        parent.Children.Remove(node);
                        int at = _random.Next(parent.Children.Count + 1);
                        parent.Children.Insert(at, node);
                        return $"move #{node.Id} to {at} in #{parent.Id}";
                    }

                case 4 when parent != null && parent.Children.Count > 1:
                    {
                        parent.Children.Reverse();
                        return $"reverse #{parent.Id}";
                    }

                case 5 when parent != null:
                    {
                        TreeNode into = containers[_random.Next(containers.Count)].Node;
                        if (Holds(node, into))
                        {
                            return "nothing";
                        }

                        parent.Children.Remove(node);
                        into.Children.Insert(_random.Next(into.Children.Count + 1), node);
                        return $"move #{node.Id} from #{parent.Id} to #{into.Id}";
                    }

                case 6 when node.IsContainer && node != root:
                    {
                        NodeKind before = node.Kind;
                        NodeKind[] kinds = [NodeKind.Column, NodeKind.Row, NodeKind.Card, NodeKind.WrapRow,
                        NodeKind.Scroller];
                        node.Kind = kinds[_random.Next(kinds.Length)];
                        return $"#{node.Id} {before} to {node.Kind}";
                    }

                default:
                    {
                        Restyle(node);
                        if (node == root)
                        {
                            node.Width = 0;
                            node.Height = 0;
                            node.Grow = false;
                        }

                        return $"restyle #{node.Id}";
                    }
            }
        }

        private static bool Holds(TreeNode node, TreeNode other)
        {
            if (node == other)
            {
                return true;
            }

            foreach (TreeNode child in node.Children)
            {
                if (Holds(child, other))
                {
                    return true;
                }
            }

            return false;
        }

        private static void Walk(TreeNode node, TreeNode? parent, List<(TreeNode, TreeNode?)> all)
        {
            all.Add((node, parent));
            foreach (TreeNode child in node.Children)
            {
                Walk(child, node, all);
            }
        }
    }

    // What the window holds: its elements with their bounds, what a screen reader reads, and every quad drawn,
    // springs settled. Glyphs leave out where they are in the atlas, which depends on what was drawn before.
    internal static string Picture(HeadlessHost host, SceneT scene)
    {
        var text = new StringBuilder();
        // A node that has faded or moved stays a group for good (ElementTree places its subtree under it once), and
        // visual ids are given in the order elements were made: neither changes what is seen.
        string elements = GroupFlags().Replace(GroupFlags().Replace(host.ElementDump(), ""), "");
        text.AppendLine(elements).AppendLine(VisualIds().Replace(host.Dump(), ""));
        host.Compositor.BuildScene(scene, host.Now);
        foreach (QuadPrimitive quad in scene.Quads)
        {
            bool glyph = quad.Kind is QuadPrimitive.KindGlyph or QuadPrimitive.KindColorGlyph;
            text.Append(CultureInfo.InvariantCulture, $"{quad.Kind} {Round(quad.Bounds)} {Round(quad.Background)}");
            text.Append(CultureInfo.InvariantCulture, $" clip {Round(quad.Clip)} o {quad.Opacity:0.###}");
            if (!glyph)
            {
                text.Append(CultureInfo.InvariantCulture, $" r {Round(quad.CornerRadii)} b {quad.BorderWidth:0.##}");
                text.Append(CultureInfo.InvariantCulture, $" {Round(quad.BorderColor)}");
            }

            text.AppendLine();
        }

        return text.ToString();
    }

    private static string Round(System.Numerics.Vector4 value) => string.Create(
        CultureInfo.InvariantCulture, $"({value.X:0.##},{value.Y:0.##},{value.Z:0.##},{value.W:0.##})");

    [Test]
    [Arguments(Shape.Wide, 11)]
    [Arguments(Shape.Deep, 12)]
    [Arguments(Shape.Mixed, 13)]
    [Arguments(Shape.Mixed, 14)]
    [Arguments(Shape.Narrow, 15)]
    [Arguments(Shape.Wide, 136)] // a wrapping row narrower than its padding, laid out by its history
    public async Task AnUpdatedTreeIsTheTreeAFreshWindowMakes(Shape shape, int seed)
    {
        const int Steps = 30;
        using FontLibrary fonts = Headless.BundledFonts();
        var options = new HeadlessOptions { Width = 640, Height = 480, Fonts = fonts };
        var maker = new Maker(seed);
        TreeNode root = maker.Root(shape);
        var app = new TreeApp { Top = root.Copy() };
        using var host = new HeadlessHost(app, options);
        host.Settle();
        var scene = new SceneT();
        var steps = new StringBuilder();
        for (int step = 0; step < Steps; step++)
        {
            int changes = shape == Shape.Narrow ? 1 : 3;
            for (int i = 0; i < changes; i++)
            {
                steps.AppendLine(maker.Change(root));
            }

            app.Show(root.Copy());
            host.Settle();
            string updated = Picture(host, scene);

            using var fresh = new HeadlessHost(new TreeApp { Top = root.Copy() }, options);
            fresh.Settle();
            string made = Picture(fresh, scene);
            if (updated != made)
            {
                Assert.Fail($"{shape} seed {seed}, step {step}, after:\n{steps}\n{FirstDifference(updated, made)}");
            }
        }

        await Assert.That(steps.Length).IsGreaterThan(0);
    }

    private static string FirstDifference(string updated, string made)
    {
        string[] updatedLines = updated.Split('\n');
        string[] madeLines = made.Split('\n');
        for (int i = 0; i < Math.Max(updatedLines.Length, madeLines.Length); i++)
        {
            string left = i < updatedLines.Length ? updatedLines[i] : "(none)";
            string right = i < madeLines.Length ? madeLines[i] : "(none)";
            if (left != right)
            {
                int from = Math.Max(0, i - 3);
                string context = string.Join('\n', madeLines[from..Math.Min(i, madeLines.Length)]);
                return $"line {i}:\n{context}\nupdated: {left}\nfresh:   {right}";
            }
        }

        return "same";
    }
}
