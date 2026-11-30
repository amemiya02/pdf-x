namespace PdfX.Workspace.Commands;

/// <summary>
/// Case-insensitive fuzzy matcher for the command palette.
/// <para>Ranking tiers (highest first): exact &gt; prefix &gt; word-boundary (a substring starting a word, or a
/// camel-hump/acronym match such as "fw" → <b>F</b>it <b>W</b>idth) &gt; substring &gt; in-order subsequence.
/// Within a tier, consecutive and start-of-word matches earn bonuses; gaps, a late first match and long candidates
/// are penalised. A query with spaces matches each word independently ("tog side" → Toggle Sidebar).</para>
/// <para>CJK text works through the substring tiers; pinyin is not supported. The hot path does not allocate
/// (apart from growing the caller's <c>matchedIndices</c> list).</para>
/// </summary>
public static class FuzzyMatcher
{
    /// <summary>Base score of an exact (case-insensitive) match.</summary>
    public const int TierExact = 10_000;
    /// <summary>Base score of a prefix match.</summary>
    public const int TierPrefix = 8_000;
    /// <summary>Base score of a word-boundary or camel-hump match.</summary>
    public const int TierWordBoundary = 6_000;
    /// <summary>Base score of a substring match.</summary>
    public const int TierSubstring = 4_000;
    /// <summary>Base score of an in-order subsequence match.</summary>
    public const int TierSubsequence = 2_000;

    private const int MaxAdjust = 1_500;
    private const int StackLimit = 128;

    /// <summary>
    /// Matches <paramref name="query"/> against <paramref name="candidate"/>.
    /// </summary>
    /// <param name="query">User input; surrounding whitespace is ignored. An empty query matches everything with score 0.</param>
    /// <param name="candidate">Text to match.</param>
    /// <param name="score">Higher is better; only meaningful when the method returns true.</param>
    /// <param name="matchedIndices">If non-null, cleared and filled with the ascending indices of matched characters in
    /// <paramref name="candidate"/> (for highlight rendering).</param>
    public static bool TryMatch(ReadOnlySpan<char> query, string candidate, out int score, List<int>? matchedIndices)
    {
        matchedIndices?.Clear();
        score = 0;
        candidate ??= "";
        query = query.Trim();
        if (query.IsEmpty) return true;

        bool multiWord = query.ContainsAny(' ', '\t', '　');
        if (!multiWord)
            return MatchToken(query, candidate, allowFuzzy: true, out score, matchedIndices);

        // Whole query (with its spaces) as a contiguous match first: "zoom in" → "Zoom In" exact.
        if (MatchToken(query, candidate, allowFuzzy: false, out score, matchedIndices))
            return true;

        int total = 0;
        int tokens = 0;
        var rest = query;
        while (!rest.IsEmpty)
        {
            int sep = rest.IndexOfAny(' ', '\t', '　');
            var token = sep < 0 ? rest : rest[..sep];
            rest = sep < 0 ? default : rest[(sep + 1)..];
            if (token.IsEmpty) continue;
            if (!MatchToken(token, candidate, allowFuzzy: true, out int s, matchedIndices))
            {
                matchedIndices?.Clear();
                score = 0;
                return false;
            }
            total += s;
            tokens++;
        }
        score = tokens == 0 ? 0 : total / tokens; // keep multi-word scores on the same scale as single words
        if (matchedIndices is { Count: > 1 })
        {
            matchedIndices.Sort();
            int w = 1;
            for (int r = 1; r < matchedIndices.Count; r++)
                if (matchedIndices[r] != matchedIndices[w - 1]) matchedIndices[w++] = matchedIndices[r];
            matchedIndices.RemoveRange(w, matchedIndices.Count - w);
        }
        return true;
    }

