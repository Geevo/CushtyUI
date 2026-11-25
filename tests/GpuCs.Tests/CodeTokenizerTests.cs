using GpuCs.Text;

namespace GpuCs.Tests;

public class CodeTokenizerTests
{
    [Test]
    public async Task CodeIsSplitIntoRunsByKind()
    {
        List<(CodeToken Kind, string Text)> runs = Runs("const total = clamp(12, \"x\"); // ten");
        await Assert.That(runs).Contains((CodeToken.Keyword, "const"));
        await Assert.That(runs).Contains((CodeToken.Function, "clamp"));
        await Assert.That(runs).Contains((CodeToken.Number, "12"));
        await Assert.That(runs).Contains((CodeToken.String, "\"x\""));
        await Assert.That(runs).Contains((CodeToken.Comment, "// ten"));
    }

    [Test]
    public async Task OperatorsAndTypeScriptsPrimitiveTypesAreTheirOwnKinds()
    {
        List<(CodeToken Kind, string Text)> runs = Runs("let total: number = a >= b ? a + b : 0;");
        await Assert.That(runs).Contains((CodeToken.Type, "number"));
        await Assert.That(runs).Contains((CodeToken.Operator, ">="));
        await Assert.That(runs).Contains((CodeToken.Operator, "+"));
        await Assert.That(runs).Contains((CodeToken.Operator, "="));
        await Assert.That(runs).Contains((CodeToken.Punctuation, ";"));
    }

    // Each run of TypeScript the tokenizer finds, with its kind.
    private static List<(CodeToken Kind, string Text)> Runs(string code)
    {
        var runs = new List<(CodeToken Kind, string Text)>();
        for (int at = 0; at < code.Length;)
        {
            (CodeToken kind, int length) = CodeTokenizer.Next(code, at, "ts");
            runs.Add((kind, code.Substring(at, length)));
            at += length;
        }

        return runs;
    }
}
