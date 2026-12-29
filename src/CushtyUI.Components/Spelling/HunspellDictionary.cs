// The contents of this file are subject to the Mozilla Public License Version 1.1 (the "License"); you may not use
// this file except in compliance with the License. You may obtain a copy of the License at
// https://www.mozilla.org/MPL/ and in MPL-1.1.txt beside this file.
//
// Software distributed under the License is distributed on an "AS IS" basis, WITHOUT WARRANTY OF ANY KIND, either
// express or implied. See the License for the specific language governing rights and limitations under the License.
//
// The Original Code is Hunspell, based on MySpell. The Initial Developers of the Original Code are Kevin Hendricks
// (MySpell) and László Németh (Hunspell). Portions created by the Initial Developers are Copyright (C) 2002-2022 the
// Initial Developers. All Rights Reserved.
//
// Contributor(s): CushtyUI, which made this C# version of it in November 2026.

using System.Text;

namespace CushtyUI.Text;

/// <summary>
/// A Hunspell dictionary (an <c>.aff</c> and a <c>.dic</c> file) read in C#, with no native library.
/// <see cref="Check"/> answers whether a word is spelled right, as libhunspell would; <see cref="Suggest"/>
/// offers what it might be. Checking allocates nothing. It is safe to check from several threads once loaded.
/// </summary>
/// <remarks>
/// Covers what common dictionaries use: <c>SET</c> (UTF-8 and the 8-bit sets), <c>FLAG</c> (characters, long
/// pairs, numbers, UTF-8) and <c>AF</c> aliases; prefixes and suffixes with conditions, cross products and two
/// levels of suffixes; <c>NEEDAFFIX</c>, <c>FORBIDDENWORD</c>, <c>KEEPCASE</c>, <c>NOSUGGEST</c>,
/// <c>ONLYINCOMPOUND</c>, <c>WORDCHARS</c>, <c>ICONV</c> and <c>BREAK</c>; capitalisation; compounds by flags
/// (<c>COMPOUNDFLAG</c>, <c>BEGIN</c>, <c>MIDDLE</c>, <c>END</c>, <c>COMPOUNDMIN</c>, <c>COMPOUNDWORDMAX</c>,
/// <c>CHECKCOMPOUNDDUP</c>, <c>CASE</c>, <c>TRIPLE</c>) and by <c>COMPOUNDRULE</c>. Suggestions use <c>REP</c>,
/// <c>MAP</c>, <c>KEY</c> and <c>TRY</c>, then a bounded n-gram pass. Morphology is not read.
/// </remarks>
public sealed partial class HunspellDictionary
{
    private const int MaxWordLength = 100;
    private const ushort ForbiddenDefault = 65510, OnlyUpcase = 65511;

    // Stems: one character table, one entry per stem (homonyms are separate entries), chained in hash buckets.
    private char[] _chars = [];
    private int _charCount;
    private Stem[] _stems = [];
    private int _stemCount;
    private int[] _buckets = [];
    private ushort[] _flagPool = [];
    private int _flagCount;

    private struct Stem
    {
        public int Start, Next, Flags;
        public ushort Length, FlagCount;
    }

    // Affixes, found by what they add: a word's last (or first) n characters key the rules adding exactly those.
    private readonly List<Affix> _prefixes = [], _suffixes = [];
    private readonly Dictionary<string, int[]> _prefixByAppend = [], _suffixByAppend = [];
    private Dictionary<string, int[]>.AlternateLookup<ReadOnlySpan<char>> _pfxLookup, _sfxLookup;
    private int _maxPrefixAppend, _maxSuffixAppend, _maxStrip;
    private readonly HashSet<ushort> _contClasses = [];
    private bool HaveContClass => _contClasses.Count > 0;

    private sealed class Affix
    {
        public ushort Flag;
        public bool Cross, Prefix;
        public string Strip = "", Append = "";
        public Cond[] Conds = [];
        public ushort[] Cont = [];
        public bool HasCont => Cont.Length > 0;
        public bool ContHas(ushort flag) => flag != 0 && Array.IndexOf(Cont, flag) >= 0;
    }

    private readonly struct Cond(string? set, bool negate, char literal)
    {
        public readonly string? Set = set; // null: a literal (or '.' for any)
        public readonly bool Negate = negate;
        public readonly char Literal = literal;
        public bool Matches(char character) =>
            Set == null ? Literal == '.' || Literal == character : Set.Contains(character) != Negate;
    }

    private enum FlagMode : byte { Char, Long, Num, Utf8 }
    private FlagMode _flagMode;
    private readonly List<ushort[]> _aliases = [];

    private ushort _forbidden = ForbiddenDefault, _needAffix, _keepCase, _noSuggest, _onlyInCompound;
    private ushort _compoundFlag, _compoundBegin, _compoundMiddle, _compoundEnd, _compoundPermit;
    private int _compoundMin = 3, _compoundWordMax = int.MaxValue;
    private bool _checkCompoundDup, _checkCompoundCase, _checkCompoundTriple, _fullStrip;
    // each element: the flags it accepts; a null entry follows a starred one
    private readonly List<ushort[][]> _compoundRules = [];
    private readonly List<byte[]> _compoundRuleQuant = []; // 0 once, 1 '*', 2 '?'
    private readonly HashSet<ushort> _compoundRuleFlags = [];
    private bool HasCompound => _compoundFlag != 0 || _compoundBegin != 0 || _compoundRules.Count > 0;

    private readonly List<(string From, string To)> _iconv = [];
    private readonly List<string> _breaks = ["-", "^-", "-$"];
    private readonly List<Rep> _reps = [];
    private readonly List<string> _maps = [];
    private string _key = "qwertyuiop|asdfghjkl|zxcvbnm";
    private string _tryCharacters = "";
    private int _maxNgramSuggestions = 4;
    private bool _noSplitSuggestions;

    private readonly record struct Rep(string Pattern, string Replacement, bool Start, bool End);

    /// <summary>The characters, beyond letters, that make up words in this language (<c>WORDCHARS</c>).</summary>
    public string WordChars { get; private set; } = "";

    /// <summary>The <c>.aff</c> file's character set, as it names it (<c>UTF-8</c>, <c>ISO8859-1</c>, ...).</summary>
    public string Encoding { get; private set; } = "ISO8859-1";

    /// <summary>The number of stems read from the <c>.dic</c> file, hidden capitalised forms included.</summary>
    public int StemCount => _stemCount;

    /// <summary>Roughly what the loaded tables hold, in bytes.</summary>
    public long ApproximateBytes => _charCount * 2L + _stemCount * 16L + _buckets.Length * 4L + _flagCount * 2L
        + (_prefixes.Count + _suffixes.Count) * 96L;

    private HunspellDictionary() { }

    /// <summary>Reads a dictionary from its two files.</summary>
    public static HunspellDictionary Load(string affPath, string dicPath)
    {
        using FileStream aff = File.OpenRead(affPath), dic = File.OpenRead(dicPath);
        return Load(aff, dic);
    }

