using GpuCs.Hosting;
using GpuCs.Text.FreeType;
using GpuCs.UI;

namespace GpuCs.Tests;

// Focus("email") on a Field's id focuses the control in it: the id names the field, label and control together, as
// a click on the label would focus the control. Any element that doesn't take the focus hands it on to the first
// thing inside it that does.
public partial class FieldFocusTests
{
    private sealed partial class SignUpApp : App
    {
        private readonly TextEditor _name = new();
        private readonly TextEditor _email = new();
        private string? _emailError;

        [Command]
        private void Submit()
        {
            _emailError = _email.Value.Contains('@') ? null : "Enter an email address";
            if (_emailError != null)
            {
                Focus("email");
            }
        }

        protected override void Render()
        {
            using (Content("Sign up").Pad(16).Gap(12))
            {
                using (Field("Name"))
                {
                    TextField(_name);
                }

                using (Field("Email", _emailError, id: "email"))
                {
                    TextField(_email);
                }

                Button("Sign up", SubmitCommand, ButtonKind.Primary);
            }
        }
    }

    [Test]
    public async Task FocusOnAFieldFocusesItsControl()
    {
        using FontLibrary fonts = Headless.BundledFonts();
        var app = new SignUpApp();
        using var host = new HeadlessHost(app, new HeadlessOptions { Width = 400, Height = 300, Fonts = fonts });
        host.Settle();
        host.Click("Sign up", Role.Button);
        host.Settle();
        await Assert.That(host.Focused?.Role).IsEqualTo(Role.TextField);
        await Assert.That(host.Focused?.Name).IsEqualTo("Email");
    }
}
