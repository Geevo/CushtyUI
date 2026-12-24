using CushtyUI.Platform.Linux;

namespace CushtyUI.Tests;

// What's wrong with a site's certificate on Linux, in words for the person: the one that matters most first.
public class LinuxCertificateProblemTests
{
    [Test]
    public async Task ASelfSignedCertificateForAnotherNameSaysItsForAnotherSite()
    {
        const uint UnknownAuthority = 1, OtherSite = 2;
        await Assert.That(LinuxWebView.CertificateProblem(UnknownAuthority | OtherSite))
            .IsEqualTo("The site's certificate is for another site.");
    }

    [Test]
    public async Task RevokedComesBeforeEverythingElse()
    {
        await Assert.That(LinuxWebView.CertificateProblem(1 | 8 | 16)).IsEqualTo("The site's certificate was revoked.");
    }

    [Test]
    public async Task EachOnItsOwn()
    {
        await Assert.That(LinuxWebView.CertificateProblem(1))
            .IsEqualTo("The site's certificate isn't from an authority the system trusts.");
        await Assert.That(LinuxWebView.CertificateProblem(4)).IsEqualTo("The site's certificate isn't valid yet.");
        await Assert.That(LinuxWebView.CertificateProblem(8)).IsEqualTo("The site's certificate has expired.");
        await Assert.That(LinuxWebView.CertificateProblem(32)).IsEqualTo("The site's certificate isn't secure enough.");
        await Assert.That(LinuxWebView.CertificateProblem(64)).IsEqualTo("The site's certificate isn't valid.");
    }
}
