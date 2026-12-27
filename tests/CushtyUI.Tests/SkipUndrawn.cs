using CushtyUI.Tests;
using TUnit.Core.Executors;
using TUnit.Core.Interfaces;

[assembly: TestExecutor<SkipUndrawn>]

namespace CushtyUI.Tests;

/// <summary>
/// With <c>CUSHTY_HEADLESS_GPU=0</c> nothing is drawn, so a test that reads a picture back is skipped, not failed: the
/// rest of the suite then runs in a few minutes on a build machine that would draw in software. A test that stops half
/// way, skipped or failed, leaves the language as it found it: the language is the process's, so the next test's too.
/// </summary>
public sealed class SkipUndrawn : ITestExecutor
{
    private const string Reason = "CUSHTY_HEADLESS_GPU=0: nothing is drawn to look at";

    internal static bool NothingIsDrawn => Environment.GetEnvironmentVariable("CUSHTY_HEADLESS_GPU") == "0";

    /// <summary>For a test of the renderer itself, which reads no picture through <c>Capture</c>.</summary>
    internal static void RequireDrawing()
    {
        if (NothingIsDrawn)
        {
            Skip.Test(Reason);
        }
    }

    public async ValueTask ExecuteTest(TestContext context, Func<ValueTask> action)
    {
        string? language = AppLanguage.Asked;
        try
        {
            await action();
        }
        catch (InvalidOperationException error) when (NothingIsDrawn && IsUndrawn(error))
        {
            Skip.Test(Reason);
        }
        finally
        {
            AppLanguage.Restore(language);
        }
    }

    private static bool IsUndrawn(InvalidOperationException error) =>
        error.Message.StartsWith("Nothing is drawn here to capture", StringComparison.Ordinal);
}
