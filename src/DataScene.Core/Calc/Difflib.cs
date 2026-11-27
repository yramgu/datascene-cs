namespace DataScene.Core.Calc;

/// <summary>Python difflib.get_close_matches and the SequenceMatcher ratios it uses (no junk function).</summary>
internal static class Difflib
{
    public static List<string> GetCloseMatches(string word, IEnumerable<string> possibilities, int n = 1,
                                               double cutoff = 0.6)
    {
        var result = new List<(double Score, string X)>();
        foreach (var x in possibilities)
        {
            var m = new SequenceMatcher(x, word);
            if (m.RealQuickRatio() >= cutoff && m.QuickRatio() >= cutoff && m.Ratio() >= cutoff)
                result.Add((m.Ratio(), x));
        }
        // heapq.nlargest compares (score, x) tuples: ties go to the larger string.
        return result.OrderByDescending(r => r.Score).ThenByDescending(r => r.X, StringComparer.Ordinal)
                     .Take(n).Select(r => r.X).ToList();
    }

    private sealed class SequenceMatcher
    {
        private readonly string a;
        private readonly string b;
        private readonly Dictionary<char, List<int>> b2j = new();

        public SequenceMatcher(string a, string b)
        {
            this.a = a;
            this.b = b;
            for (var i = 0; i < b.Length; i++)
            {
                if (!b2j.TryGetValue(b[i], out var list)) b2j[b[i]] = list = [];
                list.Add(i);
            }
            // autojunk: popular elements are dropped only when len(b) >= 200.
            if (b.Length >= 200)
            {
                var ntest = b.Length / 100 + 1;
                foreach (var key in b2j.Where(kv => kv.Value.Count > ntest).Select(kv => kv.Key).ToList()) b2j.Remove(key);
            }
        }

        private (int I, int J, int K) FindLongestMatch(int alo, int ahi, int blo, int bhi)
        {
            int besti = alo, bestj = blo, bestsize = 0;
            var j2len = new Dictionary<int, int>();
            for (var i = alo; i < ahi; i++)
            {
                var newj2len = new Dictionary<int, int>();
                if (b2j.TryGetValue(a[i], out var js))
                {
                    foreach (var j in js)
                    {
                        if (j < blo) continue;
                        if (j >= bhi) break;
                        var k = (j2len.TryGetValue(j - 1, out var prev) ? prev : 0) + 1;
                        newj2len[j] = k;
                        if (k > bestsize)
                        {
                            besti = i - k + 1;
                            bestj = j - k + 1;
                            bestsize = k;
                        }
                    }
                }
                j2len = newj2len;
            }
            // Extend with "popular" elements equal on both sides (only relevant with autojunk).
            while (besti > alo && bestj > blo && !b2j.ContainsKey(b[bestj - 1]) && a[besti - 1] == b[bestj - 1])
            {
                besti--;
                bestj--;
                bestsize++;
            }
            while (besti + bestsize < ahi && bestj + bestsize < bhi && !b2j.ContainsKey(b[bestj + bestsize])
                   && a[besti + bestsize] == b[bestj + bestsize])
                bestsize++;
            return (besti, bestj, bestsize);
        }

        private int Matches()
        {
            var total = 0;
            var queue = new Stack<(int, int, int, int)>();
            queue.Push((0, a.Length, 0, b.Length));
            while (queue.Count > 0)
            {
                var (alo, ahi, blo, bhi) = queue.Pop();
                var (i, j, k) = FindLongestMatch(alo, ahi, blo, bhi);
                if (k == 0) continue;
                total += k;
                if (alo < i && blo < j) queue.Push((alo, i, blo, j));
                if (i + k < ahi && j + k < bhi) queue.Push((i + k, ahi, j + k, bhi));
            }
            return total;
        }

        private static double CalcRatio(int matches, int length) => length > 0 ? 2.0 * matches / length : 1.0;

        public double Ratio() => CalcRatio(Matches(), a.Length + b.Length);

        public double QuickRatio()
        {
            var avail = new Dictionary<char, int>();
            foreach (var c in b) avail[c] = avail.GetValueOrDefault(c) + 1;
            var matches = 0;
            foreach (var c in a)
            {
                var n = avail.GetValueOrDefault(c);
                avail[c] = n - 1;
                if (n > 0) matches++;
            }
            return CalcRatio(matches, a.Length + b.Length);
        }

        public double RealQuickRatio() => CalcRatio(Math.Min(a.Length, b.Length), a.Length + b.Length);
    }
}
