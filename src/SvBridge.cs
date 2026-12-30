using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Threading;
using Playnite.SDK;
using Playnite.SDK.Models;

namespace PCaptr.Playnite
{
    /// <summary>
    /// Adds PCaptr media to ScreenshotsVisualizer's in-memory game entries, so every theme and plugin bound to SV
    /// shows it. Never saves SV data (playnite-plugin.md). Every SV member is found by name; any miss turns it off.
    /// </summary>
    public class SvBridge
    {
        static readonly ILogger logger = LogManager.GetLogger();
        static readonly Guid SvId = Guid.Parse("c6c8276f-91bf-48e5-a1d1-4bee0b493488");
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        readonly IPlayniteAPI api;
        readonly Thumbs thumbs;
        readonly ClipdClient clipd;
        readonly Action trashed;
        readonly DispatcherTimer debounce;
        object db;
        Type shotType;
        HashSet<string> extensions;
        Snapshot snap = Snapshot.Empty;
        bool on, attached;
        readonly Dictionary<Guid, List<object>> ours = new Dictionary<Guid, List<object>>();
        readonly Dictionary<object, ApiItem> itemOf = new Dictionary<object, ApiItem>();

        /// <param name="trashed">Runs after an item went to PCaptr's trash from SV.</param>
        public SvBridge(IPlayniteAPI api, Thumbs thumbs, ClipdClient clipd, Action trashed)
        {
            this.api = api;
            this.thumbs = thumbs;
            this.clipd = clipd;
            this.trashed = trashed;
            debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            debounce.Tick += (s, e) => { debounce.Stop(); Sync(); };
        }

        /// <summary>Why the bridge is off, for Settings; null while it works.</summary>
        public string Problem { get; private set; } = "Waiting for ScreenshotsVisualizer";

        /// <summary>UI thread. Finds SV and waits for its database; harmless to call again.</summary>
        public void Enable(bool enable)
        {
            on = enable;
            if (!on) { Sync(); return; }
            if (attached) { Sync(); return; }
            var plugin = api.Addons.Plugins.FirstOrDefault(p => p.Id == SvId);
            if (plugin == null) { Problem = "ScreenshotsVisualizer isn't installed"; return; }
            try
            {
                db = plugin.GetType().GetProperty("PluginDatabase", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)?.GetValue(null)
                    ?? throw new MissingMemberException("PluginDatabase");
                shotType = plugin.GetType().Assembly.GetType("ScreenshotsVisualizer.Models.Screenshot") ?? throw new MissingMemberException("Models.Screenshot");
            }
            catch (Exception e) { Off(e); return; }
            WaitForLoad(0);
        }

        void WaitForLoad(int tries)
        {
            if (db.GetType().GetProperty("IsLoaded")?.GetValue(db) as bool? == false && tries < 60)
            {
                Later(TimeSpan.FromSeconds(2), () => WaitForLoad(tries + 1));
                return;
            }
            try
            {
                // Before any item is added: no PCaptr item in SV without the soft delete.
                SvDeleteGuard.Install(db.GetType(), shotType, OnSvDelete);
                Subscribe();
                extensions = Extensions();
                attached = true;
                Problem = null;
                logger.Info($"PCaptr: ScreenshotsVisualizer bridge on ({(extensions == null ? "all types" : string.Join(" ", extensions))})");
                Sync();
            }
            catch (Exception e) { Off(e); }
        }

        /// <summary>New data from clipd. Any thread.</summary>
        public void Update(Snapshot s)
        {
            snap = s ?? Snapshot.Empty;
            api.MainView.UIDispatcher.BeginInvoke(new Action(Sync));
        }

        /// <summary>Fetches clipd's thumbnails for one game's clips; SV has none without ffmpeg.</summary>
        public void FillThumbnails(Guid game)
        {
            if (!ours.TryGetValue(game, out var shots)) return;
            var todo = shots.Where(o => itemOf[o].IsClip && string.IsNullOrEmpty(Get(o, "Thumbnail") as string)).ToList();
            if (todo.Count == 0) return;
            Task.Run(async () =>
            {
                foreach (var o in todo)
                {
                    string path = null;
                    try { path = await thumbs.PathAsync(itemOf[o].Id).ConfigureAwait(false); }
                    catch (Exception e) { logger.Warn(e, "PCaptr thumbnail"); }
                    // The setter raises PropertyChanged, so a shown tile updates.
                    if (path != null) _ = api.MainView.UIDispatcher.BeginInvoke(new Action(() => Set(o, "Thumbnail", path)));
                }
            });
        }

