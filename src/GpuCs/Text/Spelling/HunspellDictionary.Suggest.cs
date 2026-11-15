namespace GpuCs.Text;

// Suggestions, in libhunspell's order: capitals, REP, MAP, swapped letters, a neighbouring key, an extra letter,
// a missing one (from TRY), a moved one, a wrong one, a doubled pair, two words run together; then, only when
// none of those found anything, an n-gram pass over the stems. This runs on a right-click, not while typing.
public sealed partial class HunspellDictionary
{
    private const int MaxSuggestionsInternal = 15, MaxCharDistance = 4, MaxCompoundSuggestions = 3;

    /// <summary>
    /// Up to <paramref name="max"/> words <paramref name="word"/> might have meant, best first. Empty if none.
    /// Allocates; call it for a menu, not per keystroke.
    /// </summary>
    public string[] Suggest(ReadOnlySpan<char> word, int max = 5)
    {
        List<string> all = SuggestAll(word);
        if (all.Count > max) all.RemoveRange(max, all.Count - max);
        return [.. all];
    }

    internal List<string> SuggestAll(ReadOnlySpan<char> input)
    {
        var list = new List<string>();
        if (input.IsEmpty || input.Length > MaxWordLength) return list;
        Span<char> conv = stackalloc char[MaxWordLength * 2];
        int cn = Convert(input, conv);
        string word = (cn >= 0 ? conv[..cn] : input).Trim(' ').ToString();
        int abbv = 0;
        while (word.Length > 0 && word[^1] == '.') { word = word[..^1]; abbv++; }
        if (word.Length == 0) return list;

        bool good = false, capWords = false;
        _ngramToo = false;
        CapType ct = CapTypeOf(word);
        switch (ct)
        {
            case CapType.No:
                good |= SuggestCore(list, word);
                if (abbv > 0) good |= SuggestCore(list, word + ".");
                break;
            case CapType.Init:
                capWords = true;
                good |= SuggestCore(list, word);
                good |= SuggestCore(list, word.ToLowerInvariant());
                break;
            case CapType.HuhInit:
            case CapType.Huh:
            {
                if (ct == CapType.HuhInit) capWords = true;
                good |= SuggestCore(list, word);
                if (ct == CapType.HuhInit) good |= SuggestCore(list, char.ToLowerInvariant(word[0]) + word[1..]);
                string lower = word.ToLowerInvariant();
                if (Check(lower)) list.Insert(0, lower);
                good |= SuggestCore(list, lower);
                if (ct == CapType.HuhInit)
                {
                    string title = Title(lower);
                    if (Check(title)) list.Insert(0, title);
                    good |= SuggestCore(list, title);
                }
                break;
            }
            case CapType.All:
            {
                string lower = word.ToLowerInvariant();
                good |= SuggestCore(list, lower);
                if (_keepCase != 0 && Check(lower)) list.Insert(0, lower);
                good |= SuggestCore(list, Title(lower));
                for (int i = 0; i < list.Count; i++) list[i] = list[i].ToUpperInvariant();
                break;
            }
        }

        if (!good && _maxNgramSuggestions != 0 && (list.Count == 0 || _ngramToo))
        {
            string target = ct == CapType.No ? word : word.ToLowerInvariant();
            if (ct is CapType.Init or CapType.HuhInit) capWords = true;
            int before = list.Count;
            NgramSuggest(list, target, ct == CapType.No);
            if (ct == CapType.All)
                for (int i = before; i < list.Count; i++) list[i] = list[i].ToUpperInvariant();
        }

        // Afo-American -> Afro-American: suggest for the wrong piece of a hyphenated word
        int dash = word.IndexOf('-');
        if (dash >= 0)
        {
            bool noDash = true;
            foreach (string s in list) if (s.Contains('-')) { noDash = false; break; }
            int prev = 0;
            bool last = false;
            while (noDash && !last)
            {
                if (dash == word.Length) last = true;
                string chunk = word[prev..dash];
                if (chunk.Length > 0 && !Check(chunk))
                {
                    List<string> inner = SuggestAll(chunk);
                    for (int i = inner.Count - 1; i >= 0; i--)
                    {
                        string w = word[..prev] + inner[i] + (last ? "" : "-" + word[(dash + 1)..]);
                        list.Insert(0, w);
                    }
                    noDash = false;
                }
                if (!last)
                {
                    prev = dash + 1;
                    dash = word.IndexOf('-', prev);
                }
                if (dash < 0) dash = word.Length;
            }
        }

        if (capWords)
            for (int i = 0; i < list.Count; i++)
                if (list[i].Length > 0) list[i] = char.ToUpperInvariant(list[i][0]) + list[i][1..];

        // drop wrongly capitalised and forbidden forms
        if (ct is CapType.Init or CapType.All)
        {
            int l = 0;
            for (int j = 0; j < list.Count; j++)
            {
                string s = list[j];
                if (!s.Contains(' ') && !Check(s))
                {
                    string low = s.ToLowerInvariant();
                    if (Check(low)) list[l++] = low;
                    else
                    {
                        string t = Title(low);
                        if (Check(t)) list[l++] = t;
                    }
                }
                else list[l++] = s;
            }
            list.RemoveRange(l, list.Count - l);
        }

        // duplicates, keeping the first
        var seen = new HashSet<string>();
        int k = 0;
        for (int j = 0; j < list.Count; j++) if (seen.Add(list[j])) list[k++] = list[j];
        list.RemoveRange(k, list.Count - k);
        return list;
    }

