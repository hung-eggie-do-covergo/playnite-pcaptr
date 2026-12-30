using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace PCaptr.Playnite
{
    /// <summary>clipd's clips and screenshots, grouped by Playnite game. Built off the UI thread, then read-only.</summary>
    public class Snapshot
    {
        public static readonly Snapshot Empty = new Snapshot();

        public Dictionary<Guid, List<ApiItem>> ByGame = new Dictionary<Guid, List<ApiItem>>();
        public Dictionary<string, ApiItem> ByPath = new Dictionary<string, ApiItem>(StringComparer.OrdinalIgnoreCase);
        public List<ApiItem> All = new List<ApiItem>();
        public DateTime TakenAt;

        public List<ApiItem> For(Guid game) => ByGame.TryGetValue(game, out var items) ? items : new List<ApiItem>();

        /// <summary>A copy without one item: after it went to the trash, before clipd's next read.</summary>
        public Snapshot Without(ApiItem item)
        {
            var s = new Snapshot { TakenAt = TakenAt, All = All.Where(i => i != item).ToList() };
            foreach (var p in ByPath.Where(p => p.Value != item)) s.ByPath[p.Key] = p.Value;
            foreach (var g in ByGame)
            {
                var left = g.Value.Where(i => i != item).ToList();
                if (left.Count > 0) s.ByGame[g.Key] = left;
            }
            return s;
        }

        /// <summary>Two reads from clipd; null when it isn't reachable.</summary>
        public static async Task<Snapshot> LoadAsync(ClipdClient api, IEnumerable<KeyValuePair<Guid, string>> playniteGames)
        {
            var clips = await api.GetAsync<List<ApiItem>>(ClipdRoutes.Clips).ConfigureAwait(false);
            if (!clips.Ok) return null;
            var shots = await api.GetAsync<List<ApiItem>>(ClipdRoutes.Screenshots).ConfigureAwait(false);
            var items = (clips.Value ?? new List<ApiItem>()).Concat(shots.Ok ? shots.Value ?? new List<ApiItem>() : new List<ApiItem>());
            return Library.Build(items, playniteGames, DateTime.Now);
        }
    }

    public static class Library
    {
        /// <summary>clipd's name id (`game_id_of` in library.rs): lowercase, every non-alphanumeric code point a dash.</summary>
        public static string Slug(string name)
        {
            var s = (name ?? "").ToLowerInvariant();
            var sb = new StringBuilder(s.Length);
            for (var i = 0; i < s.Length; i++)
            {
                var pair = char.IsSurrogatePair(s, i);
                var cat = CharUnicodeInfo.GetUnicodeCategory(s, i);
                var alnum = cat <= UnicodeCategory.OtherLetter || (cat >= UnicodeCategory.DecimalDigitNumber && cat <= UnicodeCategory.OtherNumber);
                if (alnum) sb.Append(s, i, pair ? 2 : 1);
                else sb.Append('-');
                if (pair) i++;
            }
            return sb.ToString();
        }

        /// <summary>Groups available items under the Playnite games they belong to (see playnite-plugin.md, How).</summary>
        public static Snapshot Build(IEnumerable<ApiItem> items, IEnumerable<KeyValuePair<Guid, string>> playniteGames, DateTime takenAt)
        {
            var known = new HashSet<Guid>();
            var bySlug = new Dictionary<string, List<Guid>>();
            foreach (var g in playniteGames)
            {
                known.Add(g.Key);
                var slug = Slug(g.Value);
                if (!bySlug.TryGetValue(slug, out var ids)) bySlug[slug] = ids = new List<Guid>();
                ids.Add(g.Key);
            }

            var snap = new Snapshot { TakenAt = takenAt };
            foreach (var item in items.Where(i => i != null && !i.Missing && !string.IsNullOrEmpty(i.Path)).OrderByDescending(i => i.Date))
            {
                snap.All.Add(item);
                snap.ByPath[item.Path] = item;
                foreach (var game in GamesOf(item, known, bySlug))
                {
                    if (!snap.ByGame.TryGetValue(game, out var list)) snap.ByGame[game] = list = new List<ApiItem>();
                    list.Add(item);
                }
            }
            return snap;
        }

        static IEnumerable<Guid> GamesOf(ApiItem item, HashSet<Guid> known, Dictionary<string, List<Guid>> bySlug)
        {
            var id = item.GameId ?? "";
            if (id.StartsWith("playnite:") && Guid.TryParse(id.Substring(9), out var g) && known.Contains(g)) return new[] { g };
            // A Playnite id from another Playnite install, or none: the name decides.
            var slug = id.StartsWith("name:") ? id.Substring(5) : item.GameName != null ? Slug(item.GameName) : null;
            return slug != null && bySlug.TryGetValue(slug, out var ids) ? ids : Enumerable.Empty<Guid>();
        }

        /// <summary>The PCaptr item a file is, or null (not PCaptr's: SV's own delete may run).</summary>
        public static ApiItem Owner(string path, Snapshot snap, IEnumerable<ApiItem> shown, Func<string, string> uncRoot = null) =>
            string.IsNullOrEmpty(path) ? null : shown.Concat(snap.All).FirstOrDefault(i => SamePath(i.Path, path, uncRoot));

        public static bool SamePath(string a, string b, Func<string, string> uncRoot = null) =>
            a != null && b != null && string.Equals(Canonical(a, uncRoot), Canonical(b, uncRoot), StringComparison.OrdinalIgnoreCase);

        /// <summary>One spelling per file: `\\?\` dropped, a mapped drive (`Z:` → `\\nas\share`) as its UNC root,
        /// backslashes, no trailing separator. <paramref name="uncRoot"/> gives a drive's UNC root or null.</summary>
        public static string Canonical(string path, Func<string, string> uncRoot = null)
        {
            var p = path.Replace('/', '\\');
            if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) p = @"\\" + p.Substring(8);
            else if (p.StartsWith(@"\\?\")) p = p.Substring(4);
            if (uncRoot != null && p.Length >= 2 && p[1] == ':' && char.IsLetter(p[0]))
            {
                var root = uncRoot(p.Substring(0, 2).ToUpperInvariant());
                if (!string.IsNullOrEmpty(root)) p = root.TrimEnd('\\') + p.Substring(2);
            }
            return p.TrimEnd('\\');
        }

        /// <summary>SV's own items first, unchanged, then ours, minus paths SV already lists.</summary>
        public static List<T> Merge<T>(IEnumerable<T> current, ICollection<T> oldOurs, IEnumerable<T> newOurs, Func<T, string> path, Func<string, string> uncRoot = null) where T : class
        {
            var own = current.Where(i => !oldOurs.Contains(i)).ToList();
            // Canonical, so SV's Z:\ item and our \\server\share copy of the same file count once.
            var listed = new HashSet<string>(own.Select(path).Where(p => p != null).Select(p => Canonical(p, uncRoot)), StringComparer.OrdinalIgnoreCase);
            return own.Concat(newOurs.Where(i => path(i) == null || !listed.Contains(Canonical(path(i), uncRoot)))).ToList();
        }

        /// <summary>What Selene Core gets: each file once with the name of a Playnite game it belongs to, only the types
        /// Selene shows, newest first. <paramref name="nameOf"/> is null for a game no longer in Playnite.</summary>
        public static List<KeyValuePair<string, ApiItem>> ForSelene(Snapshot snap, Func<Guid, string> nameOf, ICollection<string> extensions)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var all = new List<KeyValuePair<string, ApiItem>>();
            foreach (var g in snap.ByGame)
            {
                var name = nameOf(g.Key);
                if (string.IsNullOrEmpty(name)) continue;
                foreach (var i in g.Value)
                    if (extensions.Contains(System.IO.Path.GetExtension(i.Path)) && seen.Add(i.Path)) all.Add(new KeyValuePair<string, ApiItem>(name, i));
            }
            return all.OrderByDescending(p => p.Value.Date).ToList();
        }

        /// <summary>Selene's captures with ours, newest first: Selene's entry for one of our files (any spelling) and
        /// for a file we showed before (<paramref name="drop"/>) gives way, so each file shows once, under clipd's game.</summary>
        public static List<T> MergeCaptures<T>(IEnumerable<T> selene, IEnumerable<string> drop, ICollection<T> ours, Func<T, string> path, Func<T, DateTime> when, int max, Func<string, string> uncRoot = null)
        {
            var gone = new HashSet<string>(drop.Concat(ours.Select(path)).Where(p => p != null).Select(p => Canonical(p, uncRoot)), StringComparer.OrdinalIgnoreCase);
            return selene.Where(c => path(c) == null || !gone.Contains(Canonical(path(c), uncRoot))).Concat(ours)
                .OrderByDescending(when).Take(max).ToList();
        }
    }
}
