using System.Text;

namespace GpuCs.Text;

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
    private char[] _chars = new char[1 << 16];
    private int _charCount;
    private Stem[] _stems = new Stem[1 << 12];
    private int _stemCount;
    private int[] _buckets = [];
    private ushort[] _flagPool = new ushort[1 << 14];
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
        public bool ContHas(ushort f) => f != 0 && Array.IndexOf(Cont, f) >= 0;
    }

    private readonly struct Cond(string? set, bool negate, char literal)
    {
        public readonly string? Set = set; // null: a literal (or '.' for any)
        public readonly bool Negate = negate;
        public readonly char Literal = literal;
        public bool Matches(char c) => Set == null ? Literal == '.' || Literal == c : Set.Contains(c) != Negate;
    }

    private enum FlagMode : byte { Char, Long, Num, Utf8 }
    private FlagMode _flagMode;
    private readonly List<ushort[]> _aliases = [];

    private ushort _forbidden = ForbiddenDefault, _needAffix, _keepCase, _noSuggest, _onlyInCompound;
    private ushort _compoundFlag, _compoundBegin, _compoundMiddle, _compoundEnd, _compoundPermit;
    private int _compoundMin = 3, _compoundWordMax = int.MaxValue;
    private bool _checkCompoundDup, _checkCompoundCase, _checkCompoundTriple, _fullStrip;
    private readonly List<ushort[][]> _compoundRules = []; // each element: the flags it accepts; a null entry follows a starred one
    private readonly List<byte[]> _compoundRuleQuant = []; // 0 once, 1 '*', 2 '?'
    private readonly HashSet<ushort> _compoundRuleFlags = [];
    private bool HasCompound => _compoundFlag != 0 || _compoundBegin != 0 || _compoundRules.Count > 0;

    private readonly List<(string From, string To)> _iconv = [];
    private readonly List<string> _breaks = ["-", "^-", "-$"];
    private readonly List<Rep> _reps = [];
    private readonly List<string> _maps = [];
    private string _key = "qwertyuiop|asdfghjkl|zxcvbnm";
    private string _try = "";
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
        var d = new HunspellDictionary();
        byte[] affBytes = ReadAll(aff);
        string set = FindSet(affBytes);
        d.Encoding = set;
        Func<byte[], string> decode = Decoder(set);
        d.ReadAff(decode(affBytes));
        d.ReadDic(decode(ReadAll(dic)));
        return d;
    }

    private static byte[] ReadAll(Stream s)
    {
        if (s is MemoryStream m && m.TryGetBuffer(out ArraySegment<byte> seg)) return seg.ToArray();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static string FindSet(byte[] aff)
    {
        int i = 0;
        while (i < aff.Length)
        {
            int end = Array.IndexOf(aff, (byte)'\n', i);
            if (end < 0) end = aff.Length;
            int a = i;
            if (end - a >= 3 && aff[a] == 0xEF && aff[a + 1] == 0xBB && aff[a + 2] == 0xBF) a += 3;
            if (end - a > 4 && aff[a] == 'S' && aff[a + 1] == 'E' && aff[a + 2] == 'T' && (aff[a + 3] == ' ' || aff[a + 3] == '\t'))
                return System.Text.Encoding.ASCII.GetString(aff, a + 4, end - a - 4).Trim();
            i = end + 1;
        }
        return "ISO8859-1";
    }

    private static Func<byte[], string> Decoder(string set)
    {
        string name = set.ToUpperInvariant().Replace("ISO-8859", "ISO8859").Replace("ISO_8859", "ISO8859");
        if (name is "UTF-8" or "UTF8") return b => System.Text.Encoding.UTF8.GetString(b).TrimStart('﻿');
        string? upper = name == "ISO8859-1" ? null : HunspellCodePages.UpperHalf(name);
        if (upper == null) return b => System.Text.Encoding.Latin1.GetString(b);
        return b =>
        {
            var chars = new char[b.Length];
            for (int i = 0; i < b.Length; i++) chars[i] = b[i] < 0x80 ? (char)b[i] : upper[b[i] - 0x80];
            return new string(chars);
        };
    }

    // ---- .aff ----

    private void ReadAff(string text)
    {
        var lines = text.Split('\n');
        for (int li = 0; li < lines.Length; li++)
        {
            string line = lines[li].TrimEnd('\r');
            if (line.Length == 0 || line[0] == '#') continue;
            string[] f = Fields(line);
            if (f.Length == 0) continue;
            string arg = f.Length > 1 ? f[1] : "";
            switch (f[0])
            {
                case "FLAG":
                    _flagMode = arg switch { "long" => FlagMode.Long, "num" => FlagMode.Num, "UTF-8" => FlagMode.Utf8, _ => FlagMode.Char };
                    break;
                case "AF":
                    if (_aliasesExpected < 0 && int.TryParse(arg, out int n)) { _aliasesExpected = n; break; }
                    _aliases.Add(Sorted(ParseFlags(arg)));
                    break;
                case "TRY": _try = arg; break;
                case "KEY": _key = arg; break;
                case "WORDCHARS": WordChars = arg; break;
                case "NOSUGGEST": _noSuggest = OneFlag(arg); break;
                case "FORBIDDENWORD": _forbidden = OneFlag(arg); break;
                case "NEEDAFFIX" or "PSEUDOROOT": _needAffix = OneFlag(arg); break;
                case "KEEPCASE": _keepCase = OneFlag(arg); break;
                case "ONLYINCOMPOUND": _onlyInCompound = OneFlag(arg); break;
                case "COMPOUNDFLAG": _compoundFlag = OneFlag(arg); break;
                case "COMPOUNDBEGIN": _compoundBegin = OneFlag(arg); break;
                case "COMPOUNDMIDDLE": _compoundMiddle = OneFlag(arg); break;
                case "COMPOUNDEND" or "COMPOUNDLAST": _compoundEnd = OneFlag(arg); break;
                case "COMPOUNDPERMITFLAG": _compoundPermit = OneFlag(arg); break;
                case "COMPOUNDMIN": if (int.TryParse(arg, out int cm)) _compoundMin = Math.Max(1, cm); break;
                case "COMPOUNDWORDMAX": if (int.TryParse(arg, out int wm)) _compoundWordMax = wm; break;
                case "CHECKCOMPOUNDDUP": _checkCompoundDup = true; break;
                case "CHECKCOMPOUNDCASE": _checkCompoundCase = true; break;
                case "CHECKCOMPOUNDTRIPLE": _checkCompoundTriple = true; break;
                case "FULLSTRIP": _fullStrip = true; break;
                case "MAXNGRAMSUGS": if (int.TryParse(arg, out int mx)) _maxNgramSuggestions = mx; break;
                case "NOSPLITSUGS": _noSplitSuggestions = true; break;
                case "COMPOUNDRULE":
                    if (f.Length > 1 && int.TryParse(arg, out _) && !_compoundRuleCountSeen) { _compoundRuleCountSeen = true; break; }
                    ParseCompoundRule(arg);
                    break;
                case "ICONV":
                    if (f.Length > 2) _iconv.Add((f[1], f[2].Replace('_', ' ')));
                    break;
                case "BREAK":
                    if (!_breakSeen) { _breakSeen = true; _breaks.Clear(); if (int.TryParse(arg, out _)) break; }
                    _breaks.Add(arg);
                    break;
                case "REP":
                    if (f.Length > 2)
                    {
                        string pat = f[1], rep = f[2].Replace('_', ' ');
                        bool start = pat.StartsWith('^'), end = pat.EndsWith('$') && pat.Length > 1;
                        if (start) pat = pat[1..];
                        if (end) pat = pat[..^1];
                        if (pat.Length > 0) _reps.Add(new Rep(pat.Replace('_', ' '), rep, start, end));
                    }
                    break;
                case "MAP":
                    if (f.Length > 1 && !int.TryParse(arg, out _)) _maps.Add(arg);
                    break;
                case "PFX" or "SFX":
                    li = ReadAffixGroup(lines, li, f, f[0] == "PFX");
                    break;
            }
        }
        // a few dictionaries list ICONV pairs longest-first; match longest first regardless
        _iconv.Sort((a, b) => b.From.Length.CompareTo(a.From.Length));
        _pfxLookup = _prefixByAppend.GetAlternateLookup<ReadOnlySpan<char>>();
        _sfxLookup = _suffixByAppend.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    private int _aliasesExpected = -1;
    private bool _compoundRuleCountSeen, _breakSeen;

    private static string[] Fields(string line) => line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

    private int ReadAffixGroup(string[] lines, int li, string[] head, bool prefix)
    {
        if (head.Length < 4 || !int.TryParse(head[3], out int count)) return li;
        ushort flag = OneFlag(head[1]);
        bool cross = head[2] == "Y";
        var byAppend = prefix ? _prefixByAppend : _suffixByAppend;
        List<Affix> list = prefix ? _prefixes : _suffixes;
        var pending = new Dictionary<string, List<int>>();
        int read = 0;
        while (read < count && li + 1 < lines.Length)
        {
            string line = lines[++li].TrimEnd('\r');
            if (line.Length == 0 || line[0] == '#') continue;
            string[] f = Fields(line);
            read++;
            if (f.Length < 4 || f[0] != head[0]) continue;
            var a = new Affix { Flag = flag, Cross = cross, Prefix = prefix };
            a.Strip = f[2] == "0" ? "" : f[2];
            string add = f[3];
            int slash = add.IndexOf('/');
            if (slash >= 0)
            {
                a.Cont = Sorted(FlagsOrAlias(add[(slash + 1)..]));
                add = add[..slash];
                foreach (ushort c in a.Cont) _contClasses.Add(c);
            }
            a.Append = add == "0" ? "" : add;
            // A rule taking or adding more than a word can hold never applies, and its length sizes buffers on
            // the stack: one of 100,000 characters overflowed it.
            if (a.Strip.Length > MaxWordLength || a.Append.Length > MaxWordLength) continue;
            a.Conds = ParseCondition(f.Length > 4 ? f[4] : ".");
            if (a.Conds.Length == 1 && a.Conds[0].Set == null && a.Conds[0].Literal == '.') a.Conds = [];
            list.Add(a);
            _maxStrip = Math.Max(_maxStrip, a.Strip.Length);
            if (prefix) _maxPrefixAppend = Math.Max(_maxPrefixAppend, a.Append.Length);
            else _maxSuffixAppend = Math.Max(_maxSuffixAppend, a.Append.Length);
            if (!pending.TryGetValue(a.Append, out var idx)) pending[a.Append] = idx = [];
            idx.Add(list.Count - 1);
        }
        foreach (var (key, idx) in pending)
        {
            if (byAppend.TryGetValue(key, out int[]? old)) byAppend[key] = [.. old, .. idx];
            else byAppend[key] = [.. idx];
        }
        return li;
    }

    private static Cond[] ParseCondition(string s)
    {
        var conds = new List<Cond>();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '[')
            {
                int end = s.IndexOf(']', i + 1);
                if (end < 0) end = s.Length;
                bool neg = i + 1 < s.Length && s[i + 1] == '^';
                string set = s[(i + (neg ? 2 : 1))..end];
                conds.Add(new Cond(set, neg, '\0'));
                i = end;
            }
            else conds.Add(new Cond(null, false, s[i]));
        }
        return [.. conds];
    }

    private void ParseCompoundRule(string rule)
    {
        var elems = new List<ushort[]>();
        var quants = new List<byte>();
        int i = 0;
        while (i < rule.Length)
        {
            char c = rule[i];
            if (c == '*' || c == '?') { if (quants.Count > 0) quants[^1] = c == '*' ? (byte)1 : (byte)2; i++; continue; }
            ushort[] accepts;
            if (c == '(')
            {
                int end = rule.IndexOf(')', i);
                if (end < 0) end = rule.Length;
                accepts = ParseFlags(rule[(i + 1)..end]);
                i = end + 1;
            }
            else if (_flagMode == FlagMode.Long && i + 1 < rule.Length) { accepts = [(ushort)((rule[i] << 8) | rule[i + 1])]; i += 2; }
            else if (_flagMode == FlagMode.Num) { accepts = [OneFlag(rule[i..])]; i = rule.Length; }
            else { accepts = [rule[i]]; i++; }
            elems.Add(accepts);
            quants.Add(0);
            foreach (ushort a in accepts) _compoundRuleFlags.Add(a);
        }
        _compoundRules.Add([.. elems]);
        _compoundRuleQuant.Add([.. quants]);
    }

    private ushort OneFlag(string s)
    {
        ushort[] f = ParseFlags(s);
        return f.Length > 0 ? f[0] : (ushort)0;
    }

    private ushort[] FlagsOrAlias(string s)
    {
        if (_aliases.Count > 0 && int.TryParse(s, out int ai))
            return ai >= 1 && ai <= _aliases.Count ? _aliases[ai - 1] : [];
        return ParseFlags(s);
    }

    private ushort[] ParseFlags(string s)
    {
        switch (_flagMode)
        {
            case FlagMode.Long:
            {
                var r = new ushort[s.Length / 2];
                for (int i = 0; i < r.Length; i++) r[i] = (ushort)((s[2 * i] << 8) | s[2 * i + 1]);
                return r;
            }
            case FlagMode.Num:
            {
                var parts = s.Split(',', StringSplitOptions.RemoveEmptyEntries);
                var r = new List<ushort>(parts.Length);
                foreach (string p in parts) if (ushort.TryParse(p.Trim(), out ushort v)) r.Add(v);
                return [.. r];
            }
            default:
            {
                var r = new ushort[s.Length];
                for (int i = 0; i < s.Length; i++) r[i] = s[i];
                return r;
            }
        }
    }

    private static ushort[] Sorted(ushort[] f)
    {
        Array.Sort(f);
        return f;
    }

    // ---- .dic ----

    private void ReadDic(string text)
    {
        int pos = 0, lineNo = 0;
        int count = 0;
        while (pos < text.Length)
        {
            int end = text.IndexOf('\n', pos);
            if (end < 0) end = text.Length;
            ReadOnlySpan<char> line = text.AsSpan(pos, end - pos).TrimEnd('\r');
            pos = end + 1;
            if (lineNo++ == 0)
            {
                int.TryParse(line.Trim(), out count);
                // The count is the file's word, sizing the table: each entry takes two characters at least, and
                // 800,000,000 doubled past int.MaxValue, where finding its power of two never ended.
                count = Math.Clamp(count, 0, text.Length / 2);
                _buckets = new int[NextPow2(Math.Max(1024, count * 2))];
                Array.Fill(_buckets, -1);
                _tails = new int[_buckets.Length];
                continue;
            }
            if (line.IsEmpty || line[0] == '\t' || line[0] == '#' && line.Length > 1 && line[1] == ' ') continue;
            // The morphological fields start at a tab, or at a space before a "xx:" field.
            int cut = line.IndexOf('\t');
            if (cut < 0)
            {
                for (int i = 1; i + 3 < line.Length; i++)
                    if (line[i] == ' ' && line[i + 3] == ':' && line[i + 1] != ' ' && line[i + 2] != ' ') { cut = i; break; }
            }
            if (cut >= 0) line = line[..cut].TrimEnd(' ');
            // word/flags, with "\/" for a slash in the word
            int slash = -1;
            for (int i = 1; i < line.Length; i++) if (line[i] == '/' && line[i - 1] != '\\') { slash = i; break; }
            ReadOnlySpan<char> word = slash >= 0 ? line[..slash] : line;
            ushort[] flags = slash >= 0 ? Sorted(FlagsOrAlias(line[(slash + 1)..].Trim().ToString())) : [];
            string w = word.Contains("\\/", StringComparison.Ordinal) ? word.ToString().Replace("\\/", "/") : word.ToString();
            if (_iconv.Count > 0 && w.Length > 0) w = ApplyIconv(w);
            if (w.Length == 0 || w.Length > MaxWordLength) continue;
            AddStem(w, flags);
            AddHiddenCapitalised(w, flags);
        }
        _tails = [];
    }

    private string ApplyIconv(string w)
    {
        Span<char> buf = stackalloc char[MaxWordLength * 2];
        int n = Convert(w, buf);
        return n < 0 ? w : new string(buf[..n]);
    }

    private int[] _tails = [];

    private static int NextPow2(int v)
    {
        int p = 1;
        while (p < v) p <<= 1;
        return p;
    }

    // As libhunspell: a hidden capitalised form is dropped if the word is already there, and a real word
    // takes over a hidden form of the same spelling (so "CD/SM" and "Cd" make no "Cds").
    private void AddStem(string word, ushort[] flags, bool hidden = false)
    {
        for (int h = _buckets.Length == 0 ? -1 : Find(word); h >= 0; h = NextHomonym(h, word))
        {
            if (hidden) return;
            if (Has(h, OnlyUpcase))
            {
                if (_flagCount + flags.Length > _flagPool.Length) Array.Resize(ref _flagPool, Math.Max(_flagPool.Length * 2, _flagCount + flags.Length));
                flags.CopyTo(_flagPool.AsSpan(_flagCount));
                _stems[h].Flags = _flagCount;
                _stems[h].FlagCount = (ushort)flags.Length;
                _flagCount += flags.Length;
                return;
            }
        }
        if (_charCount + word.Length > _chars.Length) Array.Resize(ref _chars, Math.Max(_chars.Length * 2, _charCount + word.Length));
        word.CopyTo(_chars.AsSpan(_charCount));
        if (_flagCount + flags.Length > _flagPool.Length) Array.Resize(ref _flagPool, Math.Max(_flagPool.Length * 2, _flagCount + flags.Length));
        flags.CopyTo(_flagPool.AsSpan(_flagCount));
        if (_stemCount == _stems.Length) Array.Resize(ref _stems, _stems.Length * 2);
        if (_stemCount * 2 > _buckets.Length) Rehash();
        int b = (int)(Hash(word) & (uint)(_buckets.Length - 1));
        _stems[_stemCount] = new Stem { Start = _charCount, Length = (ushort)word.Length, Flags = _flagCount, FlagCount = (ushort)flags.Length, Next = -1 };
        // homonyms keep the file's order: append at the chain's end
        if (_buckets[b] < 0) _buckets[b] = _stemCount;
        else _stems[_tails[b]].Next = _stemCount;
        _tails[b] = _stemCount;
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
            int b = (int)(Hash(StemText(i)) & (uint)(_buckets.Length - 1));
            if (_buckets[b] < 0) _buckets[b] = i;
            else _stems[_tails[b]].Next = i;
            _tails[b] = i;
        }
    }

    // Mixed case words (OpenOffice, McDonald) and capitals with affixes (CIA/M) also match in capitals:
    // a hidden Title Case form that only an all-capitals word may use, as libhunspell adds.
    private void AddHiddenCapitalised(string w, ushort[] flags)
    {
        CapType ct = CapTypeOf(w);
        if (!(ct is CapType.Huh or CapType.HuhInit || (ct == CapType.All && flags.Length > 0))) return;
        if (Array.IndexOf(flags, _forbidden) >= 0) return;
        var f2 = new ushort[flags.Length + 1];
        flags.CopyTo(f2, 0);
        f2[^1] = OnlyUpcase;
        Array.Sort(f2);
        var chars = w.ToLowerInvariant().ToCharArray();
        chars[0] = char.ToUpperInvariant(chars[0]);
        AddStem(new string(chars), f2, hidden: true);
    }

    private static uint Hash(ReadOnlySpan<char> s)
    {
        uint h = 2166136261;
        foreach (char c in s) h = (h ^ c) * 16777619;
        return h;
    }

    private ReadOnlySpan<char> StemText(int i) => _chars.AsSpan(_stems[i].Start, _stems[i].Length);
    private ReadOnlySpan<ushort> StemFlags(int i) => _flagPool.AsSpan(_stems[i].Flags, _stems[i].FlagCount);

    private bool Has(int stem, ushort flag) => flag != 0 && _stems[stem].FlagCount > 0 && StemFlags(stem).BinarySearch(flag) >= 0;

    private int Find(ReadOnlySpan<char> word)
    {
        if (_buckets.Length == 0) return -1;
        for (int i = _buckets[(int)(Hash(word) & (uint)(_buckets.Length - 1))]; i >= 0; i = _stems[i].Next)
            if (_stems[i].Length == word.Length && StemText(i).SequenceEqual(word)) return i;
        return -1;
    }

    private int NextHomonym(int i, ReadOnlySpan<char> word)
    {
        for (i = _stems[i].Next; i >= 0; i = _stems[i].Next)
            if (_stems[i].Length == word.Length && StemText(i).SequenceEqual(word)) return i;
        return -1;
    }

    /// <summary>True if the word is a stem in the <c>.dic</c> file (no affixes, any flags).</summary>
    public bool ContainsStem(ReadOnlySpan<char> word) => Find(word) >= 0;

    // ---- capitalisation ----

    private enum CapType : byte { No, Init, All, Huh, HuhInit }

    private static CapType CapTypeOf(ReadOnlySpan<char> w)
    {
        int upper = 0, letters = 0;
        foreach (char c in w)
        {
            if (char.IsUpper(c)) upper++;
            if (char.ToLowerInvariant(c) != char.ToUpperInvariant(c)) letters++;
        }
        if (upper == 0) return CapType.No;
        bool first = char.IsUpper(w[0]);
        if (first && upper == 1) return CapType.Init;
        if (upper == letters) return CapType.All;
        return first ? CapType.HuhInit : CapType.Huh;
    }

    private static void ToLower(ReadOnlySpan<char> src, Span<char> dst)
    {
        for (int i = 0; i < src.Length; i++) dst[i] = char.ToLowerInvariant(src[i]);
    }

    private static void ToTitle(ReadOnlySpan<char> src, Span<char> dst)
    {
        ToLower(src, dst);
        if (dst.Length > 0) dst[0] = char.ToUpperInvariant(dst[0]);
    }

    // ICONV, longest match first. Returns the new length, or -1 if nothing changed.
    private int Convert(ReadOnlySpan<char> w, Span<char> dst)
    {
        if (_iconv.Count == 0) return -1;
        bool changed = false;
        int n = 0;
        for (int i = 0; i < w.Length;)
        {
            bool hit = false;
            foreach (var (from, to) in _iconv)
            {
                if (from.Length > 0 && w[i..].StartsWith(from, StringComparison.Ordinal) && n + to.Length <= dst.Length)
                {
                    to.CopyTo(dst[n..]);
                    n += to.Length;
                    i += from.Length;
                    hit = changed = true;
                    break;
                }
            }
            if (hit) continue;
            if (n >= dst.Length) return -1;
            dst[n++] = w[i++];
        }
        return changed ? n : -1;
    }

    // ---- checking ----

    /// <summary>True if <paramref name="word"/> is spelled right. Allocates nothing.</summary>
    public bool Check(ReadOnlySpan<char> word) => Spell(word, 0);

    private bool Spell(ReadOnlySpan<char> input, int depth)
    {
        if (input.IsEmpty || input.Length > MaxWordLength) return false;
        Span<char> conv = stackalloc char[MaxWordLength * 2];
        int cn = Convert(input, conv);
        ReadOnlySpan<char> word = cn >= 0 ? conv[..cn] : input;
        word = word.Trim(' ');
        int abbv = 0;
        while (word.Length > 0 && word[^1] == '.') { word = word[..^1]; abbv++; }
        if (word.IsEmpty) return false;
        if (IsNumber(word)) return true;

        bool forbidden = false;
        int rv = -1;
        CapType ct = CapTypeOf(word);
        Span<char> buf = stackalloc char[word.Length + 1];
        Span<char> buf2 = stackalloc char[word.Length + 1];
        switch (ct)
        {
            case CapType.No:
            case CapType.Huh:
            case CapType.HuhInit:
                rv = CheckWord(word, ref forbidden, initCap: false);
                if (rv < 0 && abbv > 0 && !forbidden) rv = CheckWord(WithDot(word, buf), ref forbidden, false);
                break;
            case CapType.All:
                rv = CheckWord(word, ref forbidden, false);
                if (rv >= 0) break;
                if (abbv > 0 && !forbidden) { rv = CheckWord(WithDot(word, buf), ref forbidden, false); if (rv >= 0) break; }
                goto case CapType.Init;
            case CapType.Init:
            {
                Span<char> lower = buf2[..word.Length];
                ToLower(word, lower);
                Span<char> title = buf[..word.Length];
                ToTitle(word, title);
                bool f = false;
                rv = CheckWord(title, ref f, initCap: ct == CapType.Init);
                if (f) { forbidden = true; rv = -1; break; }
                if (rv >= 0 && Has(rv, _keepCase) && ct == CapType.All) rv = -1;
                if (rv >= 0) break;
                rv = CheckWord(lower, ref forbidden, false);
                if (rv < 0 && abbv > 0 && !forbidden)
                {
                    Span<char> ld = stackalloc char[word.Length + 1];
                    rv = CheckWord(WithDot(lower, ld), ref forbidden, false);
                    if (rv < 0)
                    {
                        rv = CheckWord(WithDot(title, ld), ref forbidden, ct == CapType.Init);
                        if (rv >= 0 && Has(rv, _keepCase) && ct == CapType.All) rv = -1;
                        break;
                    }
                }
                if (rv >= 0 && Has(rv, _keepCase)) rv = -1;
                break;
            }
        }
        if (rv >= 0) return true;
        if (forbidden || depth > 8) return false;
        return CheckBreaks(word, depth);
    }

    private static Span<char> WithDot(ReadOnlySpan<char> w, Span<char> buf)
    {
        w.CopyTo(buf);
        buf[w.Length] = '.';
        return buf[..(w.Length + 1)];
    }

    // Digits with single separators between them (1,000.50, 2023-11-15) are always right.
    private static bool IsNumber(ReadOnlySpan<char> w)
    {
        bool sep = false;
        for (int i = 0; i < w.Length; i++)
        {
            char c = w[i];
            if (c >= '0' && c <= '9') sep = false;
            else if (c is ',' or '.' or '-')
            {
                if (sep || i == 0) return false;
                sep = true;
            }
            else return false;
        }
        return !sep;
    }

    private bool CheckBreaks(ReadOnlySpan<char> w, int depth)
    {
        if (_breaks.Count == 0) return false;
        int nbr = 0;
        foreach (string b in _breaks)
        {
            ReadOnlySpan<char> p = b.AsSpan().Trim("^$");
            if (p.Length == 0) continue;
            for (int at = w.IndexOf(p, StringComparison.Ordinal); at >= 0; at = NextIndex(w, p, at)) nbr++;
        }
        if (nbr >= 10) return false;
        foreach (string b in _breaks)
        {
            if (b.Length > 1 && b[0] == '^')
            {
                ReadOnlySpan<char> p = b.AsSpan(1);
                if (w.StartsWith(p, StringComparison.Ordinal) && w.Length > p.Length && Spell(w[p.Length..], depth + 1)) return true;
            }
            if (b.Length > 1 && b[^1] == '$')
            {
                ReadOnlySpan<char> p = b.AsSpan(0, b.Length - 1);
                if (w.EndsWith(p, StringComparison.Ordinal) && w.Length > p.Length && Spell(w[..^p.Length], depth + 1)) return true;
            }
        }
        foreach (string b in _breaks)
        {
            if (b.Length == 0 || b[0] == '^' || b[^1] == '$') continue;
            int found = w.IndexOf(b, StringComparison.Ordinal);
            if (found > 0 && found < w.Length - b.Length)
            {
                if (!Spell(w[(found + b.Length)..], depth + 1)) continue;
                if (Spell(w[..found], depth + 1)) return true;
                int last = w.LastIndexOf(b, StringComparison.Ordinal);
                if (last > found && last < w.Length - b.Length)
                {
                    if (!Spell(w[(last + b.Length)..], depth + 1)) continue;
                    if (Spell(w[..last], depth + 1)) return true;
                }
            }
        }
        return false;
    }

    private static int NextIndex(ReadOnlySpan<char> w, ReadOnlySpan<char> p, int at)
    {
        int next = w[(at + 1)..].IndexOf(p, StringComparison.Ordinal);
        return next < 0 ? -1 : at + 1 + next;
    }

    // A word as written, with its affixes, or as a compound. Returns the root's stem, or -1.
    private int CheckWord(ReadOnlySpan<char> word, ref bool forbidden, bool initCap)
    {
        int he = Find(word);
        if (he >= 0)
        {
            if (Has(he, _forbidden)) { forbidden = true; return -1; }
            while (he >= 0 && _stems[he].FlagCount > 0
                   && (Has(he, _needAffix) || Has(he, _onlyInCompound) || (initCap && Has(he, OnlyUpcase))))
                he = NextHomonym(he, word);
        }
        if (he < 0)
        {
            he = AffixCheck(word, 0, inCompound: false);
            if (he >= 0 && (Has(he, _onlyInCompound) || (initCap && Has(he, OnlyUpcase)))) he = -1;
            if (he >= 0)
            {
                if (Has(he, _forbidden)) { forbidden = true; return -1; }
            }
            else if (HasCompound)
            {
                he = CompoundCheck(word, 0);
            }
        }
        return he;
    }

    private int AffixCheck(ReadOnlySpan<char> word, ushort needFlag, bool inCompound)
    {
        int rv = PrefixCheck(word, needFlag, inCompound);
        if (rv >= 0) return rv;
        rv = SuffixCheck(word, cross: false, null, 0, needFlag, inCompound);
        if (rv >= 0 || !HaveContClass) return rv;
        rv = SuffixCheckTwoSfx(word, cross: false, null, needFlag);
        if (rv >= 0) return rv;
        return PrefixCheckTwoSfx(word, needFlag);
    }

    private int PrefixCheck(ReadOnlySpan<char> word, ushort needFlag, bool inCompound)
    {
        int max = Math.Min(_maxPrefixAppend, word.Length);
        for (int len = 0; len <= max; len++)
        {
            if (!_pfxLookup.TryGetValue(word[..len], out int[]? rules)) continue;
            foreach (int ri in rules)
            {
                Affix pe = _prefixes[ri];
                if (!inCompound && pe.ContHas(_onlyInCompound)) continue;
                int rv = PrefixCheckWord(pe, word, needFlag, inCompound);
                if (rv >= 0) return rv;
            }
        }
        return -1;
    }

    private int PrefixCheckWord(Affix pe, ReadOnlySpan<char> word, ushort needFlag, bool inCompound)
    {
        int tmpl = word.Length - pe.Append.Length;
        if (!((tmpl > 0 || (tmpl == 0 && _fullStrip)) && tmpl + pe.Strip.Length >= pe.Conds.Length)) return -1;
        Span<char> tmp = stackalloc char[tmpl + pe.Strip.Length];
        pe.Strip.CopyTo(tmp);
        word[pe.Append.Length..].CopyTo(tmp[pe.Strip.Length..]);
        if (!PrefixCondition(pe, tmp)) return -1;
        for (int he = Find(tmp); he >= 0; he = NextHomonym(he, tmp))
        {
            if (Has(he, pe.Flag) && !pe.ContHas(_needAffix)
                && (needFlag == 0 || Has(he, needFlag) || pe.ContHas(needFlag)))
                return he;
        }
        if (pe.Cross)
        {
            int he = SuffixCheck(tmp, cross: true, pe, 0, needFlag, inCompound);
            if (he >= 0) return he;
        }
        return -1;
    }

    private static bool PrefixCondition(Affix a, ReadOnlySpan<char> stem)
    {
        if (a.Conds.Length > stem.Length) return false;
        for (int i = 0; i < a.Conds.Length; i++) if (!a.Conds[i].Matches(stem[i])) return false;
        return true;
    }

    private static bool SuffixCondition(Affix a, ReadOnlySpan<char> stem)
    {
        int n = a.Conds.Length;
        if (n > stem.Length) return false;
        int off = stem.Length - n;
        for (int i = 0; i < n; i++) if (!a.Conds[i].Matches(stem[off + i])) return false;
        return true;
    }

    private int SuffixCheck(ReadOnlySpan<char> word, bool cross, Affix? ppfx, ushort cclass, ushort needFlag, bool inCompound)
    {
        int max = Math.Min(_maxSuffixAppend, word.Length);
        for (int len = 0; len <= max; len++)
        {
            if (!_sfxLookup.TryGetValue(word[^len..], out int[]? rules)) continue;
            foreach (int ri in rules)
            {
                Affix se = _suffixes[ri];
                if (cclass != 0 && !se.HasCont) continue;
                if (!inCompound && se.ContHas(_onlyInCompound)) continue;
                if (!(cclass != 0 || !se.ContHas(_needAffix) || (ppfx != null && !ppfx.ContHas(_needAffix)))) continue;
                int rv = SuffixCheckWord(se, word, cross, ppfx, cclass, needFlag, inCompound ? (ushort)0 : _onlyInCompound);
                if (rv >= 0) return rv;
            }
        }
        return -1;
    }

    private int SuffixCheckWord(Affix se, ReadOnlySpan<char> word, bool cross, Affix? ep, ushort cclass, ushort needFlag, ushort badFlag)
    {
        if (cross && !se.Cross) return -1;
        int tmpl = word.Length - se.Append.Length;
        if (!((tmpl > 0 || (tmpl == 0 && _fullStrip)) && tmpl + se.Strip.Length >= se.Conds.Length)) return -1;
        Span<char> tmp = stackalloc char[tmpl + se.Strip.Length];
        word[..tmpl].CopyTo(tmp);
        se.Strip.CopyTo(tmp[tmpl..]);
        if (!SuffixCondition(se, tmp)) return -1;
        for (int he = Find(tmp); he >= 0; he = NextHomonym(he, tmp))
        {
            if ((Has(he, se.Flag) || (ep != null && ep.ContHas(se.Flag)))
                && (!cross || (ep != null && Has(he, ep.Flag)) || (ep != null && se.ContHas(ep.Flag)))
                && (cclass == 0 || se.ContHas(cclass))
                && (badFlag == 0 || !Has(he, badFlag))
                && (needFlag == 0 || Has(he, needFlag) || se.ContHas(needFlag)))
                return he;
        }
        return -1;
    }

    private int SuffixCheckTwoSfx(ReadOnlySpan<char> word, bool cross, Affix? ppfx, ushort needFlag)
    {
        int max = Math.Min(_maxSuffixAppend, word.Length);
        for (int len = 0; len <= max; len++)
        {
            if (!_sfxLookup.TryGetValue(word[^len..], out int[]? rules)) continue;
            foreach (int ri in rules)
            {
                Affix se = _suffixes[ri];
                if (!_contClasses.Contains(se.Flag)) continue;
                int rv = SuffixCheckTwoSfxWord(se, word, cross, ppfx, needFlag);
                if (rv >= 0) return rv;
            }
        }
        return -1;
    }

    private int SuffixCheckTwoSfxWord(Affix se, ReadOnlySpan<char> word, bool cross, Affix? ppfx, ushort needFlag)
    {
        if (cross && !se.Cross) return -1;
        int tmpl = word.Length - se.Append.Length;
        if (!(tmpl > 0 && tmpl + se.Strip.Length >= se.Conds.Length)) return -1;
        Span<char> tmp = stackalloc char[tmpl + se.Strip.Length];
        word[..tmpl].CopyTo(tmp);
        se.Strip.CopyTo(tmp[tmpl..]);
        if (!SuffixCondition(se, tmp)) return -1;
        if (ppfx != null)
            return se.ContHas(ppfx.Flag)
                ? SuffixCheck(tmp, false, null, se.Flag, needFlag, false)
                : SuffixCheck(tmp, cross, ppfx, se.Flag, needFlag, false);
        return SuffixCheck(tmp, false, null, se.Flag, needFlag, false);
    }

    private int PrefixCheckTwoSfx(ReadOnlySpan<char> word, ushort needFlag)
    {
        int max = Math.Min(_maxPrefixAppend, word.Length);
        Span<char> tmp = stackalloc char[word.Length + _maxStrip];
        for (int len = 0; len <= max; len++)
        {
            if (!_pfxLookup.TryGetValue(word[..len], out int[]? rules)) continue;
            foreach (int ri in rules)
            {
                Affix pe = _prefixes[ri];
                if (!pe.Cross) continue;
                int tmpl = word.Length - pe.Append.Length;
                if (!((tmpl > 0 || (tmpl == 0 && _fullStrip)) && tmpl + pe.Strip.Length >= pe.Conds.Length)) continue;
                pe.Strip.CopyTo(tmp);
                word[pe.Append.Length..].CopyTo(tmp[pe.Strip.Length..]);
                Span<char> stem = tmp[..(tmpl + pe.Strip.Length)];
                if (!PrefixCondition(pe, stem)) continue;
                int rv = SuffixCheckTwoSfx(stem, cross: true, pe, needFlag);
                if (rv >= 0) return rv;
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
            int r = RuleCompound(word, 0, parts, 0, ref budget);
            if (r >= 0) return r;
        }
        if (_compoundFlag == 0 && _compoundBegin == 0) return -1;
        return FlagCompound(word, 0, default, ref budget);
    }

    // COMPOUNDRULE: split into roots whose flags spell out one of the rules.
    private int RuleCompound(ReadOnlySpan<char> word, int at, Span<int> parts, int count, ref int budget)
    {
        if (count >= parts.Length) return -1;
        for (int end = at + _compoundMin; end <= word.Length; end++)
        {
            if (--budget < 0) return -1;
            ReadOnlySpan<char> piece = word[at..end];
            for (int he = Find(piece); he >= 0; he = NextHomonym(he, piece))
            {
                if (Has(he, _forbidden) || !HasAnyRuleFlag(he)) continue;
                parts[count] = he;
                if (end == word.Length)
                {
                    if (count + 1 >= 2 && MatchesAnyRule(parts[..(count + 1)], ref budget)) return he;
                }
                else
                {
                    int r = RuleCompound(word, end, parts, count + 1, ref budget);
                    if (r >= 0) return r;
                }
            }
        }
        return -1;
    }

    private bool HasAnyRuleFlag(int he)
    {
        foreach (ushort f in StemFlags(he)) if (_compoundRuleFlags.Contains(f)) return true;
        return false;
    }

    private bool MatchesAnyRule(ReadOnlySpan<int> parts, ref int budget)
    {
        for (int r = 0; r < _compoundRules.Count; r++)
            if (MatchRule(_compoundRules[r], _compoundRuleQuant[r], 0, parts, ref budget)) return true;
        return false;
    }

    private bool MatchRule(ushort[][] elems, byte[] quant, int e, ReadOnlySpan<int> parts, ref int budget)
    {
        if (--budget < 0) return false;
        if (e == elems.Length) return parts.IsEmpty;
        bool Accepts(int he)
        {
            foreach (ushort f in elems[e]) if (Has(he, f)) return true;
            return false;
        }
        switch (quant[e])
        {
            case 1: // zero or more
                if (MatchRule(elems, quant, e + 1, parts, ref budget)) return true;
                for (int i = 0; i < parts.Length && Accepts(parts[i]); i++)
                    if (MatchRule(elems, quant, e + 1, parts[(i + 1)..], ref budget)) return true;
                return false;
            case 2: // zero or one
                if (MatchRule(elems, quant, e + 1, parts, ref budget)) return true;
                return !parts.IsEmpty && Accepts(parts[0]) && MatchRule(elems, quant, e + 1, parts[1..], ref budget);
            default:
                return !parts.IsEmpty && Accepts(parts[0]) && MatchRule(elems, quant, e + 1, parts[1..], ref budget);
        }
    }

    // COMPOUNDFLAG / BEGIN / MIDDLE / END: a first part, then either a last part or another compound.
    private int FlagCompound(ReadOnlySpan<char> word, int wordNum, ReadOnlySpan<char> previous, ref int budget)
    {
        int min = _compoundMin;
        if (word.Length < min * 2 || wordNum >= _compoundWordMax) return -1; // not wordNum + 2 > max + 1: unset, max is int.MaxValue
        for (int i = min; i <= word.Length - min; i++)
        {
            if (--budget < 0) return -1;
            ReadOnlySpan<char> first = word[..i], rest = word[i..];
            if (_checkCompoundTriple && i >= 2 && word[i - 1] == word[i]
                && (word[i - 2] == word[i - 1] || (i + 1 < word.Length && word[i + 1] == word[i]))) continue;
            if (_checkCompoundCase && (char.IsUpper(word[i]) || char.IsUpper(word[i - 1])) && word[i] != '-' && word[i - 1] != '-') continue;
            ushort beginFlag = wordNum == 0 ? _compoundBegin : _compoundMiddle;
            int p1 = CompoundPart(first, _compoundFlag, beginFlag, wordNum == 0 ? PartKind.First : PartKind.Middle);
            if (p1 < 0) continue;
            if (_checkCompoundDup && !previous.IsEmpty && previous.SequenceEqual(first)) continue;
            if (wordNum + 2 <= _compoundWordMax)
            {
                int p2 = CompoundPart(rest, _compoundFlag, _compoundEnd, PartKind.Last);
                if (p2 >= 0 && !(_checkCompoundDup && first.SequenceEqual(rest))) return p2;
            }
            int deeper = FlagCompound(rest, wordNum + 1, first, ref budget);
            if (deeper >= 0) return deeper;
        }
        return -1;
    }

    private enum PartKind : byte { First, Middle, Last }

    private int CompoundPart(ReadOnlySpan<char> piece, ushort any, ushort positional, PartKind kind)
    {
        for (int he = Find(piece); he >= 0; he = NextHomonym(he, piece))
        {
            if (Has(he, _forbidden) || Has(he, _needAffix)) continue;
            if (Has(he, any) || Has(he, positional)) return he;
        }
        // an affixed part: a prefix on the first, a suffix on the last (the other way only with COMPOUNDPERMITFLAG)
        foreach (ushort need in (ReadOnlySpan<ushort>)[any, positional])
        {
            if (need == 0) continue;
            int rv = -1;
            if (kind != PartKind.Last || _compoundPermit != 0) rv = PrefixCheck(piece, need, inCompound: true);
            if (rv < 0 && (kind == PartKind.Last || _compoundPermit != 0)) rv = SuffixCheck(piece, false, null, 0, need, inCompound: true);
            if (rv >= 0 && !Has(rv, _forbidden)) return rv;
        }
        return -1;
    }
}