    /// <summary>Reads a dictionary from two streams (an app can ship its own dictionary as resources).</summary>
    public static HunspellDictionary Load(Stream aff, Stream dic)
    {
        var dictionary = new HunspellDictionary();
        ReadOnlyMemory<byte> affBytes = ReadAll(aff);
        string set = FindSet(affBytes.Span);
        dictionary.Encoding = set;
        Func<ReadOnlyMemory<byte>, string> decode = Decoder(set);
        dictionary.ReadAff(decode(affBytes));
        dictionary.ReadDic(decode(ReadAll(dic)));
        return dictionary;
    }

    private static ReadOnlyMemory<byte> ReadAll(Stream stream)
    {
        if (stream is MemoryStream memory && memory.TryGetBuffer(out ArraySegment<byte> segment))
        {
            return segment;
        }

        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.GetBuffer().AsMemory(0, (int)copy.Length);
    }

    private static string FindSet(ReadOnlySpan<byte> aff)
    {
        int position = 0;
        while (position < aff.Length)
        {
            int next = aff[position..].IndexOf((byte)'\n');
            int end = next < 0 ? aff.Length : position + next;

            int lineStart = position;
            if (end - lineStart >= 3
                && aff[lineStart] == 0xEF
                && aff[lineStart + 1] == 0xBB
                && aff[lineStart + 2] == 0xBF)
            {
                lineStart += 3;
            }

            if (end - lineStart > 4
                && aff[lineStart] == 'S'
                && aff[lineStart + 1] == 'E'
                && aff[lineStart + 2] == 'T'
                && (aff[lineStart + 3] == ' ' || aff[lineStart + 3] == '\t'))
            {
                return System.Text.Encoding.ASCII.GetString(aff[(lineStart + 4)..end]).Trim();
            }

            position = end + 1;
        }

        return "ISO8859-1";
    }

    private static Func<ReadOnlyMemory<byte>, string> Decoder(string set)
    {
        string name = set.ToUpperInvariant().Replace("ISO-8859", "ISO8859").Replace("ISO_8859", "ISO8859");
        if (name is "UTF-8" or "UTF8")
        {
            return bytes => System.Text.Encoding.UTF8.GetString(bytes.Span).TrimStart('﻿');
        }

        string? upper = name == "ISO8859-1" ? null : HunspellCodePages.UpperHalf(name);
        if (upper == null)
        {
            return bytes => System.Text.Encoding.Latin1.GetString(bytes.Span);
        }

        return bytes => string.Create(bytes.Length, bytes, (chars, source) =>
        {
            ReadOnlySpan<byte> data = source.Span;
            for (int i = 0; i < data.Length; i++)
            {
                chars[i] = data[i] < 0x80 ? (char)data[i] : upper[data[i] - 0x80];
            }
        });
    }

    // ---- .aff ----

    private void ReadAff(string text)
    {
        var lines = text.Split('\n');
        for (int lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            string line = lines[lineIndex].TrimEnd('\r');
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] fields = Fields(line);
            if (fields.Length == 0)
            {
                continue;
            }

            string argument = fields.Length > 1 ? fields[1] : "";
            if (fields[0] is "PFX" or "SFX")
            {
                lineIndex = ReadAffixGroup(lines, lineIndex, fields, fields[0] == "PFX");
                continue;
            }

            bool taken = TakeFlag(fields[0], argument) || TakeSetting(fields[0], argument);
            if (!taken)
            {
                TakeListEntry(fields, argument);
            }
        }

        // a few dictionaries list ICONV pairs longest-first; match longest first regardless
        _iconv.Sort((first, second) => second.From.Length.CompareTo(first.From.Length));
        _pfxLookup = _prefixByAppend.GetAlternateLookup<ReadOnlySpan<char>>();
        _sfxLookup = _suffixByAppend.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    // A directive naming the flag that marks words for something: forbidden, kept in case, only in compounds.
    private bool TakeFlag(string directive, string argument)
    {
        switch (directive)
        {
            case "NOSUGGEST":
                _noSuggest = OneFlag(argument);
                return true;
            case "FORBIDDENWORD":
                _forbidden = OneFlag(argument);
                return true;
            case "NEEDAFFIX" or "PSEUDOROOT":
                _needAffix = OneFlag(argument);
                return true;
            case "KEEPCASE":
                _keepCase = OneFlag(argument);
                return true;
            case "ONLYINCOMPOUND":
                _onlyInCompound = OneFlag(argument);
                return true;
            case "COMPOUNDFLAG":
                _compoundFlag = OneFlag(argument);
                return true;
            case "COMPOUNDBEGIN":
                _compoundBegin = OneFlag(argument);
                return true;
            case "COMPOUNDMIDDLE":
                _compoundMiddle = OneFlag(argument);
                return true;
            case "COMPOUNDEND" or "COMPOUNDLAST":
                _compoundEnd = OneFlag(argument);
                return true;
            case "COMPOUNDPERMITFLAG":
                _compoundPermit = OneFlag(argument);
                return true;
            default:
                return false;
        }
    }

    // A directive of one value: how flags are written, the letters suggestions try, a number, or a switch.
    private bool TakeSetting(string directive, string argument)
    {
        switch (directive)
        {
            case "FLAG":
                _flagMode = argument switch
                {
                    "long" => FlagMode.Long,
                    "num" => FlagMode.Num,
                    "UTF-8" => FlagMode.Utf8,
                    _ => FlagMode.Char,
                };
                return true;
            case "TRY":
                _tryCharacters = argument;
                return true;
            case "KEY":
                _key = argument;
                return true;
            case "WORDCHARS":
                WordChars = argument;
                return true;
            case "COMPOUNDMIN":
                if (int.TryParse(argument, out int minimum))
                {
                    _compoundMin = Math.Max(1, minimum);
                }

                return true;
            case "COMPOUNDWORDMAX":
                if (int.TryParse(argument, out int maximum))
                {
                    _compoundWordMax = maximum;
                }

                return true;
            case "MAXNGRAMSUGS":
                if (int.TryParse(argument, out int suggestions))
                {
                    _maxNgramSuggestions = suggestions;
                }

                return true;
            case "CHECKCOMPOUNDDUP":
                _checkCompoundDup = true;
                return true;
            case "CHECKCOMPOUNDCASE":
                _checkCompoundCase = true;
                return true;
            case "CHECKCOMPOUNDTRIPLE":
                _checkCompoundTriple = true;
                return true;
            case "FULLSTRIP":
                _fullStrip = true;
                return true;
            case "NOSPLITSUGS":
                _noSplitSuggestions = true;
                return true;
            default:
                return false;
        }
    }