        void Sync()
        {
            if (!attached) return;
            try
            {
                var context = db.GetType().GetProperty("GameContext")?.GetValue(db) as Game;
                foreach (var id in snap.ByGame.Keys.Concat(ours.Keys).Distinct().ToList())
                {
                    var want = on ? snap.For(id) : new List<ApiItem>();
                    if (SyncGame(id, want) && context?.Id == id)
                        db.GetType().GetMethod("SetThemesResources", new[] { typeof(Game) })?.Invoke(db, new object[] { context });
                }
                if (context != null) FillThumbnails(context.Id);
            }
            catch (Exception e) { Off(e); }
        }

        /// <summary>True when the game's items changed.</summary>
        bool SyncGame(Guid id, List<ApiItem> want)
        {
            var mine = ours.TryGetValue(id, out var m) ? m : new List<object>();
            want = want.Where(i => extensions == null || extensions.Contains(System.IO.Path.GetExtension(i.Path))).ToList();
            var entry = Call("GetOnlyCache", id) ?? (want.Count > 0 ? Call("Get", id, false, false) : null);
            if (entry == null) return false;
            var itemsProp = entry.GetType().GetProperty("Items") ?? throw new MissingMemberException("Items");
            var current = ((IEnumerable)itemsProp.GetValue(entry)).Cast<object>().ToList();
            // Unchanged: ours are all still there (no SV refresh since) and name the same files.
            if (mine.All(current.Contains) && mine.Select(o => itemOf[o].Path).SequenceEqual(want.Select(i => i.Path))) return false;

            var byPath = mine.ToDictionary(o => itemOf[o].Path, StringComparer.OrdinalIgnoreCase);
            // The same file and content keeps its object, and with it a fetched thumbnail.
            var fresh = want.Select(i => byPath.TryGetValue(i.Path, out var o) && itemOf[o].Id == i.Id ? Reuse(o, i) : New(id, i)).ToList();
            var merged = Library.Merge(current, mine, fresh, o => Get(o, "FileName") as string, UncRoot);
            // Assigning (not adding) makes SV recompute HasData and Count.
            itemsProp.SetValue(entry, ListOf(merged));

            foreach (var o in mine.Except(fresh)) itemOf.Remove(o);
            var kept = fresh.Where(merged.Contains).ToList();
            foreach (var o in fresh.Except(kept)) itemOf.Remove(o);
            if (kept.Count > 0) ours[id] = kept;
            else ours.Remove(id);
            return true;
        }

        /// <summary>SV is about to delete <paramref name="shot"/> (UI thread). True: it is PCaptr's, SV must not touch it.</summary>
        bool OnSvDelete(Guid game, object shot)
        {
            var item = itemOf.TryGetValue(shot, out var i) ? i : Library.Owner(Get(shot, "FileName") as string, snap, itemOf.Values, UncRoot);
            if (item == null) return false;
            // Task.Run: clipd answers fast, and no UI-thread continuation can deadlock this wait.
            var r = Task.Run(() => clipd.SendAsync<object>(HttpMethod.Delete, ClipdRoutes.Item(item), null)).GetAwaiter().GetResult();
            if (!r.Ok)
            {
                var why = r.Result == SendResult.NotRunning ? "PCaptr isn't running" : r.Message;
                api.Dialogs.ShowErrorMessage($"Couldn't move it to PCaptr's trash: {why}. Nothing was deleted.", "PCaptr");
                return true;
            }
            logger.Info($"PCaptr: {item.Id} moved to PCaptr's trash from ScreenshotsVisualizer");
            snap = snap.Without(item);
            // SV's own copy of the file, if it scans a PCaptr folder; in memory only, like ours.
            var entry = Call("GetOnlyCache", game);
            if (entry != null)
            {
                var itemsProp = entry.GetType().GetProperty("Items");
                var current = ((IEnumerable)itemsProp.GetValue(entry)).Cast<object>();
                itemsProp.SetValue(entry, ListOf(current.Where(o => itemOf.ContainsKey(o) || !Library.SamePath(Get(o, "FileName") as string, item.Path, UncRoot)).ToList()));
            }
            Sync();
            trashed?.Invoke();
            return true;
        }

