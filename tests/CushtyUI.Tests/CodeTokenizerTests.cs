using CushtyUI.Text;

namespace CushtyUI.Tests;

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

    [Test]
    public async Task InJsonAKeyIsAPropertyAndTrueFalseAndNullAreConstants()
    {
        // Keys came out as strings, the values' colour, and the literals as keywords.
        List<(CodeToken Kind, string Text)> runs = Runs(
            "{\n  \"name\": \"CushtyUI\",\n  \"private\" : true,\n  \"port\": 8418,\n  \"parent\": null }", "json");
        await Assert.That(runs).Contains((CodeToken.Property, "\"name\""));
        await Assert.That(runs).Contains((CodeToken.Property, "\"private\""));
        await Assert.That(runs).Contains((CodeToken.String, "\"CushtyUI\""));
        await Assert.That(runs).Contains((CodeToken.Constant, "true"));
        await Assert.That(runs).Contains((CodeToken.Constant, "null"));
        await Assert.That(runs).Contains((CodeToken.Number, "8418"));
        await Assert.That(Runs("{ unquoted: false }", "json5")).Contains((CodeToken.Property, "unquoted"));
    }

    [Test]
    public async Task YamlAndTomlKeysAreProperties()
    {
        List<(CodeToken Kind, string Text)> yaml = Runs("name: Release\nurl: http://example\nshipped: true", "yaml");
        await Assert.That(yaml).Contains((CodeToken.Property, "name"));
        await Assert.That(yaml).Contains((CodeToken.Plain, "Release")); // a value, not a type
        await Assert.That(yaml).Contains((CodeToken.Plain, "http")); // its colon has no space after it
        await Assert.That(yaml).Contains((CodeToken.Constant, "true"));
        List<(CodeToken Kind, string Text)> toml = Runs("title = \"CushtyUI\"\n\"quoted key\" = false", "toml");
        await Assert.That(toml).Contains((CodeToken.Property, "title"));
        await Assert.That(toml).Contains((CodeToken.Property, "\"quoted key\""));
        await Assert.That(toml).Contains((CodeToken.String, "\"CushtyUI\""));
        await Assert.That(toml).Contains((CodeToken.Constant, "false"));
    }

    [Test]
    public async Task OutsideDataTrueIsStillAKeywordAndAStringBeforeAColonAString()
    {
        List<(CodeToken Kind, string Text)> runs = Runs("const box = { \"a\": true };");
        await Assert.That(runs).Contains((CodeToken.Keyword, "true"));
        await Assert.That(runs).Contains((CodeToken.String, "\"a\""));
    }

    [Test]
    public async Task AOneLetterNameIsOneCharacter()
    {
        // It took the character after it, and at the end of the code ran past it, which threw as it was typed.
        List<(CodeToken Kind, string Text)> runs = Runs("x=T;\na");
        string texts = string.Join('|', runs.Select(run => run.Text));
        await Assert.That(texts).IsEqualTo("x|=|T|;|\n|a");
        await Assert.That(runs).Contains((CodeToken.Type, "T"));
        await Assert.That(Runs("f(1)")).Contains((CodeToken.Function, "f"));
        await Assert.That(Runs("a: 1", "yaml")).Contains((CodeToken.Property, "a"));
    }

    [Test]
    [Arguments("ts")]
    [Arguments("python")]
    [Arguments("sql")]
    [Arguments("json")]
    [Arguments("yaml")]
    [Arguments("toml")]
    public async Task CodeCutOffAnywhereIsStillSplit(string language)
    {
        // As it is while someone types it: every beginning of it, with runs that take all of it and nothing past it.
        const string Code =
            "@a $ _ x=.5 /* b */ c / d -- e\n"
            + "# f 'g\\' \"h\\\"\" `i\nj` k: 'l', m(1_0) // n\r\n\t{ é: T } /*";
        for (int end = 0; end <= Code.Length; end++)
        {
            string code = Code[..end];
            string runs = string.Concat(Runs(code, language).Select(run => run.Text));
            await Assert.That(runs).IsEqualTo(code);
        }
    }

    [Test]
    public async Task EveryWordOfTheLanguagesIsAKeywordAndNoneLikeItIs()
    {
        const string Words =
            "abstract and as async await break case catch class const continue def default defer delete do elif else "
            + "enum export extends false final finally fn for from func function go if impl implements import in "
            + "instanceof interface is let match mod module mut namespace new nil None not null or override package "
            + "private protected pub public readonly return self static struct super switch this throw trait True "
            + "False true try type typeof undefined use using var virtual void while with yield fi then done "
            + "esac echo local";
        string[] words = Words.Split(' ');
        foreach (string word in words)
        {
            await Assert.That(Runs(word, "csharp")[0]).IsEqualTo((CodeToken.Keyword, word));
            foreach (string like in (string[])[word + "_", "_" + word, word[..^1] + "9", word.ToUpperInvariant()])
            {
                await Assert.That(Runs(like, "csharp")[0].Kind).IsNotEqualTo(CodeToken.Keyword);
            }
        }
    }

    // Each run of code in a language (TypeScript unless named) the tokenizer finds, with its kind.
    private static List<(CodeToken Kind, string Text)> Runs(string code, string language = "ts")
    {
        var runs = new List<(CodeToken Kind, string Text)>();
        for (int at = 0; at < code.Length;)
        {
            (CodeToken kind, int length) = CodeTokenizer.Next(code, at, language);
            runs.Add((kind, code.Substring(at, length)));
            at += length;
        }

        return runs;
    }
}