    private static string Title(string lower) => lower.Length == 0 ? lower : char.ToUpperInvariant(lower[0]) + lower[1..];

    private bool _ngramToo;

    private bool SuggestCore(List<string> list, string word)
    {
        int origin = list.Count, oldSug = 0;
        bool good = false, noCompoundTwoWords = false;
        bool flagCompounds = _compoundFlag != 0 || _compoundBegin != 0;
        for (int cpd = 0; cpd < (flagCompounds ? 2 : 1) && !noCompoundTwoWords && !good; cpd++)
        {
            bool c = cpd == 1;
            if (c) oldSug = list.Count;
            bool Room() => list.Count < MaxSuggestionsInternal && (!c || list.Count < oldSug + MaxCompoundSuggestions);
            if (list.Count < MaxSuggestionsInternal) CapChars(list, word, c);
            if (Room()) { int i = list.Count; RepChars(list, word, c); if (list.Count > i) good = true; }
            if (Room()) { int i = list.Count; MapChars(list, word, c); if (list.Count > i) good = true; }
            if (!c && list.Count > origin) noCompoundTwoWords = true;
            if (good) break; // a typical misspelling (REP, MAP) was found: Hunspell offers only those
            if (Room()) SwapChar(list, word, c);
            if (Room()) LongSwapChar(list, word, c);
            if (Room()) BadCharKey(list, word, c);
            if (Room()) ExtraChar(list, word, c);
            if (Room()) ForgotChar(list, word, c);
            if (Room()) MoveChar(list, word, c);
            if (Room()) BadChar(list, word, c);
            if (Room()) DoubleTwoChars(list, word, c);
            if (!c || (!_noSplitSuggestions && list.Count < oldSug + MaxCompoundSuggestions))
                good = TwoWords(list, word, c, good);
        }
        if (!noCompoundTwoWords && list.Count > 0) _ngramToo = true;
        return good;
    }

    // Like checking, but case-sensitive, with no breaks, and refusing NOSUGGEST words.
    private bool SuggestionCheck(ReadOnlySpan<char> word, bool compound)
    {
        if (word.IsEmpty) return false;
        if (compound)
        {
            if (!HasCompound) return false;
            int r = CompoundCheck(word, 0);
            if (r < 0) return false;
            int root = Find(word);
            return root < 0 || !(Has(root, _forbidden) || Has(root, _noSuggest));
        }
        int he = Find(word);
        if (he >= 0)
        {
            if (Has(he, _forbidden) || Has(he, _noSuggest)) return false;
            while (he >= 0 && _stems[he].FlagCount > 0 && (Has(he, _needAffix) || Has(he, OnlyUpcase) || Has(he, _onlyInCompound)))
                he = NextHomonym(he, word);
        }
        if (he < 0) he = PrefixCheck(word, 0, false);
        if (he < 0) he = SuffixCheck(word, false, null, 0, 0, false);
        if (he < 0 && HaveContClass)
        {
            he = SuffixCheckTwoSfx(word, false, null, 0);
            if (he < 0) he = PrefixCheckTwoSfx(word, 0);
        }
        return he >= 0 && !(Has(he, _forbidden) || Has(he, OnlyUpcase) || Has(he, _noSuggest) || Has(he, _onlyInCompound));
    }

