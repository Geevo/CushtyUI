using GpuCs.ApiDocs;

namespace GpuCs.Analyzers.Tests;

// llms.txt and docs/api are written by eng/ApiDocs from the libraries, so a call added, renamed or removed changes
// them: checked in as written, they can't drift from the code. Here as Roslyn reads the libraries, on the JIT only.
public class ApiDocsTests
{
    private static string Root => DocsWriter.FindRoot(AppContext.BaseDirectory);

    [Test]
    public async Task TheCheckedInDocsAreWhatTheGeneratorWrites()
    {
        List<string> stale = DocsWriter.Stale(Root, DocsWriter.Write(Root));

        await Assert.That(stale).IsEmpty()
            .Because("dotnet run --project eng/ApiDocs writes them, from eng/ApiDocs/llms.md and the libraries");
    }

    [Test]
    public async Task LlmsTxtNamesNoCallTheLibrariesHaveNot()
    {
        List<string> unknown = DocsWriter.UnknownCalls(Root);

        await Assert.That(unknown).IsEmpty().Because("a call llms.txt shows was renamed or removed");
    }
}