    private static bool MatchToken(ReadOnlySpan<char> q, string candidate, bool allowFuzzy, out int score, List<int>? output)
    {
        score = 0;
        ReadOnlySpan<char> c = candidate;
        int m = q.Length, n = c.Length;
        if (m == 0) return true;
        if (m > n) return false;

        Span<int> idx = m <= StackLimit ? stackalloc int[StackLimit] : new int[m];
        idx = idx[..m];

        int tier;
        int start = -1, boundaryStart = -1;
        for (int s = 0; s + m <= n; s++)
        {
            if (!EqualsAt(q, c, s)) continue;
            if (start < 0) start = s;
            if (IsWordStart(c, s))
            {
                boundaryStart = s;
                break;
            }
        }

        if (start >= 0)
        {
            int s = boundaryStart >= 0 ? boundaryStart : start;
            tier = s == 0 ? (m == n ? TierExact : TierPrefix) : boundaryStart >= 0 ? TierWordBoundary : TierSubstring;
            for (int k = 0; k < m; k++) idx[k] = s + k;
        }
        else if (!allowFuzzy)
        {
            return false;
        }
        else
        {
            int budget = 4_000;
            if (n <= 512 && MatchHumps(q, c, 0, 0, idx, ref budget))
                tier = TierWordBoundary;
            else if (MatchSubsequence(q, c, idx))
                tier = TierSubsequence;
            else
                return false;
        }

        score = tier + Math.Clamp(Adjustment(c, idx, m), -MaxAdjust, MaxAdjust);
        if (output is not null)
            foreach (int i in idx) output.Add(i);
        return true;
    }

    private static int Adjustment(ReadOnlySpan<char> c, ReadOnlySpan<int> idx, int m)
    {
        int adj = 0;
        for (int k = 0; k < idx.Length; k++)
        {
            int i = idx[k];
            if (IsWordStart(c, i)) adj += k == 0 ? 12 : 8;
            if (k > 0)
            {
                int gap = idx[k] - idx[k - 1] - 1;
                adj += gap == 0 ? 6 : -(3 + Math.Min(gap, 15));
            }
        }
        if (idx[0] == 0) adj += 10;
        else adj -= Math.Min(idx[0], 30);
        adj -= Math.Min(c.Length - m, 80) / 2;
        return adj;
    }

    /// <summary>Each run of matched characters must begin at a word start ("tsb" → <b>T</b>oggle <b>S</b>ide<b>b</b>ar is not, "togsi" is).</summary>
    private static bool MatchHumps(ReadOnlySpan<char> q, ReadOnlySpan<char> c, int qi, int ci, Span<int> idx, ref int budget)
    {
        if (qi == q.Length) return true;
        for (int ws = ci; ws < c.Length; ws++)
        {
            if (--budget <= 0) return false;
            if (!IsWordStart(c, ws) || !CharEq(c[ws], q[qi])) continue;
            int run = 1;
            while (qi + run < q.Length && ws + run < c.Length && CharEq(c[ws + run], q[qi + run])) run++;
            for (int len = run; len >= 1; len--)
            {
                for (int k = 0; k < len; k++) idx[qi + k] = ws + k;
                if (MatchHumps(q, c, qi + len, ws + len, idx, ref budget)) return true;
            }
        }
        return false;
    }

    /// <summary>Greedy forward scan to find the earliest end, then a backward scan for the most compact window.</summary>
    private static bool MatchSubsequence(ReadOnlySpan<char> q, ReadOnlySpan<char> c, Span<int> idx)
    {
        int qi = 0, end = -1;
        for (int i = 0; i < c.Length && qi < q.Length; i++)
        {
            if (CharEq(c[i], q[qi]))
            {
                qi++;
                if (qi == q.Length) end = i;
            }
        }
        if (end < 0) return false;

        qi = q.Length - 1;
        for (int i = end; i >= 0 && qi >= 0; i--)
        {
            if (CharEq(c[i], q[qi])) idx[qi--] = i;
        }
        return qi < 0;
    }

    private static bool EqualsAt(ReadOnlySpan<char> q, ReadOnlySpan<char> c, int s)
    {
        for (int k = 0; k < q.Length; k++)
            if (!CharEq(c[s + k], q[k])) return false;
        return true;
    }

    private static bool CharEq(char a, char b) => a == b || char.ToLowerInvariant(a) == char.ToLowerInvariant(b);

    /// <summary>True at index 0, after a separator, at a lower→Upper transition and at a letter↔digit transition.</summary>
    public static bool IsWordStart(ReadOnlySpan<char> text, int index)
    {
        if (index <= 0) return true;
        char prev = text[index - 1], cur = text[index];
        if (!char.IsLetterOrDigit(cur)) return false;
        if (!char.IsLetterOrDigit(prev)) return true;
        if (char.IsLower(prev) && char.IsUpper(cur)) return true;
        return char.IsDigit(prev) != char.IsDigit(cur);
    }
}