    private void Test(List<string> list, ReadOnlySpan<char> candidate, bool compound)
    {
        if (list.Count >= MaxSuggestionsInternal) return;
        foreach (string s in list) if (candidate.SequenceEqual(s)) return;
        if (SuggestionCheck(candidate, compound)) list.Add(candidate.ToString());
    }

    private void CapChars(List<string> list, string word, bool c) => Test(list, word.ToUpperInvariant(), c);

    private void RepChars(List<string> list, string word, bool c)
    {
        if (word.Length < 2) return;
        foreach (Rep rep in _reps)
        {
            for (int r = word.IndexOf(rep.Pattern, StringComparison.Ordinal); r >= 0;
                 r = r + 1 < word.Length ? IndexFrom(word, rep.Pattern, r + 1) : -1)
            {
                bool atStart = r == 0, atEnd = r + rep.Pattern.Length == word.Length;
                if ((rep.Start && !atStart) || (rep.End && !atEnd)) continue;
                string candidate = word[..r] + rep.Replacement + word[(r + rep.Pattern.Length)..];
                Test(list, candidate, c);
                // a replacement with a space: every piece must be a word
                int sp = candidate.IndexOf(' ');
                int prev = 0;
                while (sp >= 0)
                {
                    if (SuggestionCheck(candidate.AsSpan(prev, sp - prev), false))
                    {
                        int before = list.Count;
                        Test(list, candidate.AsSpan(sp + 1), c);
                        if (list.Count > before) list[^1] = candidate;
                    }
                    prev = sp + 1;
                    sp = candidate.IndexOf(' ', prev);
                }
            }
        }
    }

    private static int IndexFrom(string s, string p, int from)
    {
        int i = s.IndexOf(p, from, StringComparison.Ordinal);
        return i;
    }

    private void MapChars(List<string> list, string word, bool c)
    {
        if (word.Length < 2 || _maps.Count == 0) return;
        _mapGroups ??= ParseMaps();
        int budget = 20000;
        MapRelated(word, 0, new System.Text.StringBuilder(), list, c, ref budget);
    }

    private List<string[]>? _mapGroups;

    private List<string[]> ParseMaps()
    {
        var groups = new List<string[]>();
        foreach (string m in _maps)
        {
            var items = new List<string>();
            for (int i = 0; i < m.Length; i++)
            {
                if (m[i] == '(')
                {
                    int end = m.IndexOf(')', i);
                    if (end < 0) end = m.Length;
                    items.Add(m[(i + 1)..end]);
                    i = end;
                }
                else if (char.IsHighSurrogate(m[i]) && i + 1 < m.Length) { items.Add(m.Substring(i, 2)); i++; }
                else items.Add(m[i].ToString());
            }
            groups.Add([.. items]);
        }
        return groups;
    }

    private void MapRelated(string word, int wn, System.Text.StringBuilder candidate, List<string> list, bool c, ref int budget)
    {
        if (--budget <= 0) return;
        if (wn == word.Length)
        {
            string s = candidate.ToString();
            if (!list.Contains(s) && SuggestionCheck(s, c) && list.Count < MaxSuggestionsInternal) list.Add(s);
            return;
        }
        bool inMap = false;
        foreach (string[] group in _mapGroups!)
        {
            foreach (string item in group)
            {
                if (string.CompareOrdinal(word, wn, item, 0, item.Length) != 0 || wn + item.Length > word.Length) continue;
                inMap = true;
                int cn = candidate.Length;
                foreach (string other in group)
                {
                    candidate.Length = cn;
                    candidate.Append(other);
                    MapRelated(word, wn + item.Length, candidate, list, c, ref budget);
                    if (budget <= 0) return;
                }
                candidate.Length = cn;
            }
        }
        if (!inMap)
        {
            int cn = candidate.Length;
            candidate.Append(word[wn]);
            MapRelated(word, wn + 1, candidate, list, c, ref budget);
            candidate.Length = cn;
        }
    }