        [System.Runtime.InteropServices.DllImport("mpr.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int WNetGetConnection(string localName, System.Text.StringBuilder remoteName, ref int length);

        static readonly Dictionary<string, string> uncRoots = new Dictionary<string, string>();

        /// <summary>`Z:` → `\\nas\share` when Z: is a mapped share, else null (plain spelling). Found roots are cached.</summary>
        internal static string UncRoot(string drive)
        {
            lock (uncRoots)
            {
                if (uncRoots.TryGetValue(drive, out var root)) return root;
                var sb = new System.Text.StringBuilder(512);
                var len = sb.Capacity;
                // 1201: a remembered mapping that is disconnected right now; the name is still filled in.
                try { var rc = WNetGetConnection(drive, sb, ref len); root = rc == 0 || rc == 1201 ? sb.ToString() : null; }
                catch (Exception e) { logger.Warn($"PCaptr: no UNC root for {drive}: {e.Message}"); }
                if (!string.IsNullOrEmpty(root)) uncRoots[drive] = root;
                return root;
            }
        }

        IList ListOf(IEnumerable<object> items)
        {
            var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(shotType));
            foreach (var o in items) list.Add(o);
            return list;
        }

        object Reuse(object o, ApiItem item)
        {
            itemOf[o] = item;
            return o;
        }

        object New(Guid game, ApiItem item)
        {
            var o = Activator.CreateInstance(shotType);
            Set(o, "FileName", item.Path);
            Set(o, "Modifed", item.Date == DateTime.MinValue ? DateTime.Now : item.Date);
            Set(o, "GameId", game);
            if (item.DurationS is double d) Set(o, "Duration", TimeSpan.FromSeconds(d));
            itemOf[o] = item;
            return o;
        }

        void Subscribe()
        {
            // Renamed in 2026: DatabaseItemUpdated on the database, before that Database.ItemUpdated.
            object source = db;
            var ev = db.GetType().GetEvent("DatabaseItemUpdated");
            if (ev == null)
            {
                source = db.GetType().GetProperty("Database", Any)?.GetValue(db);
                ev = source?.GetType().GetEvent("ItemUpdated");
            }
            if (ev == null)
            {
                logger.Warn("PCaptr: no ScreenshotsVisualizer update event; PCaptr items come back on the next clipd refresh only");
                return;
            }
            var handler = Delegate.CreateDelegate(ev.EventHandlerType, this, typeof(SvBridge).GetMethod(nameof(OnSvUpdated), Any));
            ev.AddEventHandler(source, handler);
        }

        // SV rebuilt an entry (a refresh), dropping ours. Raised on any thread.
        void OnSvUpdated(object sender, EventArgs e) =>
            api.MainView.UIDispatcher.BeginInvoke(new Action(() => { debounce.Stop(); debounce.Start(); }));

        /// <summary>The file types SV is set to show; null (all) when this SV version doesn't say.</summary>
        HashSet<string> Extensions()
        {
            try
            {
                var catalog = shotType.Assembly.GetType("ScreenshotsVisualizer.Models.SsvMediaFormatCatalog");
                var settings = db.GetType().GetProperty("PluginSettings")?.GetValue(db);
                var found = catalog?.GetMethod("GetEnabledScanExtensions", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, new[] { settings }) as IEnumerable<string>;
                return found == null ? null : new HashSet<string>(found, StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception e)
            {
                logger.Warn(e, "PCaptr: could not read ScreenshotsVisualizer's file types");
                return null;
            }
        }

        object Call(string name, params object[] args) =>
            (db.GetType().GetMethod(name, args.Select(a => a.GetType()).ToArray()) ?? throw new MissingMethodException(name)).Invoke(db, args);

        static object Get(object o, string prop) => o.GetType().GetProperty(prop)?.GetValue(o);

        static void Set(object o, string prop, object value) =>
            (o.GetType().GetProperty(prop) ?? throw new MissingMemberException(prop)).SetValue(o, value);

        void Off(Exception e)
        {
            attached = false;
            Problem = "This ScreenshotsVisualizer version isn't supported";
            logger.Warn($"PCaptr: ScreenshotsVisualizer bridge off: {e.GetBaseException().Message}");
        }

        void Later(TimeSpan after, Action run)
        {
            var t = new DispatcherTimer { Interval = after };
            t.Tick += (s, e) => { t.Stop(); run(); };
            t.Start();
        }
    }
}