    // One line of a table: a flag alias, a compound rule, an input conversion, a word break, a replacement or a map
    // of related letters. A table's first line, its count, is passed over.
    private void TakeListEntry(string[] fields, string argument)
    {
        switch (fields[0])
        {
            case "AF":
                if (_aliasesExpected < 0 && int.TryParse(argument, out int count))
                {
                    _aliasesExpected = count;
                    return;
                }

                _aliases.Add(Sorted(ParseFlags(argument)));
                return;
            case "COMPOUNDRULE":
                if (fields.Length > 1 && int.TryParse(argument, out _) && !_compoundRuleCountSeen)
                {
                    _compoundRuleCountSeen = true;
                    return;
                }

                ParseCompoundRule(argument);
                return;
            case "ICONV":
                if (fields.Length > 2)
                {
                    _iconv.Add((fields[1], fields[2].Replace('_', ' ')));
                }

                return;
            case "BREAK":
                if (!_breakSeen)
                {
                    _breakSeen = true;
                    _breaks.Clear();
                    if (int.TryParse(argument, out _))
                    {
                        return;
                    }
                }

                _breaks.Add(argument);
                return;
            case "REP":
                if (fields.Length > 2)
                {
                    AddRep(fields[1], fields[2].Replace('_', ' '));
                }

                return;
            case "MAP":
                if (fields.Length > 1 && !int.TryParse(argument, out _))
                {
                    _maps.Add(argument);
                }

                return;
        }
    }

    // A replacement, '^' and '$' tying it to the word's start or end.
    private void AddRep(string pattern, string replacement)
    {
        bool start = pattern.StartsWith('^'), end = pattern.EndsWith('$') && pattern.Length > 1;
        if (start)
        {
            pattern = pattern[1..];
        }

        if (end)
        {
            pattern = pattern[..^1];
        }

        if (pattern.Length > 0)
        {
            _reps.Add(new Rep(pattern.Replace('_', ' '), replacement, start, end));
        }
    }

    private int _aliasesExpected = -1;
    private bool _compoundRuleCountSeen, _breakSeen;

    private static string[] Fields(string line) => line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

    private int ReadAffixGroup(string[] lines, int lineIndex, string[] head, bool prefix)
    {
        if (head.Length < 4 || !int.TryParse(head[3], out int count))
        {
            return lineIndex;
        }

        ushort flag = OneFlag(head[1]);
        bool cross = head[2] == "Y";
        var byAppend = prefix ? _prefixByAppend : _suffixByAppend;
        List<Affix> list = prefix ? _prefixes : _suffixes;
        var pending = new Dictionary<string, List<int>>();
        Span<ushort> flagBuffer = stackalloc ushort[CommonFlags];
        int read = 0;
        while (read < count && lineIndex + 1 < lines.Length)
        {
            string line = lines[++lineIndex].TrimEnd('\r');
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] fields = Fields(line);
            read++;
            if (fields.Length < 4 || fields[0] != head[0])
            {
                continue;
            }

            var affix = new Affix { Flag = flag, Cross = cross, Prefix = prefix };
            affix.Strip = fields[2] == "0" ? "" : fields[2];
            string add = fields[3];
            int slash = add.IndexOf('/');
            if (slash >= 0)
            {
                affix.Cont = FlagsOrAlias(add.AsSpan(slash + 1), flagBuffer).ToArray();
                add = add[..slash];
                foreach (ushort contClass in affix.Cont)
                {
                    _contClasses.Add(contClass);
                }
            }

            affix.Append = add == "0" ? "" : add;
            // A rule taking or adding more than a word can hold never applies, and its length sizes buffers on
            // the stack: one of 100,000 characters overflowed it.
            if (affix.Strip.Length > MaxWordLength || affix.Append.Length > MaxWordLength)
            {
                continue;
            }

            affix.Conds = ParseCondition(fields.Length > 4 ? fields[4] : ".");
            if (affix.Conds.Length == 1 && affix.Conds[0].Set == null && affix.Conds[0].Literal == '.')
            {
                affix.Conds = [];
            }

            list.Add(affix);
            _maxStrip = Math.Max(_maxStrip, affix.Strip.Length);
            if (prefix)
            {
                _maxPrefixAppend = Math.Max(_maxPrefixAppend, affix.Append.Length);
            }
            else
            {
                _maxSuffixAppend = Math.Max(_maxSuffixAppend, affix.Append.Length);
            }

            if (!pending.TryGetValue(affix.Append, out var index))
            {
                pending[affix.Append] = index = [];
            }

            index.Add(list.Count - 1);
        }

        foreach (var (key, idx) in pending)
        {
            if (byAppend.TryGetValue(key, out int[]? old))
            {
                byAppend[key] = [.. old, .. idx];
            }
            else
            {
                byAppend[key] = [.. idx];
            }
        }

