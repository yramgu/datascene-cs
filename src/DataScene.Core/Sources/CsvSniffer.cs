using System.Text.RegularExpressions;

namespace DataScene.Core.Sources;

/// <summary>
/// The delimiter guess of Python's csv.Sniffer().sniff(sample, delimiters=",;\t|"), ported step by step so that a
/// file gets the same delimiter in both apps. Falls back to "," when no delimiter can be determined.
/// </summary>
public static class CsvSniffer
{
    public const string Candidates = ",;\t|";
    private static readonly char[] Preferred = [',', '\t', ';', ' ', ':'];

    private static readonly Regex[] QuoteRegexes =
    [
        new("""(?<delim>[^\w\n"'])(?<space> ?)(?<quote>["']).*?\k<quote>\k<delim>""", RegexOptions.Singleline | RegexOptions.Multiline),
        new("""(?:^|\n)(?<quote>["']).*?\k<quote>(?<delim>[^\w\n"'])(?<space> ?)""", RegexOptions.Singleline | RegexOptions.Multiline),
        new("""(?<delim>[^\w\n"'])(?<space> ?)(?<quote>["']).*?\k<quote>(?:$|\n)""", RegexOptions.Singleline | RegexOptions.Multiline),
        new("""(?:^|\n)(?<quote>["']).*?\k<quote>(?:$|\n)""", RegexOptions.Singleline | RegexOptions.Multiline),
    ];

    public static char Sniff(string sample, string delimiters = Candidates)
    {
        var d = GuessQuoteAndDelimiter(sample, delimiters);
        if (d is null) d = GuessDelimiter(sample, delimiters);
        return d ?? ',';
    }

    private static char? GuessQuoteAndDelimiter(string data, string delimiters)
    {
        MatchCollection? matches = null;
        var hasDelim = false;
        foreach (var (re, i) in QuoteRegexes.Select((r, i) => (r, i)))
        {
            matches = re.Matches(data);
            if (matches.Count > 0)
            {
                hasDelim = i < 3;
                break;
            }
        }
        if (matches is null || matches.Count == 0 || !hasDelim) return null;

        var delims = new Dictionary<char, int>();
        var order = new List<char>();
        foreach (Match m in matches)
        {
            var g = m.Groups["delim"].Value;
            if (g.Length == 0 || !delimiters.Contains(g[0])) continue;
            if (!delims.ContainsKey(g[0])) order.Add(g[0]);
            delims[g[0]] = delims.GetValueOrDefault(g[0]) + 1;
        }
        if (delims.Count == 0) return null;
        // max() keeps the first of equal counts, in insertion order.
        var best = order[0];
        foreach (var c in order)
        {
            if (delims[c] > delims[best]) best = c;
        }
        return best == '\n' ? null : best;
    }

    private static char? GuessDelimiter(string sample, string delimiters)
    {
        var data = sample.Split('\n').Where(l => l.Length > 0).ToList();
        var chunkLength = Math.Min(10, data.Count);
        var iteration = 0;
        // char → (frequency in a line → number of lines), both in insertion order as Python dicts.
        var charFrequency = new Dictionary<char, List<(int Freq, int Count)>>();
        var charOrder = new List<char>();
        var modes = new Dictionary<char, (int Freq, int Count)>();
        var modeOrder = new List<char>();
        var delims = new Dictionary<char, (int Freq, int Count)>();
        int start = 0, end = chunkLength;
        while (start < data.Count)
        {
            iteration++;
            foreach (var line in data.Skip(start).Take(end - start))
            {
                for (var ch = (char)0; ch < 127; ch++)
                {
                    if (!charFrequency.TryGetValue(ch, out var meta))
                    {
                        meta = [];
                        charFrequency[ch] = meta;
                        charOrder.Add(ch);
                    }
                    var freq = line.Count(x => x == ch);
                    var k = meta.FindIndex(m => m.Freq == freq);
                    if (k >= 0) meta[k] = (freq, meta[k].Count + 1);
                    else meta.Add((freq, 1));
                }
            }
            foreach (var ch in charOrder)
            {
                var items = charFrequency[ch];
                if (items.Count == 1 && items[0].Freq == 0) continue;
                (int, int) mode;
                if (items.Count > 1)
                {
                    var best = items[0];
                    foreach (var it in items)
                    {
                        if (it.Count > best.Count) best = it;
                    }
                    var rest = items.Where(it => it != best).Sum(it => it.Count);
                    // Python removes only the first equal item; equal (freq, count) pairs cannot repeat here.
                    mode = (best.Freq, best.Count - rest);
                }
                else
                {
                    mode = items[0];
                }
                if (!modes.ContainsKey(ch)) modeOrder.Add(ch);
                modes[ch] = mode;
            }
            var total = (double)Math.Min(chunkLength * iteration, data.Count);
            var consistency = 1.0;
            const double threshold = 0.9;
            while (delims.Count == 0 && consistency >= threshold)
            {
                foreach (var ch in modeOrder)
                {
                    var v = modes[ch];
                    if (v.Freq > 0 && v.Count > 0 && v.Count / total >= consistency && delimiters.Contains(ch))
                        delims[ch] = v;
                }
                consistency -= 0.01;
            }
            if (delims.Count == 1) return delims.Keys.First();
            start = end;
            end += chunkLength;
        }
        if (delims.Count == 0) return null;
        if (delims.Count > 1)
        {
            foreach (var d in Preferred)
            {
                if (delims.ContainsKey(d)) return d;
            }
        }
        // Sort by (value, key) and take the largest.
        return delims.OrderBy(kv => kv.Value.Freq).ThenBy(kv => kv.Value.Count).ThenBy(kv => kv.Key).Last().Key;
    }
}