    private void SwapChar(List<string> list, string word, bool c)
    {
        if (word.Length < 2) return;
        Span<char> cand = stackalloc char[word.Length];
        word.CopyTo(cand);
        for (int i = 0; i < cand.Length - 1; i++)
        {
            (cand[i], cand[i + 1]) = (cand[i + 1], cand[i]);
            Test(list, cand, c);
            (cand[i], cand[i + 1]) = (cand[i + 1], cand[i]);
        }
        int n = word.Length;
        if (n == 4 || n == 5)
        {
            cand[0] = word[1]; cand[1] = word[0]; cand[2] = word[2];
            cand[n - 2] = word[n - 1]; cand[n - 1] = word[n - 2];
            Test(list, cand, c);
            if (n == 5)
            {
                cand[0] = word[0]; cand[1] = word[2]; cand[2] = word[1];
                Test(list, cand, c);
            }
        }
    }

    private void LongSwapChar(List<string> list, string word, bool c)
    {
        Span<char> cand = stackalloc char[word.Length];
        word.CopyTo(cand);
        for (int p = 0; p < cand.Length; p++)
            for (int q = 0; q < cand.Length; q++)
            {
                int d = Math.Abs(q - p);
                if (d <= 1 || d > MaxCharDistance) continue;
                (cand[p], cand[q]) = (cand[q], cand[p]);
                Test(list, cand, c);
                (cand[p], cand[q]) = (cand[q], cand[p]);
            }
    }

    private void BadCharKey(List<string> list, string word, bool c)
    {
        Span<char> cand = stackalloc char[word.Length];
        word.CopyTo(cand);
        for (int i = 0; i < cand.Length; i++)
        {
            char t = cand[i];
            char up = char.ToUpperInvariant(t);
            if (up != t) { cand[i] = up; Test(list, cand, c); cand[i] = t; }
            for (int loc = _key.IndexOf(t); loc >= 0; loc = loc + 1 < _key.Length ? _key.IndexOf(t, loc + 1) : -1)
            {
                if (loc > 0 && _key[loc - 1] != '|') { cand[i] = _key[loc - 1]; Test(list, cand, c); }
                if (loc + 1 < _key.Length && _key[loc + 1] != '|') { cand[i] = _key[loc + 1]; Test(list, cand, c); }
            }
            cand[i] = t;
        }
    }

    private void ExtraChar(List<string> list, string word, bool c)
    {
        if (word.Length < 2) return;
        Span<char> cand = stackalloc char[word.Length - 1];
        for (int i = 0; i < word.Length; i++)
        {
            int index = word.Length - 1 - i;
            word.AsSpan(0, index).CopyTo(cand);
            word.AsSpan(index + 1).CopyTo(cand[index..]);
            Test(list, cand, c);
        }
    }

    private void ForgotChar(List<string> list, string word, bool c)
    {
        if (_try.Length == 0) return;
        Span<char> cand = stackalloc char[word.Length + 1];
        foreach (char t in _try)
            for (int i = 0; i <= word.Length; i++)
            {
                int index = word.Length - i;
                word.AsSpan(0, index).CopyTo(cand);
                cand[index] = t;
                word.AsSpan(index).CopyTo(cand[(index + 1)..]);
                Test(list, cand, c);
            }
    }

    private void MoveChar(List<string> list, string word, bool c)
    {
        if (word.Length < 2) return;
        Span<char> cand = stackalloc char[word.Length];
        int n = word.Length;
        for (int p = 0; p < n; p++)
        {
            word.CopyTo(cand);
            for (int q = p + 1; q < n && q - p < MaxCharDistance; q++)
            {
                (cand[q], cand[q - 1]) = (cand[q - 1], cand[q]);
                if (q - p < 2) continue;
                Test(list, cand, c);
            }
        }
        for (int p = n - 1; p >= 0; p--)
        {
            word.CopyTo(cand);
            for (int q = p - 1; q >= 0 && p - q < MaxCharDistance; q--)
            {
                (cand[q], cand[q + 1]) = (cand[q + 1], cand[q]);
                if (p - q < 2) continue;
                Test(list, cand, c);
            }
        }
    }

    private void BadChar(List<string> list, string word, bool c)
    {
        if (_try.Length == 0) return;
        Span<char> cand = stackalloc char[word.Length];
        word.CopyTo(cand);
        foreach (char t in _try)
            for (int i = cand.Length - 1; i >= 0; i--)
            {
                char old = cand[i];
                if (old == t) continue;
                cand[i] = t;
                Test(list, cand, c);
                cand[i] = old;
            }
    }