        return lineIndex;
    }

    private static Cond[] ParseCondition(string condition)
    {
        var conds = new List<Cond>();
        for (int i = 0; i < condition.Length; i++)
        {
            if (condition[i] == '[')
            {
                int end = condition.IndexOf(']', i + 1);
                if (end < 0)
                {
                    end = condition.Length;
                }

                bool negated = i + 1 < condition.Length && condition[i + 1] == '^';
                string set = condition[(i + (negated ? 2 : 1))..end];
                conds.Add(new Cond(set, negated, '\0'));
                i = end;
            }
            else
            {
                conds.Add(new Cond(null, false, condition[i]));
            }
        }

        return [.. conds];
    }

    private void ParseCompoundRule(string rule)
    {
        var elems = new List<ushort[]>();
        var quants = new List<byte>();
        int position = 0;
        while (position < rule.Length)
        {
            char character = rule[position];
            if (character == '*' || character == '?')
            {
                if (quants.Count > 0)
                {
                    quants[^1] = character == '*' ? (byte)1 : (byte)2;
                }

                position++;
                continue;
            }

            ushort[] accepts;
            if (character == '(')
            {
                int end = rule.IndexOf(')', position);
                if (end < 0)
                {
                    end = rule.Length;
                }

                accepts = ParseFlags(rule[(position + 1)..end]);
                position = end + 1;
            }
            else if (_flagMode == FlagMode.Long && position + 1 < rule.Length)
            {
                accepts = [(ushort)((rule[position] << 8) | rule[position + 1])];
                position += 2;
            }
            else if (_flagMode == FlagMode.Num)
            {
                accepts = [OneFlag(rule[position..])];
                position = rule.Length;
            }
            else
            {
                accepts = [rule[position]];
                position++;
            }

            elems.Add(accepts);
            quants.Add(0);
            foreach (ushort accepted in accepts)
            {
                _compoundRuleFlags.Add(accepted);
            }
        }

        _compoundRules.Add([.. elems]);
        _compoundRuleQuant.Add([.. quants]);
    }

    private ushort OneFlag(string text)
    {
        ReadOnlySpan<ushort> flags = ParseFlags(text, stackalloc ushort[CommonFlags]);
        return flags.Length > 0 ? flags[0] : (ushort)0;
    }

    private ReadOnlySpan<ushort> FlagsOrAlias(ReadOnlySpan<char> text, Span<ushort> buffer)
    {
        if (_aliases.Count > 0 && int.TryParse(text, out int alias))
        {
            return alias >= 1 && alias <= _aliases.Count ? _aliases[alias - 1] : [];
        }

        Span<ushort> flags = ParseFlags(text, buffer);
        flags.Sort();
        return flags;
    }

    private const int CommonFlags = 64;

    private ushort[] ParseFlags(string text) => ParseFlags(text, stackalloc ushort[CommonFlags]).ToArray();

    private Span<ushort> ParseFlags(ReadOnlySpan<char> text, Span<ushort> buffer)
    {
        if (text.Length > buffer.Length)
        {
            buffer = new ushort[text.Length];
        }

        int count = 0;
        switch (_flagMode)
        {
            case FlagMode.Long:
                for (int i = 0; i + 1 < text.Length; i += 2)
                {
                    buffer[count++] = (ushort)((text[i] << 8) | text[i + 1]);
                }

                break;
            case FlagMode.Num:
                foreach (Range part in text.Split(','))
                {
                    if (ushort.TryParse(text[part].Trim(), out ushort flag))
                    {
                        buffer[count++] = flag;
                    }
                }

                break;
            default:
                foreach (char character in text)
                {
                    buffer[count++] = character;
                }

                break;
        }

        return buffer[..count];
    }

    private static ushort[] Sorted(ushort[] flags)
    {
        Array.Sort(flags);
        return flags;
    }

    // ---- .dic ----

    private void ReadDic(string text)
    {
        int pos = 0, lineNo = 0;
        Span<ushort> flagBuffer = stackalloc ushort[CommonFlags];
        Span<char> converted = stackalloc char[MaxWordLength * 2];
        while (pos < text.Length)
        {
            int end = text.IndexOf('\n', pos);
            if (end < 0)
            {
                end = text.Length;
            }

            ReadOnlySpan<char> line = text.AsSpan(pos, end - pos).TrimEnd('\r');
            pos = end + 1;
            if (lineNo++ == 0)
            {
                int.TryParse(line.Trim(), out int count);
                // The count is the file's word, sizing the table: each entry takes two characters at least, and
                // 800,000,000 doubled past int.MaxValue, where finding its power of two never ended.
                count = Math.Clamp(count, 0, text.Length / 2);
                _buckets = new int[NextPow2(Math.Max(1024, count * 2))];
                Array.Fill(_buckets, -1);
                _tails = new int[_buckets.Length];
                // Allow a few hidden capitalised forms. Bound the initial reservation even for a bad count.
                int stems = Math.Clamp(count + (count / 16), 16, 65536);
                _stems = new Stem[stems];
                _chars = new char[Math.Min(text.Length, stems * 12)];
                _flagPool = new ushort[stems * 2];
                continue;
            }

            if (line.IsEmpty || line[0] == '\t' || line[0] == '#' && line.Length > 1 && line[1] == ' ')
            {
                continue;
            }
            // The morphological fields start at a tab, or at a space before a "xx:" field.
            int cut = line.IndexOf('\t');
            if (cut < 0)
            {
                for (int i = 1; i + 3 < line.Length; i++)
                {
                    if (line[i] == ' ' && line[i + 3] == ':' && line[i + 1] != ' ' && line[i + 2] != ' ')
                    {
                        cut = i;
                        break;
                    }
                }
            }

            if (cut >= 0)
            {
                line = line[..cut].TrimEnd(' ');
            }
            // word/flags, with "\/" for a slash in the word
            int slash = -1;
            for (int i = 1; i < line.Length; i++)
            {
                if (line[i] == '/' && line[i - 1] != '\\')
                {
                    slash = i;
                    break;
                }
            }

            scoped ReadOnlySpan<char> stem = slash >= 0 ? line[..slash] : line;
            if (stem.Contains("\\/", StringComparison.Ordinal))
            {
                stem = stem.ToString().Replace("\\/", "/");
            }

            int length = Convert(stem, converted);
            if (length >= 0)
            {
                stem = converted[..length];
            }

            if (stem.Length == 0 || stem.Length > MaxWordLength)
            {
                continue;
            }

            ReadOnlySpan<ushort> flags = slash < 0 ? [] : FlagsOrAlias(line[(slash + 1)..].Trim(), flagBuffer);
            AddStem(stem, flags);
            AddHiddenCapitalised(stem, flags);
        }

        _tails = [];
    }

    private int[] _tails = [];

    private static int NextPow2(int value)
    {
        int power = 1;
        while (power < value)
        {
            power <<= 1;
        }

        return power;
    }

    // As libhunspell: a hidden capitalised form is dropped if the word is already there, and a real word
    // takes over a hidden form of the same spelling (so "CD/SM" and "Cd" make no "Cds").
    private void AddStem(ReadOnlySpan<char> word, ReadOnlySpan<ushort> flags, bool hidden = false)
    {
        for (int homonym = _buckets.Length == 0 ? -1 : Find(word); homonym >= 0; homonym = NextHomonym(homonym, word))
        {
            if (hidden)
            {
                return;
            }

            if (Has(homonym, OnlyUpcase))
            {
                if (_flagCount + flags.Length > _flagPool.Length)
                {
                    Array.Resize(ref _flagPool, Math.Max(_flagPool.Length * 2, _flagCount + flags.Length));
                }

                flags.CopyTo(_flagPool.AsSpan(_flagCount));
                _stems[homonym].Flags = _flagCount;
                _stems[homonym].FlagCount = (ushort)flags.Length;
                _flagCount += flags.Length;
                return;
            }
        }

        if (_charCount + word.Length > _chars.Length)
        {
            Array.Resize(ref _chars, Math.Max(_chars.Length * 2, _charCount + word.Length));
        }

        word.CopyTo(_chars.AsSpan(_charCount));
        if (_flagCount + flags.Length > _flagPool.Length)
        {
            Array.Resize(ref _flagPool, Math.Max(_flagPool.Length * 2, _flagCount + flags.Length));
        }

        flags.CopyTo(_flagPool.AsSpan(_flagCount));
        if (_stemCount == _stems.Length)
        {
            Array.Resize(ref _stems, _stems.Length * 2);
        }

        if (_stemCount * 2 > _buckets.Length)
        {
            Rehash();
        }

        int bucket = (int)(Hash(word) & (uint)(_buckets.Length - 1));
        _stems[_stemCount] = new Stem
        {
            Start = _charCount,
            Length = (ushort)word.Length,
            Flags = _flagCount,
            FlagCount = (ushort)flags.Length,
            Next = -1
        };
        // homonyms keep the file's order: append at the chain's end
        if (_buckets[bucket] < 0)
        {
            _buckets[bucket] = _stemCount;
        }
        else
        {
            _stems[_tails[bucket]].Next = _stemCount;
        }

        _tails[bucket] = _stemCount;
        _stemCount++;
        _charCount += word.Length;
        _flagCount += flags.Length;
    }

    private void Rehash()
    {
        _buckets = new int[_buckets.Length * 2];
        _tails = new int[_buckets.Length];
        Array.Fill(_buckets, -1);
        for (int i = 0; i < _stemCount; i++)
        {
            _stems[i].Next = -1;
            int bucket = (int)(Hash(StemText(i)) & (uint)(_buckets.Length - 1));
            if (_buckets[bucket] < 0)
            {
                _buckets[bucket] = i;
            }
            else
            {
                _stems[_tails[bucket]].Next = i;
            }

            _tails[bucket] = i;
        }
    }

    // Mixed case words (OpenOffice, McDonald) and capitals with affixes (CIA/M) also match in capitals:
    // a hidden Title Case form that only an all-capitals word may use, as libhunspell adds.
    private void AddHiddenCapitalised(ReadOnlySpan<char> word, ReadOnlySpan<ushort> flags)
    {
        CapType capType = CapTypeOf(word);
        if (!(capType is CapType.Huh or CapType.HuhInit || (capType == CapType.All && flags.Length > 0)))
        {
            return;
        }

        if (flags.Contains(_forbidden))
        {
            return;
        }

        Span<ushort> withUpcase = flags.Length <= CommonFlags
            ? stackalloc ushort[flags.Length + 1]
            : new ushort[flags.Length + 1];
        flags.CopyTo(withUpcase);
        withUpcase[^1] = OnlyUpcase;
        withUpcase.Sort();
        Span<char> chars = stackalloc char[word.Length];
        word.ToLowerInvariant(chars);
        chars[0] = char.ToUpperInvariant(chars[0]);
        AddStem(chars, withUpcase, hidden: true);
    }

    private static uint Hash(ReadOnlySpan<char> text)
    {
        uint hash = 2166136261;
        foreach (char character in text)
        {
            hash = (hash ^ character) * 16777619;
        }

        return hash;
    }

    private ReadOnlySpan<char> StemText(int stem) => _chars.AsSpan(_stems[stem].Start, _stems[stem].Length);
    private ReadOnlySpan<ushort> StemFlags(int stem) => _flagPool.AsSpan(_stems[stem].Flags, _stems[stem].FlagCount);

    private bool Has(int stem, ushort flag) =>
        flag != 0 && _stems[stem].FlagCount > 0 && StemFlags(stem).BinarySearch(flag) >= 0;

    private int Find(ReadOnlySpan<char> word)
    {
        if (_buckets.Length == 0)
        {
            return -1;
        }

        for (int i = _buckets[(int)(Hash(word) & (uint)(_buckets.Length - 1))]; i >= 0; i = _stems[i].Next)
        {
            if (_stems[i].Length == word.Length && StemText(i).SequenceEqual(word))
            {
                return i;
            }
        }

        return -1;
    }

    private int NextHomonym(int stem, ReadOnlySpan<char> word)
    {
        for (stem = _stems[stem].Next; stem >= 0; stem = _stems[stem].Next)
        {
            if (_stems[stem].Length == word.Length && StemText(stem).SequenceEqual(word))
            {
                return stem;
            }
        }

        return -1;
    }

    /// <summary>True if the word is a stem in the <c>.dic</c> file (no affixes, any flags).</summary>
    public bool ContainsStem(ReadOnlySpan<char> word) => Find(word) >= 0;

    // ---- capitalisation ----

    private enum CapType : byte { No, Init, All, Huh, HuhInit }

    private static CapType CapTypeOf(ReadOnlySpan<char> word)
    {
        int upper = 0, letters = 0;
        foreach (char character in word)
        {
            if (char.IsUpper(character))
            {
                upper++;
            }

            if (char.ToLowerInvariant(character) != char.ToUpperInvariant(character))
            {
                letters++;
            }
        }

        if (upper == 0)
        {
            return CapType.No;
        }

        bool first = char.IsUpper(word[0]);
        if (first && upper == 1)
        {
            return CapType.Init;
        }

        if (upper == letters)
        {
            return CapType.All;
        }

        return first ? CapType.HuhInit : CapType.Huh;
    }

    private static void ToLower(ReadOnlySpan<char> src, Span<char> dst)
    {
        for (int i = 0; i < src.Length; i++)
        {
            dst[i] = char.ToLowerInvariant(src[i]);
        }
    }

    private static void ToTitle(ReadOnlySpan<char> src, Span<char> dst)
    {
        ToLower(src, dst);
        if (dst.Length > 0)
        {
            dst[0] = char.ToUpperInvariant(dst[0]);
        }
    }

    // ICONV, longest match first. Returns the new length, or -1 if nothing changed.
    private int Convert(ReadOnlySpan<char> word, Span<char> dst)
    {
        if (_iconv.Count == 0)
        {
            return -1;
        }

        bool changed = false;
        int length = 0;
        for (int i = 0; i < word.Length;)
        {
            bool hit = false;
            foreach (var (from, to) in _iconv)
            {
                if (from.Length > 0
                    && word[i..].StartsWith(from, StringComparison.Ordinal)
                    && length + to.Length <= dst.Length)
                {
                    to.CopyTo(dst[length..]);
                    length += to.Length;
                    i += from.Length;
                    hit = changed = true;
                    break;
                }
            }

            if (hit)
            {
                continue;
            }

            if (length >= dst.Length)
            {
                return -1;
            }

            dst[length++] = word[i++];
        }

        return changed ? length : -1;
    }

    // ---- checking ----

    /// <summary>True if <paramref name="word"/> is spelled right. Allocates nothing.</summary>
    public bool Check(ReadOnlySpan<char> word) => Spell(word, 0);

    private bool Spell(ReadOnlySpan<char> input, int depth)
    {
        if (input.IsEmpty || input.Length > MaxWordLength)
        {
            return false;
        }

        Span<char> converted = stackalloc char[MaxWordLength * 2];
        int convertedLength = Convert(input, converted);
        ReadOnlySpan<char> word = convertedLength >= 0 ? converted[..convertedLength] : input;
        word = word.Trim(' ');
        int dots = 0;
        while (word.Length > 0 && word[^1] == '.')
        {
            word = word[..^1];
            dots++;
        }

        if (word.IsEmpty)
        {
            return false;
        }

        if (IsNumber(word))
        {
            return true;
        }

        bool forbidden = false;
        int result = -1;
        CapType capType = CapTypeOf(word);
        Span<char> buffer = stackalloc char[word.Length + 1];
        Span<char> lowerBuffer = stackalloc char[word.Length + 1];
        switch (capType)
        {
            case CapType.No:
            case CapType.Huh:
            case CapType.HuhInit:
                result = CheckWord(word, ref forbidden, initCap: false);
                if (result < 0 && dots > 0 && !forbidden)
                {
                    result = CheckWord(WithDot(word, buffer), ref forbidden, false);
                }

                break;
            case CapType.All:
                result = CheckWord(word, ref forbidden, false);
                if (result >= 0)
                {
                    break;
                }

                if (dots > 0 && !forbidden)
                {
                    result = CheckWord(WithDot(word, buffer), ref forbidden, false);
                    if (result >= 0)
                    {
                        break;
                    }
                }

                goto case CapType.Init;
            case CapType.Init:
                {
                    Span<char> lower = lowerBuffer[..word.Length];
                    ToLower(word, lower);
                    Span<char> title = buffer[..word.Length];
                    ToTitle(word, title);
                    bool titleForbidden = false;
                    result = CheckWord(title, ref titleForbidden, initCap: capType == CapType.Init);
                    if (titleForbidden)
                    {
                        forbidden = true;
                        result = -1;
                        break;
                    }

                    if (result >= 0 && Has(result, _keepCase) && capType == CapType.All)
                    {
                        result = -1;
                    }

                    if (result >= 0)
                    {
                        break;
                    }

                    result = CheckWord(lower, ref forbidden, false);
                    if (result < 0 && dots > 0 && !forbidden)
                    {
                        Span<char> withDot = stackalloc char[word.Length + 1];
                        result = CheckWord(WithDot(lower, withDot), ref forbidden, false);
                        if (result < 0)
                        {
                            result = CheckWord(WithDot(title, withDot), ref forbidden, capType == CapType.Init);
                            if (result >= 0 && Has(result, _keepCase) && capType == CapType.All)
                            {
                                result = -1;
                            }

                            break;
                        }
                    }

                    if (result >= 0 && Has(result, _keepCase))
                    {
                        result = -1;
                    }

                    break;
                }
        }

        if (result >= 0)
        {
            return true;
        }

        if (forbidden || depth > 8)
        {
            return false;
        }

        return CheckBreaks(word, depth);
    }

    private static Span<char> WithDot(ReadOnlySpan<char> word, Span<char> buffer)
    {
        word.CopyTo(buffer);
        buffer[word.Length] = '.';
        return buffer[..(word.Length + 1)];
    }

    // Digits with single separators between them (1,000.50, 2023-11-15) are always right.
    private static bool IsNumber(ReadOnlySpan<char> word)
    {
        bool separator = false;
        for (int i = 0; i < word.Length; i++)
        {
            char character = word[i];
            if (character >= '0' && character <= '9')
            {
                separator = false;
            }
            else if (character is ',' or '.' or '-')
            {
                if (separator || i == 0)
                {
                    return false;
                }

                separator = true;
            }
            else
            {
                return false;
            }
        }

        return !separator;
    }

    private bool CheckBreaks(ReadOnlySpan<char> word, int depth)
    {
        if (_breaks.Count == 0)
        {
            return false;
        }

        int breaks = 0;
        foreach (string pattern in _breaks)
        {
            ReadOnlySpan<char> trimmed = pattern.AsSpan().Trim("^$");
            if (trimmed.Length == 0)
            {
                continue;
            }

            for (int at = word.IndexOf(trimmed, StringComparison.Ordinal); at >= 0; at = NextIndex(word, trimmed, at))
            {
                breaks++;
            }
        }

        if (breaks >= 10)
        {
            return false;
        }

        foreach (string pattern in _breaks)
        {
            if (pattern.Length > 1 && pattern[0] == '^')
            {
                ReadOnlySpan<char> prefix = pattern.AsSpan(1);
                if (word.StartsWith(prefix, StringComparison.Ordinal)
                    && word.Length > prefix.Length
                    && Spell(word[prefix.Length..], depth + 1))
                {
                    return true;
                }
            }

            if (pattern.Length > 1 && pattern[^1] == '$')
            {
                ReadOnlySpan<char> suffix = pattern.AsSpan(0, pattern.Length - 1);
                if (word.EndsWith(suffix, StringComparison.Ordinal)
                    && word.Length > suffix.Length
                    && Spell(word[..^suffix.Length], depth + 1))
                {
                    return true;
                }
            }
        }

        foreach (string pattern in _breaks)
        {
            if (pattern.Length == 0 || pattern[0] == '^' || pattern[^1] == '$')
            {
                continue;
            }

            int found = word.IndexOf(pattern, StringComparison.Ordinal);
            if (found > 0 && found < word.Length - pattern.Length)
            {
                if (!Spell(word[(found + pattern.Length)..], depth + 1))
                {
                    continue;
                }

                if (Spell(word[..found], depth + 1))
                {
                    return true;
                }

                int last = word.LastIndexOf(pattern, StringComparison.Ordinal);
                if (last > found && last < word.Length - pattern.Length)
                {
                    if (!Spell(word[(last + pattern.Length)..], depth + 1))
                    {
                        continue;
                    }

                    if (Spell(word[..last], depth + 1))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static int NextIndex(ReadOnlySpan<char> word, ReadOnlySpan<char> pattern, int at)
    {
        int next = word[(at + 1)..].IndexOf(pattern, StringComparison.Ordinal);
        return next < 0 ? -1 : at + 1 + next;
    }

    // A word as written, with its affixes, or as a compound. Returns the root's stem, or -1.
    private int CheckWord(ReadOnlySpan<char> word, ref bool forbidden, bool initCap)
    {
        int entry = Find(word);
        if (entry >= 0)
        {
            if (Has(entry, _forbidden))
            {
                forbidden = true;
                return -1;
            }

            while (entry >= 0 && _stems[entry].FlagCount > 0
                   && (Has(entry, _needAffix) || Has(entry, _onlyInCompound) || (initCap && Has(entry, OnlyUpcase))))
            {
                entry = NextHomonym(entry, word);
            }
        }

        if (entry < 0)
        {
            entry = AffixCheck(word, 0, inCompound: false);
            if (entry >= 0 && (Has(entry, _onlyInCompound) || (initCap && Has(entry, OnlyUpcase))))
            {
                entry = -1;
            }

            if (entry >= 0)
            {
                if (Has(entry, _forbidden))
                {
                    forbidden = true;
                    return -1;
                }
            }
            else if (HasCompound)
            {
                entry = CompoundCheck(word, 0);
            }
        }

        return entry;
    }

    private int AffixCheck(ReadOnlySpan<char> word, ushort needFlag, bool inCompound)
    {
        int result = PrefixCheck(word, needFlag, inCompound);
        if (result >= 0)
        {
            return result;
        }

        result = SuffixCheck(word, cross: false, null, 0, needFlag, inCompound);
        if (result >= 0 || !HaveContClass)
        {
            return result;
        }

        result = SuffixCheckTwoSfx(word, cross: false, null, needFlag);
        if (result >= 0)
        {
            return result;
        }

        return PrefixCheckTwoSfx(word, needFlag);
    }

    private int PrefixCheck(ReadOnlySpan<char> word, ushort needFlag, bool inCompound)
    {
        int max = Math.Min(_maxPrefixAppend, word.Length);
        for (int len = 0; len <= max; len++)
        {
            if (!_pfxLookup.TryGetValue(word[..len], out int[]? rules))
            {
                continue;
            }

            foreach (int rule in rules)
            {
                Affix prefix = _prefixes[rule];
                if (!inCompound && prefix.ContHas(_onlyInCompound))
                {
                    continue;
                }

                int result = PrefixCheckWord(prefix, word, needFlag, inCompound);
                if (result >= 0)
                {
                    return result;
                }
            }
        }

        return -1;
    }

    private int PrefixCheckWord(Affix prefix, ReadOnlySpan<char> word, ushort needFlag, bool inCompound)
    {
        int stemLength = word.Length - prefix.Append.Length;
        if (!((stemLength > 0 || (stemLength == 0 && _fullStrip))
            && stemLength + prefix.Strip.Length >= prefix.Conds.Length))
        {
            return -1;
        }

        Span<char> stem = stackalloc char[stemLength + prefix.Strip.Length];
        prefix.Strip.CopyTo(stem);
        word[prefix.Append.Length..].CopyTo(stem[prefix.Strip.Length..]);
        if (!PrefixCondition(prefix, stem))
        {
            return -1;
        }

        for (int entry = Find(stem); entry >= 0; entry = NextHomonym(entry, stem))
        {
            if (Has(entry, prefix.Flag) && !prefix.ContHas(_needAffix)
                && (needFlag == 0 || Has(entry, needFlag) || prefix.ContHas(needFlag)))
            {
                return entry;
            }
        }

        if (prefix.Cross)
        {
            int entry = SuffixCheck(stem, cross: true, prefix, 0, needFlag, inCompound);
            if (entry >= 0)
            {
                return entry;
            }
        }

        return -1;
    }

    private static bool PrefixCondition(Affix affix, ReadOnlySpan<char> stem)
    {
        if (affix.Conds.Length > stem.Length)
        {
            return false;
        }

        for (int i = 0; i < affix.Conds.Length; i++)
        {
            if (!affix.Conds[i].Matches(stem[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SuffixCondition(Affix affix, ReadOnlySpan<char> stem)
    {
        int count = affix.Conds.Length;
        if (count > stem.Length)
        {
            return false;
        }

        int off = stem.Length - count;
        for (int i = 0; i < count; i++)
        {
            if (!affix.Conds[i].Matches(stem[off + i]))
            {
                return false;
            }
        }

        return true;
    }

    private int SuffixCheck(ReadOnlySpan<char> word, bool cross, Affix? outerPrefix, ushort contClass, ushort needFlag,
        bool inCompound)
    {
        int max = Math.Min(_maxSuffixAppend, word.Length);
        for (int len = 0; len <= max; len++)
        {
            if (!_sfxLookup.TryGetValue(word[^len..], out int[]? rules))
            {
                continue;
            }

            foreach (int rule in rules)
            {
                Affix suffix = _suffixes[rule];
                if (contClass != 0 && !suffix.HasCont)
                {
                    continue;
                }

                if (!inCompound && suffix.ContHas(_onlyInCompound))
                {
                    continue;
                }

                if (!(contClass != 0
                    || !suffix.ContHas(_needAffix)
                    || (outerPrefix != null && !outerPrefix.ContHas(_needAffix))))
                {
                    continue;
                }

                int result = SuffixCheckWord(suffix, word, cross, outerPrefix, contClass, needFlag,
                    inCompound ? (ushort)0 : _onlyInCompound);
                if (result >= 0)
                {
                    return result;
                }
            }
        }

        return -1;
    }

    private int SuffixCheckWord(Affix suffix, ReadOnlySpan<char> word, bool cross, Affix? outerPrefix,
        ushort contClass, ushort needFlag, ushort badFlag)
    {
        if (cross && !suffix.Cross)
        {
            return -1;
        }

        int stemLength = word.Length - suffix.Append.Length;
        if (!((stemLength > 0 || (stemLength == 0 && _fullStrip))
            && stemLength + suffix.Strip.Length >= suffix.Conds.Length))
        {
            return -1;
        }

        Span<char> stem = stackalloc char[stemLength + suffix.Strip.Length];
        word[..stemLength].CopyTo(stem);
        suffix.Strip.CopyTo(stem[stemLength..]);
        if (!SuffixCondition(suffix, stem))
        {
            return -1;
        }

        for (int entry = Find(stem); entry >= 0; entry = NextHomonym(entry, stem))
        {
            if ((Has(entry, suffix.Flag) || (outerPrefix != null && outerPrefix.ContHas(suffix.Flag)))
                && (!cross
                    || (outerPrefix != null && Has(entry, outerPrefix.Flag))
                    || (outerPrefix != null && suffix.ContHas(outerPrefix.Flag)))
                && (contClass == 0 || suffix.ContHas(contClass))
                && (badFlag == 0 || !Has(entry, badFlag))
                && (needFlag == 0 || Has(entry, needFlag) || suffix.ContHas(needFlag)))
            {
                return entry;
            }
        }

        return -1;
    }

    private int SuffixCheckTwoSfx(ReadOnlySpan<char> word, bool cross, Affix? outerPrefix, ushort needFlag)
    {
        int max = Math.Min(_maxSuffixAppend, word.Length);
        for (int len = 0; len <= max; len++)
        {
            if (!_sfxLookup.TryGetValue(word[^len..], out int[]? rules))
            {
                continue;
            }

            foreach (int rule in rules)
            {
                Affix suffix = _suffixes[rule];
                if (!_contClasses.Contains(suffix.Flag))
                {
                    continue;
                }

                int result = SuffixCheckTwoSfxWord(suffix, word, cross, outerPrefix, needFlag);
                if (result >= 0)
                {
                    return result;
                }
            }
        }

        return -1;
    }

    private int SuffixCheckTwoSfxWord(Affix suffix, ReadOnlySpan<char> word, bool cross, Affix? outerPrefix,
        ushort needFlag)
    {
        if (cross && !suffix.Cross)
        {
            return -1;
        }

        int stemLength = word.Length - suffix.Append.Length;
        if (!(stemLength > 0 && stemLength + suffix.Strip.Length >= suffix.Conds.Length))
        {
            return -1;
        }

        Span<char> stem = stackalloc char[stemLength + suffix.Strip.Length];
        word[..stemLength].CopyTo(stem);
        suffix.Strip.CopyTo(stem[stemLength..]);
        if (!SuffixCondition(suffix, stem))
        {
            return -1;
        }

        if (outerPrefix != null)
        {
            return suffix.ContHas(outerPrefix.Flag)
                ? SuffixCheck(stem, false, null, suffix.Flag, needFlag, false)
                : SuffixCheck(stem, cross, outerPrefix, suffix.Flag, needFlag, false);
        }

        return SuffixCheck(stem, false, null, suffix.Flag, needFlag, false);
    }

    private int PrefixCheckTwoSfx(ReadOnlySpan<char> word, ushort needFlag)
    {
        int max = Math.Min(_maxPrefixAppend, word.Length);
        Span<char> stemBuffer = stackalloc char[word.Length + _maxStrip];
        for (int len = 0; len <= max; len++)
        {
            if (!_pfxLookup.TryGetValue(word[..len], out int[]? rules))
            {
                continue;
            }

            foreach (int rule in rules)
            {
                Affix prefix = _prefixes[rule];
                if (!prefix.Cross)
                {
                    continue;
                }

                int stemLength = word.Length - prefix.Append.Length;
                if (!((stemLength > 0 || (stemLength == 0 && _fullStrip))
                    && stemLength + prefix.Strip.Length >= prefix.Conds.Length))
                {
                    continue;
                }

                prefix.Strip.CopyTo(stemBuffer);
                word[prefix.Append.Length..].CopyTo(stemBuffer[prefix.Strip.Length..]);
                Span<char> stem = stemBuffer[..(stemLength + prefix.Strip.Length)];
                if (!PrefixCondition(prefix, stem))
                {
                    continue;
                }

                int result = SuffixCheckTwoSfx(stem, cross: true, prefix, needFlag);
                if (result >= 0)
                {
                    return result;
                }
            }
        }

        return -1;
    }

    // ---- compounds ----

    // The steps a word's compounds may take: each split tried, each rule matched against. Splits multiply with a
    // word's length where many of its pieces are words, and "a" compounding with "aa" and "aaa" made 28 letters
    // take a second and 100 never finish; past the budget the word is called misspelt.
    private const int CompoundSteps = 20_000;

    private int CompoundCheck(ReadOnlySpan<char> word, int depth)
    {
        int budget = CompoundSteps;
        if (_compoundRules.Count > 0)
        {
            Span<int> parts = stackalloc int[Math.Min(word.Length, 32) + 1];
            int result = RuleCompound(word, 0, parts, 0, ref budget);
            if (result >= 0)
            {
                return result;
            }
        }

        if (_compoundFlag == 0 && _compoundBegin == 0)
        {
            return -1;
        }

        return FlagCompound(word, 0, default, ref budget);
    }

    // COMPOUNDRULE: split into roots whose flags spell out one of the rules.
    private int RuleCompound(ReadOnlySpan<char> word, int at, Span<int> parts, int count, ref int budget)
    {
        if (count >= parts.Length)
        {
            return -1;
        }

        for (int end = at + _compoundMin; end <= word.Length; end++)
        {
            if (--budget < 0)
            {
                return -1;
            }

            ReadOnlySpan<char> piece = word[at..end];
            for (int entry = Find(piece); entry >= 0; entry = NextHomonym(entry, piece))
            {
                if (Has(entry, _forbidden) || !HasAnyRuleFlag(entry))
                {
                    continue;
                }

                parts[count] = entry;
                if (end == word.Length)
                {
                    if (count + 1 >= 2 && MatchesAnyRule(parts[..(count + 1)], ref budget))
                    {
                        return entry;
                    }
                }
                else
                {
                    int result = RuleCompound(word, end, parts, count + 1, ref budget);
                    if (result >= 0)
                    {
                        return result;
                    }
                }
            }
        }

        return -1;
    }

    private bool HasAnyRuleFlag(int entry)
    {
        foreach (ushort flag in StemFlags(entry))
        {
            if (_compoundRuleFlags.Contains(flag))
            {
                return true;
            }
        }

        return false;
    }

    private bool MatchesAnyRule(ReadOnlySpan<int> parts, ref int budget)
    {
        for (int rule = 0; rule < _compoundRules.Count; rule++)
        {
            if (MatchRule(_compoundRules[rule], _compoundRuleQuant[rule], 0, parts, ref budget))
            {
                return true;
            }
        }

        return false;
    }

    private bool MatchRule(ushort[][] elems, byte[] quant, int element, ReadOnlySpan<int> parts, ref int budget)
    {
        if (--budget < 0)
        {
            return false;
        }

        if (element == elems.Length)
        {
            return parts.IsEmpty;
        }

        bool Accepts(int entry)
        {
            foreach (ushort flag in elems[element])
            {
                if (Has(entry, flag))
                {
                    return true;
                }
            }

            return false;
        }

        switch (quant[element])
        {
            case 1: // zero or more
                if (MatchRule(elems, quant, element + 1, parts, ref budget))
                {
                    return true;
                }

                for (int i = 0; i < parts.Length && Accepts(parts[i]); i++)
                {
                    if (MatchRule(elems, quant, element + 1, parts[(i + 1)..], ref budget))
                    {
                        return true;
                    }
                }

                return false;
            case 2: // zero or one
                if (MatchRule(elems, quant, element + 1, parts, ref budget))
                {
                    return true;
                }

                return !parts.IsEmpty
                    && Accepts(parts[0])
                    && MatchRule(elems, quant, element + 1, parts[1..], ref budget);
            default:
                return !parts.IsEmpty
                    && Accepts(parts[0])
                    && MatchRule(elems, quant, element + 1, parts[1..], ref budget);
        }
    }

    // COMPOUNDFLAG / BEGIN / MIDDLE / END: a first part, then either a last part or another compound.
    private int FlagCompound(ReadOnlySpan<char> word, int wordNum, ReadOnlySpan<char> previous, ref int budget)
    {
        int min = _compoundMin;
        if (word.Length < min * 2 || wordNum >= _compoundWordMax)
        {
            return -1; // not wordNum + 2 > max + 1: unset, max is int.MaxValue
        }

        for (int i = min; i <= word.Length - min; i++)
        {
            if (--budget < 0)
            {
                return -1;
            }

            ReadOnlySpan<char> first = word[..i], rest = word[i..];
            if (_checkCompoundTriple && i >= 2 && word[i - 1] == word[i]
                && (word[i - 2] == word[i - 1] || (i + 1 < word.Length && word[i + 1] == word[i])))
            {
                continue;
            }

            if (_checkCompoundCase
                && (char.IsUpper(word[i]) || char.IsUpper(word[i - 1]))
                && word[i] != '-'
                && word[i - 1] != '-')
            {
                continue;
            }

            ushort beginFlag = wordNum == 0 ? _compoundBegin : _compoundMiddle;
            int firstPart = CompoundPart(first, _compoundFlag, beginFlag,
                wordNum == 0 ? PartKind.First : PartKind.Middle);
            if (firstPart < 0)
            {
                continue;
            }

            if (_checkCompoundDup && !previous.IsEmpty && previous.SequenceEqual(first))
            {
                continue;
            }

            if (wordNum + 2 <= _compoundWordMax)
            {
                int lastPart = CompoundPart(rest, _compoundFlag, _compoundEnd, PartKind.Last);
                if (lastPart >= 0 && !(_checkCompoundDup && first.SequenceEqual(rest)))
                {
                    return lastPart;
                }
            }

            int deeper = FlagCompound(rest, wordNum + 1, first, ref budget);
            if (deeper >= 0)
            {
                return deeper;
            }
        }

        return -1;
    }

    private enum PartKind : byte { First, Middle, Last }

    private int CompoundPart(ReadOnlySpan<char> piece, ushort any, ushort positional, PartKind kind)
    {
        for (int entry = Find(piece); entry >= 0; entry = NextHomonym(entry, piece))
        {
            if (Has(entry, _forbidden) || Has(entry, _needAffix))
            {
                continue;
            }

            if (Has(entry, any) || Has(entry, positional))
            {
                return entry;
            }
        }
        // an affixed part: a prefix on the first, a suffix on the last (the other way only with COMPOUNDPERMITFLAG)
        foreach (ushort need in (ReadOnlySpan<ushort>)[any, positional])
        {
            if (need == 0)
            {
                continue;
            }

            int result = -1;
            if (kind != PartKind.Last || _compoundPermit != 0)
            {
                result = PrefixCheck(piece, need, inCompound: true);
            }

            if (result < 0 && (kind == PartKind.Last || _compoundPermit != 0))
            {
                result = SuffixCheck(piece, false, null, 0, need, inCompound: true);
            }

            if (result >= 0 && !Has(result, _forbidden))
            {
                return result;
            }
        }

        return -1;
    }
}
