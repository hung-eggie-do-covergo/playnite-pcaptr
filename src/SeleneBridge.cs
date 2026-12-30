using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Playnite.SDK;

namespace PCaptr.Playnite
{
    /// <summary>
    /// Adds PCaptr media to Selene Core's captures, which come from its own folder scan, not SV's live data.
    /// In memory only (playnite-plugin.md, Selene Core). Every member is checked by name and type; any miss turns it off.
    /// </summary>
    public class SeleneBridge
    {
        static readonly ILogger logger = LogManager.GetLogger();
        static readonly Guid SeleneId = Guid.Parse("cd424c29-97f4-4dd0-aa66-4d8e01cc8724");
        const BindingFlags Static = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        readonly IPlayniteAPI api;
        Type captureType;
        FieldInfo known, path, game, when, isVideo;
        HashSet<string> shows, videos;
        Snapshot snap = Snapshot.Empty;
        bool on, failed;
        // Replaced, never changed: Selene's scan reads it off the UI thread. Null while the bridge is off.
        volatile List<KeyValuePair<string, ApiItem>> shown;

        public SeleneBridge(IPlayniteAPI api) { this.api = api; }

        /// <summary>UI thread. Harmless to call again.</summary>
        public void Enable(bool enable)
        {
            on = enable;
            if (on && shown == null) Attach();
            Sync();
        }

        /// <summary>New data from clipd. Any thread.</summary>
        public void Update(Snapshot s)
        {
            snap = s ?? Snapshot.Empty;
            api.MainView.UIDispatcher.BeginInvoke(new Action(Sync));
        }

        void Attach()
        {
            var plugin = api.Addons.Plugins.FirstOrDefault(p => p.Id == SeleneId);
            if (plugin == null || failed) return;
            try
            {
                var screen = plugin.GetType().Assembly.GetType("Selene.CapturesScreen") ?? throw new MissingMemberException("CapturesScreen");
                captureType = screen.GetNestedType("Capture") ?? throw new MissingMemberException("Capture");
                path = Field(captureType, "Path", typeof(string), BindingFlags.Public | BindingFlags.Instance);
                game = Field(captureType, "Game", typeof(string), BindingFlags.Public | BindingFlags.Instance);
                when = Field(captureType, "When", typeof(DateTime), BindingFlags.Public | BindingFlags.Instance);
                isVideo = Field(captureType, "IsVideo", typeof(bool), BindingFlags.Public | BindingFlags.Instance);
                var listType = typeof(List<>).MakeGenericType(captureType);
                known = Field(screen, "Known", listType, Static);
                videos = new HashSet<string>((string[])Field(screen, "VideoExt", typeof(string[]), Static).GetValue(null), StringComparer.OrdinalIgnoreCase);
                shows = new HashSet<string>((string[])Field(screen, "ImageExt", typeof(string[]), Static).GetValue(null), StringComparer.OrdinalIgnoreCase);
                shows.UnionWith(videos);
                var scan = screen.GetMethod("Scan", Static, null, new[] { typeof(int) }, null);
                if (scan?.ReturnType != listType) throw new MissingMethodException("Scan");
                shown = new List<KeyValuePair<string, ApiItem>>();
                SeleneScanPatch.Install(scan, OnScan);
                logger.Info("PCaptr: Selene Core bridge on");
            }
            catch (Exception e) { Off(e); }
        }

        void Sync()
        {
            var before = shown;
            if (before == null) return;
            try
            {
                var want = on ? Library.ForSelene(snap, id => api.Database.Games.Get(id)?.Name, shows) : new List<KeyValuePair<string, ApiItem>>();
                if (want.Count == 0 && before.Count == 0) return;
                shown = want;
                // Known is what a game's details page reads; Selene replaces it on its next scan, which the patch also feeds.
                var current = ((IEnumerable)known.GetValue(null)).Cast<object>();
                known.SetValue(null, ListOf(Library.MergeCaptures(current, before.Select(p => p.Value.Path), Captures(want), Path, When, int.MaxValue, SvBridge.UncRoot)));
            }
            catch (Exception e) { Off(e); }
        }

        // Selene's scan just finished (any thread): its list gets ours, newest first, still at most max.
        void OnScan(IList list, int max)
        {
            var mine = shown;
            if (mine == null || mine.Count == 0) return;
            try
            {
                var merged = Library.MergeCaptures(list.Cast<object>(), Enumerable.Empty<string>(), Captures(mine), Path, When, max, SvBridge.UncRoot);
                list.Clear();
                foreach (var c in merged) list.Add(c);
            }
            catch (Exception e) { Off(e); }
        }

        // New objects per use: Selene may change a capture's Game after its scan.
        List<object> Captures(List<KeyValuePair<string, ApiItem>> items) => items.Select(p =>
        {
            var c = Activator.CreateInstance(captureType);
            path.SetValue(c, p.Value.Path);
            game.SetValue(c, p.Key);   // Selene matches a game's page by its name
            when.SetValue(c, p.Value.Date);
            isVideo.SetValue(c, videos.Contains(System.IO.Path.GetExtension(p.Value.Path)));
            return c;
        }).ToList();

        string Path(object c) => path.GetValue(c) as string;
        DateTime When(object c) => (DateTime)when.GetValue(c);

        IList ListOf(IEnumerable<object> items)
        {
            var list = (IList)Activator.CreateInstance(known.FieldType);
            foreach (var o in items) list.Add(o);
            return list;
        }

        static FieldInfo Field(Type t, string name, Type type, BindingFlags flags)
        {
            var f = t.GetField(name, flags);
            return f != null && f.FieldType == type ? f : throw new MissingFieldException(t.Name, name);
        }

        void Off(Exception e)
        {
            failed = true;
            shown = null;
            SeleneScanPatch.Disable();
            logger.Warn($"PCaptr: Selene Core bridge off: {e.GetBaseException().Message}");
        }
    }

    /// <summary>Harmony postfix on Selene's CapturesScreen.Scan. Kept apart so a missing 0Harmony.dll fails at Install.</summary>
    static class SeleneScanPatch
    {
        static readonly ILogger logger = LogManager.GetLogger();
        static Action<IList, int> handle;
        static bool patched;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Install(MethodInfo scan, Action<IList, int> handler)
        {
            handle = handler;
            if (patched) return;
            new Harmony("eggie.pcaptr.selene-captures").Patch(scan, postfix: new HarmonyMethod(typeof(SeleneScanPatch), nameof(Postfix)));
            patched = true;
        }

        public static void Disable() => handle = null;

        // __result is Selene's new List<Capture>, filled in place.
        static void Postfix(object __result, int __0)
        {
            try { if (__result is IList list) handle?.Invoke(list, __0); }
            catch (Exception e) { logger.Error(e, "PCaptr: Selene Core scan patch"); }
        }
    }
}
