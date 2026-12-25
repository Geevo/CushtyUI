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

namespace CushtyUI.Text;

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
        if (all.Count > max)
        {
            all.RemoveRange(max, all.Count - max);
        }

        return [.. all];
    }

    internal List<string> SuggestAll(ReadOnlySpan<char> input)
    {
        var list = new List<string>();
        if (input.IsEmpty || input.Length > MaxWordLength)
        {
            return list;
        }

        Span<char> converted = stackalloc char[MaxWordLength * 2];
        int convertedLength = Convert(input, converted);
        string word = (convertedLength >= 0 ? converted[..convertedLength] : input).Trim(' ').ToString();
        int dots = 0;
        while (word.Length > 0 && word[^1] == '.')
        {
            word = word[..^1];
            dots++;
        }

        if (word.Length == 0)
        {
            return list;
        }

        _ngramToo = false;
        CapType capType = CapTypeOf(word);
        bool good = SuggestByCase(list, word, capType, dots);
        if (!good && _maxNgramSuggestions != 0 && (list.Count == 0 || _ngramToo))
        {
            string target = capType == CapType.No ? word : word.ToLowerInvariant();
            int before = list.Count;
            NgramSuggest(list, target, capType == CapType.No);
            if (capType == CapType.All)
            {
                ToUpper(list, before);
            }
        }

        // Afo-American -> Afro-American: suggest for the wrong piece of a hyphenated word
        int dash = word.IndexOf('-');
        if (dash >= 0 && !list.Exists(suggestion => suggestion.Contains('-')))
        {
            SuggestForPiece(list, word, dash);
        }

        if (capType is CapType.Init or CapType.HuhInit)
        {
            CapitaliseFirst(list);
        }

        if (capType is CapType.Init or CapType.All)
        {
            KeepRightCase(list);
        }

        RemoveDuplicates(list);
        return list;
    }

    // Suggestions for the word as written and in the other cases its capitals allow: a word in capitals as its lower
    // and title case, a word of mixed case (iPhone, McDonald) lowered too, the forms that are words first.
    private bool SuggestByCase(List<string> list, string word, CapType capType, int dots)
    {
        bool good = false;
        switch (capType)
        {
            case CapType.No:
                good |= SuggestCore(list, word);
                if (dots > 0)
                {
                    good |= SuggestCore(list, word + ".");
                }

                break;
            case CapType.Init:
                good |= SuggestCore(list, word);
                good |= SuggestCore(list, word.ToLowerInvariant());
                break;
            case CapType.HuhInit:
            case CapType.Huh:
                {
                    good |= SuggestCore(list, word);
                    if (capType == CapType.HuhInit)
                    {
                        good |= SuggestCore(list, char.ToLowerInvariant(word[0]) + word[1..]);
                    }

                    string lower = word.ToLowerInvariant();
                    if (Check(lower))
                    {
                        list.Insert(0, lower);
                    }

                    good |= SuggestCore(list, lower);
                    if (capType == CapType.HuhInit)
                    {
                        string title = Title(lower);
                        if (Check(title))
                        {
                            list.Insert(0, title);
                        }

                        good |= SuggestCore(list, title);
                    }

                    break;
                }
            case CapType.All:
                {
                    string lower = word.ToLowerInvariant();
                    good |= SuggestCore(list, lower);
                    if (_keepCase != 0 && Check(lower))
                    {
                        list.Insert(0, lower);
                    }

                    good |= SuggestCore(list, Title(lower));
                    ToUpper(list, 0);
                    break;
                }
        }

        return good;
    }

    // The first piece between hyphens that isn't a word, suggested for alone and put back with the rest of the word,
    // first in the list.
    private void SuggestForPiece(List<string> list, string word, int dash)
    {
        int prev = 0;
        bool last = false;
        while (!last)
        {
            if (dash == word.Length)
            {
                last = true;
            }

            string chunk = word[prev..dash];
            if (chunk.Length > 0 && !Check(chunk))
            {
                List<string> inner = SuggestAll(chunk);
                for (int i = inner.Count - 1; i >= 0; i--)
                {
                    string split = word[..prev] + inner[i] + (last ? "" : "-" + word[(dash + 1)..]);
                    list.Insert(0, split);
                }

                return;
            }

            if (!last)
            {
                prev = dash + 1;
                dash = word.IndexOf('-', prev);
            }

            if (dash < 0)
            {
                dash = word.Length;
            }
        }
    }

    private static void ToUpper(List<string> list, int from)
    {
        for (int i = from; i < list.Count; i++)
        {
            list[i] = list[i].ToUpperInvariant();
        }
    }

    // A word written with a capital first is offered with one.
    private static void CapitaliseFirst(List<string> list)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Length > 0)
            {
                list[i] = char.ToUpperInvariant(list[i][0]) + list[i][1..];
            }
        }
    }

    // Drops wrongly capitalised and forbidden forms: one that isn't a word as it is goes as its lower or title case
    // if that is, or goes.
    private void KeepRightCase(List<string> list)
    {
        int rightCase = 0;
        for (int j = 0; j < list.Count; j++)
        {
            string suggestion = list[j];
            if (suggestion.Contains(' ') || Check(suggestion))
            {
                list[rightCase++] = suggestion;
                continue;
            }

            string low = suggestion.ToLowerInvariant();
            if (Check(low))
            {
                list[rightCase++] = low;
                continue;
            }

            string title = Title(low);
            if (Check(title))
            {
                list[rightCase++] = title;
            }
        }

        list.RemoveRange(rightCase, list.Count - rightCase);
    }

    // Duplicates, keeping the first.
    private static void RemoveDuplicates(List<string> list)
    {
        var seen = new HashSet<string>();
        int unique = 0;
        for (int j = 0; j < list.Count; j++)
        {
            if (seen.Add(list[j]))
            {
                list[unique++] = list[j];
            }
        }

        list.RemoveRange(unique, list.Count - unique);
    }

    private static string Title(string lower) =>
        lower.Length == 0 ? lower : char.ToUpperInvariant(lower[0]) + lower[1..];

    private bool _ngramToo;

    private bool SuggestCore(List<string> list, string word)
    {
        int origin = list.Count, oldSug = 0;
        bool good = false, noCompoundTwoWords = false;
        bool flagCompounds = _compoundFlag != 0 || _compoundBegin != 0;
        for (int pass = 0; pass < (flagCompounds ? 2 : 1) && !noCompoundTwoWords && !good; pass++)
        {
            bool compound = pass == 1;
            if (compound)
            {
                oldSug = list.Count;
            }

            bool Room() =>
                list.Count < MaxSuggestionsInternal && (!compound || list.Count < oldSug + MaxCompoundSuggestions);
            if (list.Count < MaxSuggestionsInternal)
            {
                CapChars(list, word, compound);
            }

            if (Room())
            {
                int before = list.Count;
                RepChars(list, word, compound);
                if (list.Count > before)
                {
                    good = true;
                }
            }

            if (Room())
            {
                int before = list.Count;
                MapChars(list, word, compound);
                if (list.Count > before)
                {
                    good = true;
                }
            }

            if (!compound && list.Count > origin)
            {
                noCompoundTwoWords = true;
            }

            if (good)
            {
                break; // a typical misspelling (REP, MAP) was found: Hunspell offers only those
            }

            if (Room())
            {
                SwapChar(list, word, compound);
            }

            if (Room())
            {
                LongSwapChar(list, word, compound);
            }

            if (Room())
            {
                BadCharKey(list, word, compound);
            }

            if (Room())
            {
                ExtraChar(list, word, compound);
            }

            if (Room())
            {
                ForgotChar(list, word, compound);
            }

            if (Room())
            {
                MoveChar(list, word, compound);
            }

            if (Room())
            {
                BadChar(list, word, compound);
            }

            if (Room())
            {
                DoubleTwoChars(list, word, compound);
            }

            if (!compound || (!_noSplitSuggestions && list.Count < oldSug + MaxCompoundSuggestions))
            {
                good = TwoWords(list, word, compound, good);
            }
        }

        if (!noCompoundTwoWords && list.Count > 0)
        {
            _ngramToo = true;
        }

        return good;
    }

    // Like checking, but case-sensitive, with no breaks, and refusing NOSUGGEST words.
    private bool SuggestionCheck(ReadOnlySpan<char> word, bool compound)
    {
        if (word.IsEmpty)
        {
            return false;
        }

        if (compound)
        {
            if (!HasCompound)
            {
                return false;
            }

            int result = CompoundCheck(word, 0);
            if (result < 0)
            {
                return false;
            }

            int root = Find(word);
            return root < 0 || !(Has(root, _forbidden) || Has(root, _noSuggest));
        }

        int entry = Find(word);
        if (entry >= 0)
        {
            if (Has(entry, _forbidden) || Has(entry, _noSuggest))
            {
                return false;
            }

            while (entry >= 0
                && _stems[entry].FlagCount > 0
                && (Has(entry, _needAffix) || Has(entry, OnlyUpcase) || Has(entry, _onlyInCompound)))
            {
                entry = NextHomonym(entry, word);
            }
        }

        if (entry < 0)
        {
            entry = PrefixCheck(word, 0, false);
        }

        if (entry < 0)
        {
            entry = SuffixCheck(word, false, null, 0, 0, false);
        }

        if (entry < 0 && HaveContClass)
        {
            entry = SuffixCheckTwoSfx(word, false, null, 0);
            if (entry < 0)
            {
                entry = PrefixCheckTwoSfx(word, 0);
            }
        }

        return entry >= 0
            && !(Has(entry, _forbidden)
                || Has(entry, OnlyUpcase)
                || Has(entry, _noSuggest)
                || Has(entry, _onlyInCompound));
    }

    private void Test(List<string> list, ReadOnlySpan<char> candidate, bool compound)
    {
        if (list.Count >= MaxSuggestionsInternal)
        {
            return;
        }

        foreach (string suggestion in list)
        {
            if (candidate.SequenceEqual(suggestion))
            {
                return;
            }
        }

        if (SuggestionCheck(candidate, compound))
        {
            list.Add(candidate.ToString());
        }
    }

    private void CapChars(List<string> list, string word, bool compound) =>
        Test(list, word.ToUpperInvariant(), compound);

    private void RepChars(List<string> list, string word, bool compound)
    {
        if (word.Length < 2)
        {
            return;
        }

        foreach (Rep rep in _reps)
        {
            for (int at = word.IndexOf(rep.Pattern, StringComparison.Ordinal); at >= 0;
                 at = at + 1 < word.Length ? IndexFrom(word, rep.Pattern, at + 1) : -1)
            {
                bool atStart = at == 0, atEnd = at + rep.Pattern.Length == word.Length;
                if ((rep.Start && !atStart) || (rep.End && !atEnd))
                {
                    continue;
                }

                string candidate = word[..at] + rep.Replacement + word[(at + rep.Pattern.Length)..];
                Test(list, candidate, compound);
                // a replacement with a space: every piece must be a word
                int space = candidate.IndexOf(' ');
                int prev = 0;
                while (space >= 0)
                {
                    if (SuggestionCheck(candidate.AsSpan(prev, space - prev), false))
                    {
                        int before = list.Count;
                        Test(list, candidate.AsSpan(space + 1), compound);
                        if (list.Count > before)
                        {
                            list[^1] = candidate;
                        }
                    }

                    prev = space + 1;
                    space = candidate.IndexOf(' ', prev);
                }
            }
        }
    }

    private static int IndexFrom(string text, string pattern, int from)
    {
        int found = text.IndexOf(pattern, from, StringComparison.Ordinal);
        return found;
    }

    private void MapChars(List<string> list, string word, bool compound)
    {
        if (word.Length < 2 || _maps.Count == 0)
        {
            return;
        }

        _mapGroups ??= ParseMaps();
        int budget = 20000;
        MapRelated(word, 0, new System.Text.StringBuilder(), list, compound, ref budget);
    }

    private List<string[]>? _mapGroups;

    private List<string[]> ParseMaps()
    {
        var groups = new List<string[]>();
        foreach (string map in _maps)
        {
            var items = new List<string>();
            for (int i = 0; i < map.Length; i++)
            {
                if (map[i] == '(')
                {
                    int end = map.IndexOf(')', i);
                    if (end < 0)
                    {
                        end = map.Length;
                    }

                    items.Add(map[(i + 1)..end]);
                    i = end;
                }
                else if (char.IsHighSurrogate(map[i]) && i + 1 < map.Length)
                {
                    items.Add(map.Substring(i, 2));
                    i++;
                }
                else
                {
                    items.Add(map[i].ToString());
                }
            }

            groups.Add([.. items]);
        }

        return groups;
    }

    private void MapRelated(string word, int position, System.Text.StringBuilder candidate, List<string> list,
        bool compound, ref int budget)
    {
        if (--budget <= 0)
        {
            return;
        }

        if (position == word.Length)
        {
            string suggestion = candidate.ToString();
            if (!list.Contains(suggestion)
                && SuggestionCheck(suggestion, compound)
                && list.Count < MaxSuggestionsInternal)
            {
                list.Add(suggestion);
            }

            return;
        }

        bool inMap = false;
        foreach (string[] group in _mapGroups!)
        {
            foreach (string item in group)
            {
                if (string.CompareOrdinal(word, position, item, 0, item.Length) != 0
                    || position + item.Length > word.Length)
                {
                    continue;
                }

                inMap = true;
                int convertedLength = candidate.Length;
                foreach (string other in group)
                {
                    candidate.Length = convertedLength;
                    candidate.Append(other);
                    MapRelated(word, position + item.Length, candidate, list, compound, ref budget);
                    if (budget <= 0)
                    {
                        return;
                    }
                }

                candidate.Length = convertedLength;
            }
        }

        if (!inMap)
        {
            int convertedLength = candidate.Length;
            candidate.Append(word[position]);
            MapRelated(word, position + 1, candidate, list, compound, ref budget);
            candidate.Length = convertedLength;
        }
    }

    private void SwapChar(List<string> list, string word, bool compound)
    {
        if (word.Length < 2)
        {
            return;
        }

        Span<char> cand = stackalloc char[word.Length];
        word.CopyTo(cand);
        for (int i = 0; i < cand.Length - 1; i++)
        {
            (cand[i], cand[i + 1]) = (cand[i + 1], cand[i]);
            Test(list, cand, compound);
            (cand[i], cand[i + 1]) = (cand[i + 1], cand[i]);
        }

        int length = word.Length;
        if (length == 4 || length == 5)
        {
            cand[0] = word[1];
            cand[1] = word[0];
            cand[2] = word[2];
            cand[length - 2] = word[length - 1];
            cand[length - 1] = word[length - 2];
            Test(list, cand, compound);
            if (length == 5)
            {
                cand[0] = word[0];
                cand[1] = word[2];
                cand[2] = word[1];
                Test(list, cand, compound);
            }
        }
    }

    private void LongSwapChar(List<string> list, string word, bool compound)
    {
        Span<char> cand = stackalloc char[word.Length];
        word.CopyTo(cand);
        for (int first = 0; first < cand.Length; first++)
        {
            for (int second = 0; second < cand.Length; second++)
            {
                int distance = Math.Abs(second - first);
                if (distance <= 1 || distance > MaxCharDistance)
                {
                    continue;
                }

                (cand[first], cand[second]) = (cand[second], cand[first]);
                Test(list, cand, compound);
                (cand[first], cand[second]) = (cand[second], cand[first]);
            }
        }
    }

    private void BadCharKey(List<string> list, string word, bool compound)
    {
        Span<char> cand = stackalloc char[word.Length];
        word.CopyTo(cand);
        for (int i = 0; i < cand.Length; i++)
        {
            char original = cand[i];
            char upper = char.ToUpperInvariant(original);
            if (upper != original)
            {
                cand[i] = upper;
                Test(list, cand, compound);
                cand[i] = original;
            }

            for (int found = _key.IndexOf(original);
                found >= 0;
                found = found + 1 < _key.Length ? _key.IndexOf(original, found + 1) : -1)
            {
                if (found > 0 && _key[found - 1] != '|')
                {
                    cand[i] = _key[found - 1];
                    Test(list, cand, compound);
                }

                if (found + 1 < _key.Length && _key[found + 1] != '|')
                {
                    cand[i] = _key[found + 1];
                    Test(list, cand, compound);
                }
            }

            cand[i] = original;
        }
    }

    private void ExtraChar(List<string> list, string word, bool compound)
    {
        if (word.Length < 2)
        {
            return;
        }

        Span<char> cand = stackalloc char[word.Length - 1];
        for (int i = 0; i < word.Length; i++)
        {
            int index = word.Length - 1 - i;
            word.AsSpan(0, index).CopyTo(cand);
            word.AsSpan(index + 1).CopyTo(cand[index..]);
            Test(list, cand, compound);
        }
    }

    private void ForgotChar(List<string> list, string word, bool compound)
    {
        if (_tryCharacters.Length == 0)
        {
            return;
        }

        Span<char> cand = stackalloc char[word.Length + 1];
        foreach (char tried in _tryCharacters)
        {
            for (int i = 0; i <= word.Length; i++)
            {
                int index = word.Length - i;
                word.AsSpan(0, index).CopyTo(cand);
                cand[index] = tried;
                word.AsSpan(index).CopyTo(cand[(index + 1)..]);
                Test(list, cand, compound);
            }
        }
    }

    private void MoveChar(List<string> list, string word, bool compound)
    {
        if (word.Length < 2)
        {
            return;
        }

        Span<char> cand = stackalloc char[word.Length];
        int length = word.Length;
        for (int from = 0; from < length; from++)
        {
            word.CopyTo(cand);
            for (int to = from + 1; to < length && to - from < MaxCharDistance; to++)
            {
                (cand[to], cand[to - 1]) = (cand[to - 1], cand[to]);
                if (to - from < 2)
                {
                    continue;
                }

                Test(list, cand, compound);
            }
        }

        for (int from = length - 1; from >= 0; from--)
        {
            word.CopyTo(cand);
            for (int to = from - 1; to >= 0 && from - to < MaxCharDistance; to--)
            {
                (cand[to], cand[to + 1]) = (cand[to + 1], cand[to]);
                if (from - to < 2)
                {
                    continue;
                }

                Test(list, cand, compound);
            }
        }
    }

    private void BadChar(List<string> list, string word, bool compound)
    {
        if (_tryCharacters.Length == 0)
        {
            return;
        }

        Span<char> cand = stackalloc char[word.Length];
        word.CopyTo(cand);
        foreach (char tried in _tryCharacters)
        {
            for (int i = cand.Length - 1; i >= 0; i--)
            {
                char old = cand[i];
                if (old == tried)
                {
                    continue;
                }

                cand[i] = tried;
                Test(list, cand, compound);
                cand[i] = old;
            }
        }
    }

    // vacacation -> vacation
    private void DoubleTwoChars(List<string> list, string word, bool compound)
    {
        if (word.Length < 5)
        {
            return;
        }

        int state = 0;
        for (int i = 2; i < word.Length; i++)
        {
            if (word[i] == word[i - 2])
            {
                state++;
                if (state == 3)
                {
                    Test(list, string.Concat(word.AsSpan(0, i - 1), word.AsSpan(i + 1)), compound);
                    state = 0;
                }
            }
            else
            {
                state = 0;
            }
        }
    }

    // alot -> a lot: two words run together. A pair listed in the dictionary ("a lot") wins over everything.
    private bool TwoWords(List<string> list, string word, bool compound, bool good)
    {
        if (word.Length < 3)
        {
            return good;
        }

        bool dashes = _tryCharacters.Contains('a') || _tryCharacters.Contains('-');
        for (int split = 1; split < word.Length; split++)
        {
            string pair = string.Concat(word.AsSpan(0, split), " ", word.AsSpan(split));
            if (!compound && SuggestionCheck(pair, false))
            {
                if (!good)
                {
                    good = true;
                    list.Clear();
                }

                list.Insert(0, pair);
            }

            ReadOnlySpan<char> firstWord = word.AsSpan(0, split), secondWord = word.AsSpan(split);
            if (!SuggestionCheck(firstWord, compound) || !SuggestionCheck(secondWord, compound))
            {
                continue;
            }

            if (!_noSplitSuggestions && !list.Contains(pair) && list.Count < MaxSuggestionsInternal)
            {
                list.Add(pair);
            }

            if (dashes && secondWord.Length > 1 && firstWord.Length > 1)
            {
                string dashed = string.Concat(firstWord, "-", secondWord);
                if (!list.Contains(dashed) && list.Count < MaxSuggestionsInternal)
                {
                    list.Add(dashed);
                }
            }
        }

        return good;
    }

    // ---- n-grams ----

    // Words like the one written, when nothing nearer was found: the stems most like it by n-grams, their forms that
    // pass a threshold, those scored again by how much of the word they keep, and the best of those.
    private void NgramSuggest(List<string> list, string word, bool lowercase)
    {
        List<(int Score, int Stem)> roots = NearestStems(word, lowercase);
        List<(int Score, string Word)> guesses = Guesses(roots, word, GuessThreshold(word));
        List<(int Score, string Word)> scored = ScoreAgain(guesses, word);
        AddBest(list, scored);
    }

    // The hundred stems with the most n-grams in common with the word, but for those never suggested.
    private List<(int Score, int Stem)> NearestStems(string word, bool lowercase)
    {
        const int MaxRoots = 100;
        int length = word.Length;
        var roots = new List<(int Score, int Stem)>();
        int lowest = int.MinValue;
        for (int i = 0; i < _stemCount; i++)
        {
            if (_stems[i].FlagCount > 0
                && (Has(i, _forbidden) || Has(i, OnlyUpcase) || Has(i, _noSuggest) || Has(i, _onlyInCompound)))
            {
                continue;
            }

            ReadOnlySpan<char> stem = StemText(i);
            // as libhunspell: a lowercase typo is not offered proper nouns by likeness
            if (lowercase && char.IsUpper(stem[0]))
            {
                continue;
            }

            if (Math.Abs(stem.Length - length) > 4 && stem.Length < length)
            {
                continue;
            }

            int score = Ngram(3, word, stem, longerWorse: true, anyMismatch: false, weighted: false, lowering: false)
                + LeftCommon(word, stem);
            if (roots.Count < MaxRoots)
            {
                roots.Add((score, i));
                if (roots.Count == MaxRoots)
                {
                    lowest = MinScore(roots);
                }
            }
            else if (score > lowest)
            {
                int at = 0;
                for (int root = 1; root < roots.Count; root++)
                {
                    if (roots[root].Score < roots[at].Score)
                    {
                        at = root;
                    }
                }

                roots[at] = (score, i);
                lowest = MinScore(roots);
            }
        }

        return roots;
    }

    // A threshold from the word with every fourth letter blanked out.
    private static int GuessThreshold(string word)
    {
        int length = word.Length;
        int threshold = 0;
        Span<char> blanked = stackalloc char[length];
        for (int space = 1; space < 4; space++)
        {
            word.CopyTo(blanked);
            for (int index = space; index < length; index += 4)
            {
                blanked[index] = '*';
            }

            threshold += Ngram(length, word, blanked, false, anyMismatch: true, false, false);
        }

        return threshold / 3 - 1;
    }

    // The stems' forms scoring over the threshold, the best two hundred, best first.
    private List<(int Score, string Word)> Guesses(List<(int Score, int Stem)> roots, string word, int threshold)
    {
        const int MaxGuess = 200;
        int length = word.Length;
        var guesses = new List<(int Score, string Word)>();
        var forms = new List<string>();
        foreach (var (_, stem) in roots)
        {
            forms.Clear();
            ExpandForGuess(stem, word, forms);
            foreach (string form in forms)
            {
                int score = Ngram(length, word, form, false, anyMismatch: true, false, lowering: true)
                    + LeftCommon(word, form);
                if (score <= threshold)
                {
                    continue;
                }

                guesses.Add((score, form));
            }
        }

        guesses.Sort((first, second) => second.Score.CompareTo(first.Score));
        if (guesses.Count > MaxGuess)
        {
            guesses.RemoveRange(MaxGuess, guesses.Count - MaxGuess);
        }

        return guesses;
    }

    // Each guess scored by the letters it keeps in order, its length, its start, swapped letters and its bigrams, best
    // first; the word itself in other case scores 2000 and ends the list.
    private static List<(int Score, string Word)> ScoreAgain(List<(int Score, string Word)> guesses, string word)
    {
        int length = word.Length;
        var scored = new List<(int Score, string Word)>();
        foreach (var (_, guess) in guesses)
        {
            string lowerGuess = guess.ToLowerInvariant();
            int common = Lcs(word, lowerGuess);
            if (length == lowerGuess.Length && length == common)
            {
                scored.Add((2000, guess));
                break;
            }

            int bigrams = Ngram(2, word, lowerGuess, false, true, weighted: true, false)
                + Ngram(2, lowerGuess, word, false, true, weighted: true, false);
            int score = 2 * common - Math.Abs(length - guess.Length) + LeftCommon(word, lowerGuess)
                     + (CommonPositions(word, lowerGuess, out bool swap) ? 1 : 0) + (swap ? 10 : 0)
                     + Ngram(4, word, lowerGuess, false, true, false, false) + bigrams
                     + (bigrams < (length + guess.Length) ? -1000 : 0);
            scored.Add((score, guess));
        }

        scored.Sort((first, second) => second.Score.CompareTo(first.Score));
        return scored;
    }

    // The best guesses that are words and not already in the list, as many as the dictionary allows: only the
    // excellent ones if there are any, and only the best if none is like the word.
    private void AddBest(List<string> list, List<(int Score, string Word)> scored)
    {
        int oldCount = list.Count;
        bool same = false;
        foreach (var (score, guess) in scored)
        {
            if (list.Count >= oldCount + _maxNgramSuggestions || list.Count >= MaxSuggestionsInternal)
            {
                break;
            }

            if (same && score <= 1000)
            {
                continue;
            }

            if (score > 1000)
            {
                same = true;
            }
            else if (score < -100)
            {
                same = true;
                if (list.Count > oldCount)
                {
                    continue;
                }
            }

            bool unique = true;
            foreach (string prev in list)
            {
                if (guess.Contains(prev, StringComparison.Ordinal) || !Check(guess))
                {
                    unique = false;
                    break;
                }
            }

            if (unique)
            {
                list.Add(guess);
            }
        }
    }

    private static int MinScore(List<(int Score, int Stem)> roots)
    {
        int lowest = int.MaxValue;
        foreach (var root in roots)
        {
            lowest = Math.Min(lowest, root.Score);
        }

        return lowest;
    }

    // The stem and its affixed forms that could match the bad word's ends.
    private void ExpandForGuess(int stem, string bad, List<string> forms)
    {
        string root = StemText(stem).ToString();
        if (!Has(stem, _needAffix))
        {
            forms.Add(root);
        }

        foreach (Affix suffix in _suffixes)
        {
            if (!Has(stem, suffix.Flag)
                || (suffix.Append.Length > 0
                    && !(bad.Length > suffix.Append.Length && bad.EndsWith(suffix.Append, StringComparison.Ordinal))))
            {
                continue;
            }

            string? form = ApplySuffix(suffix, root);
            if (form == null || suffix.ContHas(_needAffix) || suffix.ContHas(_onlyInCompound))
            {
                continue;
            }

            forms.Add(form);
            if (!suffix.Cross)
            {
                continue;
            }

            foreach (Affix prefix in _prefixes)
            {
                if (!prefix.Cross || !Has(stem, prefix.Flag))
                {
                    continue;
                }

                if (prefix.Append.Length > 0
                    && !(bad.Length > prefix.Append.Length && bad.StartsWith(prefix.Append, StringComparison.Ordinal)))
                {
                    continue;
                }

                string? pf = ApplyPrefix(prefix, form);
                if (pf != null)
                {
                    forms.Add(pf);
                }
            }
        }

        foreach (Affix prefix in _prefixes)
        {
            if (!Has(stem, prefix.Flag)
                || (prefix.Append.Length > 0
                    && !(bad.Length > prefix.Append.Length && bad.StartsWith(prefix.Append, StringComparison.Ordinal))))
            {
                continue;
            }

            string? form = ApplyPrefix(prefix, root);
            if (form != null && !prefix.ContHas(_needAffix))
            {
                forms.Add(form);
            }
        }
    }

    private static string? ApplySuffix(Affix affix, string root)
    {
        if (root.Length < affix.Strip.Length
            || (affix.Strip.Length > 0 && !root.EndsWith(affix.Strip, StringComparison.Ordinal)))
        {
            return null;
        }

        if (!SuffixCondition(affix, root))
        {
            return null;
        }

        string applied = root[..^affix.Strip.Length] + affix.Append;
        return applied.Length == 0 ? null : applied;
    }

    private static string? ApplyPrefix(Affix affix, string root)
    {
        if (root.Length < affix.Strip.Length
            || (affix.Strip.Length > 0 && !root.StartsWith(affix.Strip, StringComparison.Ordinal)))
        {
            return null;
        }

        if (!PrefixCondition(affix, root))
        {
            return null;
        }

        string applied = affix.Append + root[affix.Strip.Length..];
        return applied.Length == 0 ? null : applied;
    }

    /// <summary>Every form a stem makes with its affixes (for tests: the reader must accept them all).</summary>
    internal void Expand(int stem, List<string> forms)
    {
        string root = StemText(stem).ToString();
        if (_stems[stem].FlagCount == 0
            || !(Has(stem, _needAffix) || Has(stem, _onlyInCompound) || Has(stem, OnlyUpcase) || Has(stem, _forbidden)))
        {
            forms.Add(root);
        }

        if (Has(stem, _forbidden) || Has(stem, _onlyInCompound) || Has(stem, OnlyUpcase))
        {
            return;
        }

        foreach (Affix suffix in _suffixes)
        {
            if (!Has(stem, suffix.Flag) || suffix.ContHas(_onlyInCompound))
            {
                continue;
            }

            string? form = ApplySuffix(suffix, root);
            if (form == null)
            {
                continue;
            }

            if (!suffix.ContHas(_needAffix))
            {
                forms.Add(form);
            }

            foreach (Affix secondSuffix in _suffixes)
            {
                if (!suffix.ContHas(secondSuffix.Flag) || secondSuffix.ContHas(_onlyInCompound))
                {
                    continue;
                }

                string? f2 = ApplySuffix(secondSuffix, form);
                if (f2 != null)
                {
                    forms.Add(f2);
                }
            }

            if (!suffix.Cross)
            {
                continue;
            }

            foreach (Affix prefix in _prefixes)
            {
                if (!prefix.Cross
                    || !(Has(stem, prefix.Flag) || suffix.ContHas(prefix.Flag))
                    || prefix.ContHas(_onlyInCompound))
                {
                    continue;
                }

                string? pf = ApplyPrefix(prefix, form);
                if (pf != null)
                {
                    forms.Add(pf);
                }
            }
        }

        foreach (Affix prefix in _prefixes)
        {
            if (!Has(stem, prefix.Flag) || prefix.ContHas(_needAffix) || prefix.ContHas(_onlyInCompound))
            {
                continue;
            }

            string? form = ApplyPrefix(prefix, root);
            if (form != null)
            {
                forms.Add(form);
            }
        }
    }

    private static int Ngram(int gramSize, ReadOnlySpan<char> s1, ReadOnlySpan<char> s2, bool longerWorse,
        bool anyMismatch, bool weighted, bool lowering)
    {
        int l1 = s1.Length, l2 = s2.Length;
        if (l2 == 0)
        {
            return 0;
        }

        Span<char> lowered = stackalloc char[l2];
        if (lowering)
        {
            ToLower(s2, lowered);
        }
        else
        {
            s2.CopyTo(lowered);
        }

        int score = 0;
        for (int j = 1; j <= gramSize; j++)
        {
            int matches = 0;
            for (int i = 0; i <= l1 - j; i++)
            {
                if (lowered.IndexOf(s1.Slice(i, j)) >= 0)
                {
                    matches++;
                }
                else if (weighted)
                {
                    matches--;
                    if (i == 0 || i == l1 - j)
                    {
                        matches--;
                    }
                }
            }

            score += matches;
            if (matches < 2 && !weighted)
            {
                break;
            }
        }

        int pen = 0;
        if (longerWorse)
        {
            pen = l2 - l1 - 2;
        }

        if (anyMismatch)
        {
            pen = Math.Abs(l2 - l1) - 2;
        }

        return score - (pen > 0 ? pen : 0);
    }

    private static int LeftCommon(ReadOnlySpan<char> s1, ReadOnlySpan<char> s2)
    {
        if (s1.IsEmpty || s2.IsEmpty)
        {
            return 0;
        }

        if (s1[0] != s2[0] && s1[0] != char.ToLowerInvariant(s2[0]))
        {
            return 0;
        }

        int common = 1;
        while (common < s1.Length && common < s2.Length && s1[common] == s2[common])
        {
            common++;
        }

        return common;
    }

    private static bool CommonPositions(ReadOnlySpan<char> s1, ReadOnlySpan<char> s2, out bool swap)
    {
        int common = 0, diff = 0, d1 = -1, d2 = -1;
        int len = Math.Min(s1.Length, s2.Length);
        for (int i = 0; i < len; i++)
        {
            if (s1[i] == s2[i])
            {
                common++;
            }
            else
            {
                if (diff == 0)
                {
                    d1 = i;
                }
                else if (diff == 1)
                {
                    d2 = i;
                }

                diff++;
            }
        }

        swap = s1.Length == s2.Length && diff == 2 && s1[d1] == s2[d2] && s1[d2] == s2[d1];
        return common > 0;
    }

    private static int Lcs(ReadOnlySpan<char> first, ReadOnlySpan<char> second)
    {
        Span<int> prev = stackalloc int[second.Length + 1], cur = stackalloc int[second.Length + 1];
        for (int i = 1; i <= first.Length; i++)
        {
            for (int j = 1; j <= second.Length; j++)
            {
                cur[j] = first[i - 1] == second[j - 1] ? prev[j - 1] + 1 : Math.Max(prev[j], cur[j - 1]);
            }

            cur.CopyTo(prev);
        }

        return prev[second.Length];
    }
}