    // vacacation -> vacation
    private void DoubleTwoChars(List<string> list, string word, bool c)
    {
        if (word.Length < 5) return;
        int state = 0;
        for (int i = 2; i < word.Length; i++)
        {
            if (word[i] == word[i - 2])
            {
                state++;
                if (state == 3)
                {
                    Test(list, string.Concat(word.AsSpan(0, i - 1), word.AsSpan(i + 1)), c);
                    state = 0;
                }
            }
            else state = 0;
        }
    }

    // alot -> a lot: two words run together. A pair listed in the dictionary ("a lot") wins over everything.
    private bool TwoWords(List<string> list, string word, bool c, bool good)
    {
        if (word.Length < 3) return good;
        bool dashes = _try.Contains('a') || _try.Contains('-');
        for (int p = 1; p < word.Length; p++)
        {
            string pair = string.Concat(word.AsSpan(0, p), " ", word.AsSpan(p));
            if (!c && SuggestionCheck(pair, false))
            {
                if (!good) { good = true; list.Clear(); }
                list.Insert(0, pair);
            }
            ReadOnlySpan<char> w1 = word.AsSpan(0, p), w2 = word.AsSpan(p);
            if (!SuggestionCheck(w1, c) || !SuggestionCheck(w2, c)) continue;
            if (!_noSplitSuggestions && !list.Contains(pair) && list.Count < MaxSuggestionsInternal) list.Add(pair);
            if (dashes && w2.Length > 1 && w1.Length > 1)
            {
                string dashed = string.Concat(w1, "-", w2);
                if (!list.Contains(dashed) && list.Count < MaxSuggestionsInternal) list.Add(dashed);
            }
        }
        return good;
    }

    // ---- n-grams ----

    private void NgramSuggest(List<string> list, string word, bool lowercase)
    {
        const int MaxRoots = 100, MaxGuess = 200;
        int n = word.Length;
        var roots = new List<(int Score, int Stem)>();
        int lowest = int.MinValue;
        for (int i = 0; i < _stemCount; i++)
        {
            if (_stems[i].FlagCount > 0 && (Has(i, _forbidden) || Has(i, OnlyUpcase) || Has(i, _noSuggest) || Has(i, _onlyInCompound)))
                continue;
            ReadOnlySpan<char> stem = StemText(i);
            // as libhunspell: a lowercase typo is not offered proper nouns by likeness
            if (lowercase && char.IsUpper(stem[0])) continue;
            if (Math.Abs(stem.Length - n) > 4 && stem.Length < n) continue;
            int sc = Ngram(3, word, stem, longerWorse: true, anyMismatch: false, weighted: false, lowering: false) + LeftCommon(word, stem);
            if (roots.Count < MaxRoots) { roots.Add((sc, i)); if (roots.Count == MaxRoots) lowest = MinScore(roots); }
            else if (sc > lowest)
            {
                int at = 0;
                for (int k = 1; k < roots.Count; k++) if (roots[k].Score < roots[at].Score) at = k;
                roots[at] = (sc, i);
                lowest = MinScore(roots);
            }
        }

        // a threshold from the word with every fourth letter blanked out
        int thresh = 0;
        Span<char> mw = stackalloc char[n];
        for (int sp = 1; sp < 4; sp++)
        {
            word.CopyTo(mw);
            for (int k = sp; k < n; k += 4) mw[k] = '*';
            thresh += Ngram(n, word, mw, false, anyMismatch: true, false, false);
        }
        thresh = thresh / 3 - 1;

        var guesses = new List<(int Score, string Word)>();
        var forms = new List<string>();
        foreach (var (_, stem) in roots)
        {
            forms.Clear();
            ExpandForGuess(stem, word, forms);
            foreach (string f in forms)
            {
                int sc = Ngram(n, word, f, false, anyMismatch: true, false, lowering: true) + LeftCommon(word, f);
                if (sc <= thresh) continue;
                guesses.Add((sc, f));
            }
        }
        guesses.Sort((a, b) => b.Score.CompareTo(a.Score));
        if (guesses.Count > MaxGuess) guesses.RemoveRange(MaxGuess, guesses.Count - MaxGuess);

        var scored = new List<(int Score, string Word)>();
        foreach (var (_, g) in guesses)
        {
            string gl = g.ToLowerInvariant();
            int lcs = Lcs(word, gl);
            if (n == gl.Length && n == lcs) { scored.Add((2000, g)); break; }
            int re = Ngram(2, word, gl, false, true, weighted: true, false) + Ngram(2, gl, word, false, true, weighted: true, false);
            int sc = 2 * lcs - Math.Abs(n - g.Length) + LeftCommon(word, gl)
                     + (CommonPositions(word, gl, out bool swap) ? 1 : 0) + (swap ? 10 : 0)
                     + Ngram(4, word, gl, false, true, false, false) + re
                     + (re < (n + g.Length) ? -1000 : 0);
            scored.Add((sc, g));
        }
        scored.Sort((a, b) => b.Score.CompareTo(a.Score));
        int oldCount = list.Count;
        bool same = false;
        foreach (var (sc, g) in scored)
        {
            if (list.Count >= oldCount + _maxNgramSuggestions || list.Count >= MaxSuggestionsInternal) break;
            if (same && sc <= 1000) continue;
            if (sc > 1000) same = true; // only the excellent ones, if there are any
            else if (sc < -100)
            {
                same = true; // nothing like it: keep just the best
                if (list.Count > oldCount) continue;
            }
            bool unique = true;
            foreach (string prev in list)
                if (g.Contains(prev, StringComparison.Ordinal) || !Check(g)) { unique = false; break; }
            if (unique) list.Add(g);
        }
    }

