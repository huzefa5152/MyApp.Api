using System.Text.RegularExpressions;

namespace MyApp.Api.Helpers
{
    /// <summary>
    /// Whether two product names describe the same goods (2026-12-08). One rule
    /// for the GD import's "same item or a new one?" default and for the split
    /// tool's "which lines are one product?" grouping, so the two never disagree.
    ///
    /// Word overlap (Jaccard) after dropping filler words, with plurals and
    /// spelling slips folded: "INDUSTRIAL RUBBER CONVEYOR BELT" and "ASSORTED
    /// CONVEYOR BELT" are one product (0.50); "ROTARY SELECTOR SWITCH" and
    /// "VOLTAGE RECTIFIER" are not (0). <see cref="Threshold"/> was set against
    /// every New Arrivals GD line on the importer installation: below it sat the
    /// lines that had been added to an unrelated item.
    /// </summary>
    public static class ProductNameMatch
    {
        public const double Threshold = 0.3;

        // "M/O" (made of), "B/O" (battery operated) and connecting words carry no
        // product; "ASSORTED" is how an item name says it covers many.
        private static readonly HashSet<string> Filler = new(StringComparer.Ordinal)
        {
            "MO", "BO", "CO", "AND", "OF", "WITH", "MADE", "FOR", "IN", "THE", "ASSORTED", "SET",
        };

        /// <summary>Alike enough (<see cref="Threshold"/>) AND sharing two
        /// words, or one name being wholly inside the other: one shared head
        /// noun is not a product ("BALL VALVE" / "GATE VALVE"), while
        /// "COMBINATION PLIER" / "PLIER" is.</summary>
        public static bool SameProduct(string? a, string? b)
        {
            var (shared, x, y) = Measure(a, b);
            return shared > 0 && (double)shared / (x + y - shared) >= Threshold
                && (shared >= 2 || shared == Math.Min(x, y));
        }

        /// <summary>The product each name belongs to, as a group number per
        /// input: a name joins the first group whose first name is the same
        /// product, else starts a new one. A blank name is group -1 (unknown).
        /// </summary>
        public static int[] Group(IReadOnlyList<string?> names)
        {
            var heads = new List<string>();
            var result = new int[names.Count];
            for (int i = 0; i < names.Count; i++)
            {
                var n = (names[i] ?? "").Trim();
                if (n.Length == 0) { result[i] = -1; continue; }
                var g = heads.FindIndex(h => SameProduct(h, n));
                if (g < 0) { heads.Add(n); g = heads.Count - 1; }
                result[i] = g;
            }
            return result;
        }

        /// <summary>Whether a line's description fits the item it was put on,
        /// and if not, the other item whose goods it names best. An item's
        /// names are its own name plus the products on its lots and GD lines.
        /// A description that names no item's goods is not judged (null).
        /// </summary>
        public static (bool FitsChosen, int? BetterItemId, string? BetterName) BestItem(
            string? description, int chosenItemId, IReadOnlyDictionary<int, List<string>> namesByItem)
        {
            if (string.IsNullOrWhiteSpace(description)) return (true, null, null);
            if (namesByItem.TryGetValue(chosenItemId, out var own) && own.Any(n => SameProduct(description, n)))
                return (true, null, null);
            var best = namesByItem.Where(kv => kv.Key != chosenItemId)
                .SelectMany(kv => kv.Value.Where(n => SameProduct(description, n))
                    .Select(n => (Id: kv.Key, Name: n, Score: Similarity(description, n))))
                .OrderByDescending(x => x.Score).ThenBy(x => x.Id)
                .FirstOrDefault();
            return best.Name == null ? (false, null, null) : (false, best.Id, best.Name);
        }

        /// <summary>0 (nothing shared) to 1 (the same words).</summary>
        public static double Similarity(string? a, string? b)
        {
            var (shared, x, y) = Measure(a, b);
            return shared == 0 ? 0 : (double)shared / (x + y - shared);
        }

        /// <summary>Words the two names share, and each name's word count.</summary>
        private static (int Shared, int X, int Y) Measure(string? a, string? b)
        {
            var x = Words(a);
            var y = Words(b);
            var used = new HashSet<int>();
            var shared = 0;
            foreach (var w in x)
                for (int j = 0; j < y.Count; j++)
                    if (!used.Contains(j) && Alike(w, y[j])) { used.Add(j); shared++; break; }
            return (shared, x.Count, y.Count);
        }

        // "M/O" and "B/O" become one word; so does a lone letter in front of a
        // word ("V-BELT", "V BELT" -> "VBELT"), or a V-belt reads as any belt.
        // Not after a dot: "S.S VACUUM" is stainless steel, not "SVACUUM".
        private static List<string> Words(string? s) => Regex
            .Split(Regex.Replace(Regex.Replace((s ?? "").ToUpperInvariant(), @"\b([A-Z])/([A-Z])\b", "$1$2"),
                @"(?<![.\w])([A-Z])[-\s]+(?=[A-Z]{2})", "$1"), "[^A-Z0-9]+")
            .Where(w => w.Length >= 2 && !Filler.Contains(w))
            .Select(w => w.Length > 3 && w.EndsWith('S') ? w[..^1] : w)
            .Distinct()
            .ToList();

        // A suffix or a slip: a shared start of 5+ letters covering 70% of the
        // shorter word ("STRAIGHTENER" / "STRAIGHTNER", "MASSAGE" / "MASSAGER"),
        // or one letter added, dropped or changed in a word of 5+ letters
        // ("CHATON" / "CHATTON", "VACUUM" / "VACCUM").
        private static bool Alike(string a, string b)
        {
            if (a == b) return true;
            var n = 0;
            while (n < a.Length && n < b.Length && a[n] == b[n]) n++;
            if (n >= 5 && n >= 0.7 * Math.Min(a.Length, b.Length)) return true;
            return Math.Min(a.Length, b.Length) >= 5 && OneEditApart(a, b);
        }

        private static bool OneEditApart(string a, string b)
        {
            if (Math.Abs(a.Length - b.Length) > 1) return false;
            int i = 0, j = 0, edits = 0;
            while (i < a.Length && j < b.Length)
            {
                if (a[i] == b[j]) { i++; j++; continue; }
                if (++edits > 1) return false;
                if (a.Length > b.Length) i++;
                else if (b.Length > a.Length) j++;
                else { i++; j++; }
            }
            return edits + (a.Length - i) + (b.Length - j) <= 1;
        }
    }
}
