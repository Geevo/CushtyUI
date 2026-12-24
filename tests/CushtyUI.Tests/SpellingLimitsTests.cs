using System.Text;
using CushtyUI.Text;

namespace CushtyUI.Tests;

/// <summary>
/// A dictionary is a file an app may be given, and a word is what a person types: neither should take the
/// process's memory, its stack or a minute of its time.
/// </summary>
public class SpellingLimitsTests
{
    private static HunspellDictionary Dictionary(string aff, string dic) => HunspellDictionary.Load(
        new MemoryStream(Encoding.UTF8.GetBytes(aff)), new MemoryStream(Encoding.UTF8.GetBytes(dic)));

    // The .dic's first line sized the word table: 800,000,000 doubled past int.MaxValue and its power of two was
    // looked for forever; 500,000,000 asked for 8 GB.
    [Test]
    public async Task AWordCountLargerThanTheFileIsNotBelieved()
    {
        Task<bool> load = Task.Run(() => Dictionary("", "800000000\nword\n").Check("word"));

        bool known = await load.WaitAsync(TimeSpan.FromSeconds(20));

        await Assert.That(known).IsTrue();
    }

    // A suffix's strip sized a buffer on the stack, 5,000,000 characters of it 10 MB, past any thread's stack.
    [Test]
    public async Task ARuleLongerThanAWordIsDropped()
    {
        string aff = "SFX S Y 2\nSFX S " + new string('y', 300_000) + " ies .\nSFX S y ies [^aeiou]y\n";
        HunspellDictionary dictionary = Dictionary(aff, "1\nfly/S\n");
        bool known = false;
        var small = new Thread(() => known = dictionary.Check("flies"), maxStackSize: 256 * 1024);
        small.Start();
        small.Join();

        await Assert.That(known).IsTrue();
    }

    // Splits multiply where a word's pieces are words: with "a", "aa" and "aaa" compounding, 28 letters took a
    // second and each letter more three times as long.
    [Test]
    public async Task ACompoundOfManyPiecesIsCheckedInTime()
    {
        HunspellDictionary flags = Dictionary("COMPOUNDFLAG X\nCOMPOUNDMIN 1\n", "3\na/X\naa/X\naaa/X\n");
        HunspellDictionary rules = Dictionary(
            "COMPOUNDMIN 1\nCOMPOUNDRULE 1\nCOMPOUNDRULE A*B\n", "3\na/A\naa/A\nb/B\n");
        await Assert.That(flags.Check("aaaa")).IsTrue();
        await Assert.That(rules.Check("aaab")).IsTrue();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        string many = new('a', 99);
        Task<bool> check = Task.Run(() => flags.Check(many + "b") || rules.Check(many + "c"));
        bool known = await check.WaitAsync(TimeSpan.FromSeconds(20));

        await Assert.That(known).IsFalse();
        await Assert.That(watch.ElapsedMilliseconds).IsLessThan(2000);
    }

    // The learned words are a file of one a line: "good\nbad" learned came back as two words.
    [Test]
    public async Task ALearnedWordHoldsNoLineEnd()
    {
        string file = Path.Combine(Path.GetTempPath(), $"cushtyui-learned-{Guid.NewGuid():N}.txt");
        try
        {
            var checker = new SpellChecker { LearnedWordsFile = file };
            checker.Learn("good\nbad");
            checker.Learn("fine");

            var again = new SpellChecker { LearnedWordsFile = file };

            await Assert.That(again.LearnedWords.Contains("bad")).IsFalse();
            await Assert.That(again.LearnedWords.Contains("fine")).IsTrue();
        }
        finally
        {
            File.Delete(file);
        }
    }
}