    private static int MinScore(List<(int Score, int Stem)> roots)
    {
        int m = int.MaxValue;
        foreach (var r in roots) m = Math.Min(m, r.Score);
        return m;
    }

    // The stem and its affixed forms that could match the bad word's ends.
    private void ExpandForGuess(int stem, string bad, List<string> forms)
    {
        string root = StemText(stem).ToString();
        if (!Has(stem, _needAffix)) forms.Add(root);
        foreach (Affix sfx in _suffixes)
        {
            if (!Has(stem, sfx.Flag) || (sfx.Append.Length > 0 && !(bad.Length > sfx.Append.Length && bad.EndsWith(sfx.Append, StringComparison.Ordinal)))) continue;
            string? f = ApplySuffix(sfx, root);
            if (f == null || sfx.ContHas(_needAffix) || sfx.ContHas(_onlyInCompound)) continue;
            forms.Add(f);
            if (!sfx.Cross) continue;
            foreach (Affix pfx in _prefixes)
            {
                if (!pfx.Cross || !Has(stem, pfx.Flag)) continue;
                if (pfx.Append.Length > 0 && !(bad.Length > pfx.Append.Length && bad.StartsWith(pfx.Append, StringComparison.Ordinal))) continue;
                string? pf = ApplyPrefix(pfx, f);
                if (pf != null) forms.Add(pf);
            }
        }
        foreach (Affix pfx in _prefixes)
        {
            if (!Has(stem, pfx.Flag) || (pfx.Append.Length > 0 && !(bad.Length > pfx.Append.Length && bad.StartsWith(pfx.Append, StringComparison.Ordinal)))) continue;
            string? f = ApplyPrefix(pfx, root);
            if (f != null && !pfx.ContHas(_needAffix)) forms.Add(f);
        }
    }

    private static string? ApplySuffix(Affix a, string root)
    {
        if (root.Length < a.Strip.Length || (a.Strip.Length > 0 && !root.EndsWith(a.Strip, StringComparison.Ordinal))) return null;
        if (!SuffixCondition(a, root)) return null;
        string s = root[..^a.Strip.Length] + a.Append;
        return s.Length == 0 ? null : s;
    }

    private static string? ApplyPrefix(Affix a, string root)
    {
        if (root.Length < a.Strip.Length || (a.Strip.Length > 0 && !root.StartsWith(a.Strip, StringComparison.Ordinal))) return null;
        if (!PrefixCondition(a, root)) return null;
        string s = a.Append + root[a.Strip.Length..];
        return s.Length == 0 ? null : s;
    }

