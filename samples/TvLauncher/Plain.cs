/// <summary>No scene: one flat colour, the app's or the one picked, and black with none picked.</summary>
public sealed class Plain : Scene
{
    protected override void Render()
    {
        ColorF night = ColorF.FromRgb(0x05060B);
        Box(id: "plain").Decorative().HitTest(false).Absolute(0, 0).Size(ScreenWidth, ScreenHeight)
            .Fill(Shown.Color == ColorF.Black ? ColorF.Black : night.Mix(Shown.Color, 0.22f))
            .PaintSpring(Held ? SpringSpec.Snappy : Recolor);
    }
}
