using CushtyUI.Diagnostics;
using CushtyUI.Hosting;
using CushtyUI.Imaging;
using CushtyUI.Text;

namespace CushtyUI.Tests;

/// <summary>
/// <c>PictureOf</c>: an element as the window shows it, for the clipboard or a file. Checked against the window's own
/// frame, pixel for pixel.
/// </summary>
public sealed partial class PictureOfTests
{
    private static readonly ColorF Red = new(1, 0, 0);
    private static readonly ColorF Green = new(0, 1, 0);

    private sealed partial class PicturePage : App
    {
        public ImageSource? Taken;
        public int Answers;
        public Exception? Error;
        public string Asked = "chart";
        public bool ScrollFirst;
        private bool _green;

        protected override void Render()
        {
            using (Column().FillWidth().Pad(10).Gap(10).ItemsStart())
            {
                using (Column(id: "chart").Size(60, 40).Fill(_green ? Green : Red))
                {
                    Text("Sales");
                }

                using (Column(id: "list").Size(80, 50).ScrollY())
                {
                    Box(id: "near").Size(50, 80).KeepSize().Fill(Green);
                    Box(id: "far").Size(50, 80).KeepSize().Fill(Red);
                    Box(id: "low").Size(50, 30).KeepSize().Fill(Green);
                }

                Box(id: "turned").Size(40, 20).Fill(Green).Rotate(90);
                Button("Take", TakeCommand);
                Button("Copy", CopyCommand);
            }
        }

        [Command]
        private async void Take()
        {
            _green = true;
            if (ScrollFirst)
            {
                ScrollIntoView(Asked);
            }

            try
            {
                Taken = await PictureOf(Asked);
            }
            catch (InvalidOperationException error)
            {
                Error = error;
            }

            Answers++;
        }

        [Command]
        private async void Copy()
        {
            if (await PictureOf("chart") is { } picture)
            {
                SetClipboard(picture);
            }
        }
    }

    private static HeadlessHost Open(PicturePage page, FontLibrary fonts, float scale = 1, bool render = true) =>
        new(page, new HeadlessOptions { Width = 200, Height = 260, Scale = scale, Render = render, Fonts = fonts });

    [Test]
    [Arguments(1f)]
    [Arguments(1.5f)]
    public async Task ItIsTheElementAsTheWindowShowsItAfterTheCommandsRender(float scale)
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new PicturePage();
        using HeadlessHost host = Open(page, fonts, scale);
        host.Settle();
        host.Click("Take");
        host.Settle();

        RgbaImage taken = page.Taken!.ToRgba()!;
        await Assert.That((taken.Width, taken.Height)).IsEqualTo(((int)(60 * scale), (int)(40 * scale)));
        await Assert.That(page.Taken.Size.X).IsEqualTo(60f);
        RgbaImage window = host.Capture();
        int different = 0;
        for (int y = 0; y < taken.Height; y++)
        {
            for (int x = 0; x < taken.Width; x++)
            {
                Span<byte> shown = window.Pixel(x + (int)(10 * scale), y + (int)(10 * scale));
                different += taken.Pixel(x, y).SequenceEqual(shown) ? 0 : 1;
            }
        }

        await Assert.That(different).IsEqualTo(0);
        // The command turned it green before it asked.
        await Assert.That(taken.Pixel(taken.Width - 2, 2).SequenceEqual<byte>([0, 255, 0, 255])).IsTrue();
    }

    [Test]
    public async Task OnlyThePartInViewIsTaken()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new PicturePage { Asked = "near" };
        using HeadlessHost host = Open(page, fonts);
        host.Settle();
        host.Click("Take");
        host.Settle();
        await Assert.That((page.Taken!.PixelWidth, page.Taken.PixelHeight)).IsEqualTo((50, 50));

        page.Asked = "far";
        host.Click("Take");
        host.Settle();
        await Assert.That(page.Taken).IsNull();
        await Assert.That(page.Answers).IsEqualTo(2);
    }

    [Test]
    public async Task AnElementScrolledIntoViewByTheSameCommandIsTakenOnceItsThere()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new PicturePage { Asked = "low", ScrollFirst = true };
        using HeadlessHost host = Open(page, fonts);
        host.Settle();
        host.Click("Take");
        host.Settle();
        await Assert.That((page.Taken!.PixelWidth, page.Taken.PixelHeight)).IsEqualTo((50, 30));
    }

    [Test]
    public async Task ATurnedElementIsTakenAsItStands()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new PicturePage { Asked = "turned" };
        using HeadlessHost host = Open(page, fonts);
        host.Settle();
        host.Click("Take");
        host.Settle();
        await Assert.That((page.Taken!.PixelWidth, page.Taken.PixelHeight)).IsEqualTo((20, 40));
    }

    [Test]
    public async Task AHostThatDrawsNothingStillTakesOne()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new PicturePage();
        using HeadlessHost host = Open(page, fonts, render: false);
        host.Settle();
        host.Click("Copy");
        host.Settle();
        RgbaImage copied = Png.Read(new MemoryStream(host.TextInput.ClipboardImage!));
        await Assert.That((copied.Width, copied.Height)).IsEqualTo((60, 40));
    }

    [Test]
    public async Task ItIsSavedAsAPng()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new PicturePage();
        using HeadlessHost host = Open(page, fonts);
        host.Settle();
        host.Click("Take");
        host.Settle();
        string path = Path.Combine(Path.GetTempPath(), $"cushtyui-picture-{Guid.NewGuid():N}.png");
        try
        {
            await Assert.That(page.Taken!.SavePng(path)).IsTrue();
            RgbaImage read = Png.Load(path);
            await Assert.That(read.Pixels.AsSpan().SequenceEqual(page.Taken.ToRgba()!.Pixels)).IsTrue();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task AnIdNothingHasIsReportedAndAnswersNull()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var page = new PicturePage { Asked = "chrat" };
        using HeadlessHost host = Open(page, fonts);
        host.Settle();
        var output = new StringWriter();
        HeadlessScript.Execute(host, new StringReader("click \"Take\"\n"), output, interactive: false);
        await Assert.That(output.ToString()).Contains("note: PictureOf(\"chrat\"): no element has that id");
        await Assert.That(page.Taken).IsNull();
        await Assert.That(page.Answers).IsEqualTo(1);
        await Assert.That(page.Error).IsNull();
    }
}
