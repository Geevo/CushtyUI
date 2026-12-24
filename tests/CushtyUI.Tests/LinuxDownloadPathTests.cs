using CushtyUI.Platform.Linux;

namespace CushtyUI.Tests;

// Where a download goes on Linux: the name the site suggests, in the folder, never over a file there or out of it.
public class LinuxDownloadPathTests
{
    [Test]
    public async Task ANewNameIsKept()
    {
        string folder = Folder();
        await Assert.That(LinuxWebView.FreePath(folder, "report.csv")).IsEqualTo(Path.Combine(folder, "report.csv"));
    }

    [Test]
    public async Task ANameTakenIsNumbered()
    {
        string folder = Folder();
        File.WriteAllText(Path.Combine(folder, "report.csv"), "");
        File.WriteAllText(Path.Combine(folder, "report (2).csv"), "");
        await Assert.That(LinuxWebView.FreePath(folder, "report.csv"))
            .IsEqualTo(Path.Combine(folder, "report (3).csv"));
    }

    [Test]
    public async Task AFolderInTheNameIsDropped()
    {
        string folder = Folder();
        await Assert.That(LinuxWebView.FreePath(folder, "../../.bashrc")).IsEqualTo(Path.Combine(folder, ".bashrc"));
        await Assert.That(LinuxWebView.FreePath(folder, "..\\evil.exe")).IsEqualTo(Path.Combine(folder, "evil.exe"));
    }

    [Test]
    public async Task NoNameIsDownload()
    {
        string folder = Folder();
        await Assert.That(LinuxWebView.FreePath(folder, "")).IsEqualTo(Path.Combine(folder, "download"));
        await Assert.That(LinuxWebView.FreePath(folder, "..")).IsEqualTo(Path.Combine(folder, "download"));
    }

    private static string Folder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "cushtyui-downloads-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }
}