    /// <summary>Every form a stem makes with its affixes (for tests: the reader must accept them all).</summary>
    internal void Expand(int stem, List<string> forms)
    {
        string root = StemText(stem).ToString();
        if (_stems[stem].FlagCount == 0 || !(Has(stem, _needAffix) || Has(stem, _onlyInCompound) || Has(stem, OnlyUpcase) || Has(stem, _forbidden)))
            forms.Add(root);
        if (Has(stem, _forbidden) || Has(stem, _onlyInCompound) || Has(stem, OnlyUpcase)) return;
        foreach (Affix sfx in _suffixes)
        {
            if (!Has(stem, sfx.Flag) || sfx.ContHas(_onlyInCompound)) continue;
            string? f = ApplySuffix(sfx, root);
            if (f == null) continue;
            if (!sfx.ContHas(_needAffix)) forms.Add(f);
            foreach (Affix s2 in _suffixes)
            {
                if (!sfx.ContHas(s2.Flag) || s2.ContHas(_onlyInCompound)) continue;
                string? f2 = ApplySuffix(s2, f);
                if (f2 != null) forms.Add(f2);
            }
            if (!sfx.Cross) continue;
            foreach (Affix pfx in _prefixes)
            {
                if (!pfx.Cross || !(Has(stem, pfx.Flag) || sfx.ContHas(pfx.Flag)) || pfx.ContHas(_onlyInCompound)) continue;
                string? pf = ApplyPrefix(pfx, f);
                if (pf != null) forms.Add(pf);
            }
        }
        foreach (Affix pfx in _prefixes)
        {
            if (!Has(stem, pfx.Flag) || pfx.ContHas(_needAffix) || pfx.ContHas(_onlyInCompound)) continue;
            string? f = ApplyPrefix(pfx, root);
            if (f != null) forms.Add(f);
        }
    }

    private static int Ngram(int n, ReadOnlySpan<char> s1, ReadOnlySpan<char> s2, bool longerWorse, bool anyMismatch, bool weighted, bool lowering)
    {
        int l1 = s1.Length, l2 = s2.Length;
        if (l2 == 0) return 0;
        Span<char> t = stackalloc char[l2];
        if (lowering) ToLower(s2, t);
        else s2.CopyTo(t);
        int score = 0;
        for (int j = 1; j <= n; j++)
        {
            int ns = 0;
            for (int i = 0; i <= l1 - j; i++)
            {
                if (t.IndexOf(s1.Slice(i, j)) >= 0) ns++;
                else if (weighted)
                {
                    ns--;
                    if (i == 0 || i == l1 - j) ns--;
                }
            }
            score += ns;
            if (ns < 2 && !weighted) break;
        }
        int pen = 0;
        if (longerWorse) pen = l2 - l1 - 2;
        if (anyMismatch) pen = Math.Abs(l2 - l1) - 2;
        return score - (pen > 0 ? pen : 0);
    }

    private static int LeftCommon(ReadOnlySpan<char> s1, ReadOnlySpan<char> s2)
    {
        if (s1.IsEmpty || s2.IsEmpty) return 0;
        if (s1[0] != s2[0] && s1[0] != char.ToLowerInvariant(s2[0])) return 0;
        int i = 1;
        while (i < s1.Length && i < s2.Length && s1[i] == s2[i]) i++;
        return i;
    }

    private static bool CommonPositions(ReadOnlySpan<char> s1, ReadOnlySpan<char> s2, out bool swap)
    {
        int common = 0, diff = 0, d1 = -1, d2 = -1;
        int len = Math.Min(s1.Length, s2.Length);
        for (int i = 0; i < len; i++)
        {
            if (s1[i] == s2[i]) common++;
            else
            {
                if (diff == 0) d1 = i;
                else if (diff == 1) d2 = i;
                diff++;
            }
        }
        swap = s1.Length == s2.Length && diff == 2 && s1[d1] == s2[d2] && s1[d2] == s2[d1];
        return common > 0;
    }

    private static int Lcs(ReadOnlySpan<char> a, ReadOnlySpan<char> b)
    {
        Span<int> prev = stackalloc int[b.Length + 1], cur = stackalloc int[b.Length + 1];
        for (int i = 1; i <= a.Length; i++)
        {
            for (int j = 1; j <= b.Length; j++)
                cur[j] = a[i - 1] == b[j - 1] ? prev[j - 1] + 1 : Math.Max(prev[j], cur[j - 1]);
            cur.CopyTo(prev);
        }
        return prev[b.Length];
    }
}
