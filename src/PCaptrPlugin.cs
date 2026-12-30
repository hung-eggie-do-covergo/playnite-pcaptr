using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;

namespace PCaptr.Playnite
{
    public class PCaptrPlugin : GenericPlugin
    {
        static readonly ILogger logger = LogManager.GetLogger();

        /// <summary>Activates the app when clipd is down; registered by the MSIX package.</summary>
        const string ProtocolUri = "pcaptr://open";
        const uint AsfwAny = 0xFFFFFFFF;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(uint processId);

        readonly ClipdClient clipd;
        // Reads and share calls may take longer than the 2 s that game events allow.
        readonly ClipdClient api;
        readonly Thumbs thumbs;
        readonly SvBridge bridge;
        readonly SeleneBridge selene;
        readonly SettingsModel settings;
        Snapshot snap = Snapshot.Empty;
        int refreshing;

        public override Guid Id { get; } = Guid.Parse("64fe4db2-4221-4095-813c-369cc2d83759");

        /// <summary>For fullscreen themes: {PluginSettings Plugin=PCaptr, Path=OpenCommand}.</summary>
        public ThemeCommands Commands { get; }

        public PCaptrPlugin(IPlayniteAPI api) : base(api)
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            // Tests point the plugin at a test-mode clipd's lock file (playnite-plugin.md).
            var testLock = Environment.GetEnvironmentVariable("PCAPTR_CLIPD_LOCK");
            Func<LockResult> findLock = () => ClipdLock.Find(localAppData);
            if (!string.IsNullOrEmpty(testLock))
            {
                logger.Info($"PCaptr: using clipd lock file {testLock} (PCAPTR_CLIPD_LOCK)");
                findLock = () => ClipdLock.Read(testLock);
            }
            clipd = new ClipdClient(findLock, m => logger.Info(m));
            this.api = new ClipdClient(findLock, m => logger.Info(m), timeout: TimeSpan.FromSeconds(15));
            thumbs = new Thumbs(this.api, Path.Combine(GetPluginUserDataPath(), "thumbs"));
            bridge = new SvBridge(PlayniteApi, thumbs, this.api, Refresh);
            selene = new SeleneBridge(PlayniteApi);
            settings = new SettingsModel(this);
            Properties = new GenericPluginProperties { HasSettings = true };
            Commands = new ThemeCommands
            {
                OpenCommand = new RelayCommand<object>(_ => Open(null)),
                OpenGameCommand = new RelayCommand<object>(o => Open(o as Game)),
                SaveCommand = new RelayCommand<object>(o => Save(o as Game)),
                ShareCommand = new RelayCommand<object>(ShareFromTheme),
            };
            AddSettingsSupport(new AddSettingsSupportArgs { SourceName = "PCaptr", SettingsRoot = nameof(Commands) });
            // Here, not in OnApplicationStarted: class handlers run in the order they were added, and other plugins
            // (Fireshare Share) add theirs at start; ours declines anything that isn't PCaptr media.
            EventManager.RegisterClassHandler(typeof(Window), UIElement.KeyDownEvent, new KeyEventHandler(OnKeyDown));
        }

        public override ISettings GetSettings(bool firstRunSettings) => settings;

        public override UserControl GetSettingsView(bool firstRunSettings)
        {
            var box = new CheckBox { Content = "Show PCaptr clips and screenshots in ScreenshotsVisualizer and Selene", Margin = new Thickness(0, 0, 0, 10) };
            box.SetBinding(ToggleButton.IsCheckedProperty, new Binding(nameof(SettingsModel.ShowInScreenshotsVisualizer)));
            var note = new TextBlock
            {
                Text = bridge.Problem ?? "Themes and plugins that show ScreenshotsVisualizer media, and Selene's captures, show PCaptr's too. Nothing in their own files or settings changes.",
                TextWrapping = TextWrapping.Wrap, Opacity = 0.7,
            };
            return new UserControl { DataContext = settings, Content = new StackPanel { Margin = new Thickness(20), Children = { box, note } } };
        }

        internal void ApplySettings()
        {
            bridge.Enable(settings.ShowInScreenshotsVisualizer);
            selene.Enable(settings.ShowInScreenshotsVisualizer);
        }

        void Publish(Snapshot s)
        {
            bridge.Update(s);
            selene.Update(s);
        }

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            ApplySettings();
            Refresh();
        }

        public override void OnGameSelected(OnGameSelectedEventArgs args)
        {
            if (DateTime.Now - snap.TakenAt > TimeSpan.FromMinutes(2)) Refresh();
            if (args.NewValue?.Count == 1) bridge.FillThumbnails(args.NewValue[0].Id);
        }

        /// <summary>Reads clipd's library off the UI thread and hands it to ScreenshotsVisualizer.</summary>
        void Refresh()
        {
            if (Interlocked.Exchange(ref refreshing, 1) == 1) return;
            var games = GameList();
            Task.Run(async () =>
            {
                try
                {
                    var s = await Snapshot.LoadAsync(api, games).ConfigureAwait(false);
                    if (s == null) return;
                    snap = s;
                    Publish(s);
                }
                catch (Exception e) { logger.Error(e, "PCaptr refresh failed"); }
                finally { refreshing = 0; }
            });
        }

        List<KeyValuePair<Guid, string>> GameList() =>
            PlayniteApi.Database.Games.Select(g => new KeyValuePair<Guid, string>(g.Id, g.Name)).ToList();

        // Game events run on Playnite's UI thread: hand off at once and never wait for clipd.
        public override void OnGameStarted(OnGameStartedEventArgs args)
        {
            var body = Safe(() => Payloads.Started(Info(args.Game, args.SourceAction), args.StartedProcessId, Resolve));
            if (body != null) Fire(() => clipd.PostAsync(ClipdRoutes.GameStarted, body));
        }

        public override void OnGameStopped(OnGameStoppedEventArgs args)
        {
            var body = Safe(() => Payloads.Stopped(Info(args.Game, null), args.ElapsedSeconds, Resolve));
            if (body != null) Fire(() => clipd.PostAsync(ClipdRoutes.GameStopped, body));
            // By then the session's last clip is saved and indexed.
            Task.Delay(TimeSpan.FromSeconds(15)).ContinueWith(_ => PlayniteApi.MainView.UIDispatcher.BeginInvoke(new Action(Refresh)));
        }

        public override IEnumerable<GameMenuItem> GetGameMenuItems(GetGameMenuItemsArgs args)
        {
            if (args.Games.Count != 1) yield break;
            var game = args.Games[0];
            yield return new GameMenuItem { MenuSection = "PCaptr", Description = "Open clips", Action = _ => Open(game) };
            yield return new GameMenuItem { MenuSection = "PCaptr", Description = "Save clip", Action = _ => Save(game) };
            yield return new GameMenuItem { MenuSection = "PCaptr", Description = "Share clip…", Action = _ => Share(game) };
        }

        public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
        {
            // No section: top level of the main menu, which fullscreen mode also lists.
            yield return new MainMenuItem { Description = "Open PCaptr", Action = _ => Open(null) };
            yield return new MainMenuItem { Description = "Share PCaptr media…", Action = _ => Share(null) };
        }

        /// <summary>X on a ScreenshotsVisualizer item that is PCaptr media; others are left to other plugins.</summary>
        void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (DialogShell.ControllerButton(e) != "X") return;
            var item = (Keyboard.FocusedElement as FrameworkElement)?.DataContext;
            if (item?.GetType().FullName != "ScreenshotsVisualizer.Models.Screenshot") return;
            if (!(item.GetType().GetProperty("FileName")?.GetValue(item) is string path) || !snap.ByPath.TryGetValue(path, out var media)) return;
            e.Handled = true;
            ShareItem(media);
        }

        /// <summary>Theme command: a file path, or an item with a FileName (ScreenshotsVisualizer's).</summary>
        void ShareFromTheme(object o)
        {
            var path = o as string ?? o?.GetType().GetProperty("FileName")?.GetValue(o) as string;
            if (path != null && snap.ByPath.TryGetValue(path, out var media)) ShareItem(media);
            else Show("Not a PCaptr clip or screenshot.", error: true);
        }

        /// <summary>Pick one of the game's items (every game's when null), then share it.</summary>
        void Share(Game game)
        {
            Snapshot s = null;
            var games = GameList();
            PlayniteApi.Dialogs.ActivateGlobalProgress(p => s = Snapshot.LoadAsync(api, games).GetAwaiter().GetResult(),
                new GlobalProgressOptions("Reading PCaptr's library", false) { IsIndeterminate = true });
            if (s == null)
            {
                Show("PCaptr isn't running. Start it and try again.", error: true);
                return;
            }
            snap = s;
            Publish(s);
            var item = MediaPicker.Pick(PlayniteApi, game, s, thumbs);
            if (item != null) ShareItem(item);
        }

        void ShareItem(ApiItem item)
        {
            ApiResult<ApiSettings> read = null;
            PlayniteApi.Dialogs.ActivateGlobalProgress(p => read = api.GetAsync<ApiSettings>(ClipdRoutes.Settings).GetAwaiter().GetResult(),
                new GlobalProgressOptions("Asking PCaptr", false) { IsIndeterminate = true });
            if (!read.Ok)
            {
                Show(read.Result == SendResult.Rejected ? read.Message : "PCaptr isn't running. Start it and try again.", error: true);
                return;
            }
            var title = (item.IsClip ? "Share clip" : "Share screenshot") + (item.GameName != null ? " · " + item.GameName : "");
            var choice = ShareSheet.Choose(PlayniteApi, title, Sharing.Targets(read.Value, item), Sharing.Lengths(item));
            if (choice == null) return;
            if (choice.OpenSettings)
            {
                Open(null, "sharing");
                return;
            }

            var label = choice.Target.Label;
            JobResult result = null;
            PlayniteApi.Dialogs.ActivateGlobalProgress(p =>
            {
                var runner = new JobRunner(api);
                var target = item;
                if (choice.Length?.InS is double from && choice.Length.OutS is double to)
                {
                    p.Text = "Trimming a copy";
                    var trim = runner.TrimAsync(item.Id, from, to, null, p.CancelToken).GetAwaiter().GetResult();
                    if (!trim.Ok || p.CancelToken.IsCancellationRequested)
                    {
                        result = trim.Ok ? JobResult.Fail("cancelled", null) : trim;
                        return;
                    }
                    target = new ApiItem { Id = trim.OutputClipId, Kind = item.Kind };
                }
                result = runner.ShareAsync(target, choice.Target.Id, st => p.Text = Phase(label, st), p.CancelToken).GetAwaiter().GetResult();
            }, new GlobalProgressOptions($"Sharing to {label}", true) { IsIndeterminate = true });
            Report(result, label);
            Refresh();
        }

        static string Phase(string label, JobState s)
        {
            switch (s.Phase)
            {
                case "uploading": return $"Uploading to {label} {Math.Round((s.Progress ?? 0) * 100)} %";
                case "linking": return "Getting the link";
                default: return $"Sharing to {label}";
            }
        }

        void Report(JobResult r, string label)
        {
            if (r == null || r.Code == "cancelled") return;
            if (!r.Ok)
            {
                Show(r.Code == "pro_required" ? $"Sharing to {label} needs PCaptr Pro." : r.Message ?? "Sharing failed.", error: true);
                return;
            }
            var text = r.Reused ? $"Already on {label}." : $"Shared to {label}.";
            if (r.Url != null)
            {
                try
                {
                    Clipboard.SetText(r.Url);
                    text += " Link copied.";
                }
                // Another app can hold the clipboard; the link is still shown below.
                catch (Exception e) { logger.Warn(e, "clipboard busy"); }
                text += Environment.NewLine + Environment.NewLine + r.Url;
            }
            if (r.Note != null) text += Environment.NewLine + r.Note;
            Show(text, error: false);
        }

        /// <summary>Fullscreen hides notifications until opened, so it gets a dialog the controller can close.</summary>
        void Show(string text, bool error)
        {
            if (PlayniteApi.ApplicationInfo.Mode == ApplicationMode.Fullscreen || error)
            {
                if (error) PlayniteApi.Dialogs.ShowErrorMessage(text, "PCaptr");
                else PlayniteApi.Dialogs.ShowMessage(text, "PCaptr");
            }
            else Notify(text);
        }

        void Open(Game game, string view = null)
        {
            var fullscreen = PlayniteApi.ApplicationInfo.Mode == ApplicationMode.Fullscreen;
            var info = game == null ? null : Info(game, null);
            // Playnite holds the foreground; without this, PCaptr opens behind it and F11 goes to Playnite.
            AllowSetForegroundWindow(AsfwAny);
            Fire(async () =>
            {
                var r = await clipd.PostAsync(ClipdRoutes.OpenUi, Payloads.Open(info, fullscreen, view)).ConfigureAwait(false);
                if (r == SendResult.Sent) return r;
                try
                {
                    Process.Start(new ProcessStartInfo(ProtocolUri) { UseShellExecute = true })?.Dispose();
                }
                catch (Exception e)
                {
                    logger.Warn($"could not start PCaptr: {e.Message}");
                    Notify("PCaptr isn't installed or isn't running.");
                }
                return r;
            });
        }

        void Save(Game game)
        {
            var info = game == null ? null : Info(game, null);
            Fire(async () =>
            {
                var r = await clipd.PostAsync(ClipdRoutes.SaveClip, Payloads.Save(info)).ConfigureAwait(false);
                if (r == SendResult.NotRunning || r == SendResult.Failed) Notify("PCaptr isn't running. Clip not saved.");
                else if (r == SendResult.Rejected) Notify("PCaptr couldn't save a clip. See its log.");
                return r;
            });
        }

        GameInfo Info(Game game, GameAction source)
        {
            var info = new GameInfo
            {
                Id = game.Id,
                Name = game.Name,
                CoverImage = game.CoverImage,
                BackgroundImage = game.BackgroundImage,
                Icon = game.Icon,
                Platform = game.Platforms?.FirstOrDefault()?.Name,
            };
            try
            {
                info.InstallDirectory = string.IsNullOrEmpty(game.InstallDirectory) ? null : PlayniteApi.ExpandGameVariables(game, game.InstallDirectory);
                var action = source ?? game.GameActions?.FirstOrDefault(a => a.IsPlayAction);
                if (action != null && action.Type == GameActionType.File)
                    info.PlayActionPath = PlayniteApi.ExpandGameVariables(game, action)?.Path;
            }
            catch (Exception e)
            {
                logger.Warn($"could not expand paths for {game.Name}: {e.Message}");
            }
            return info;
        }

        string Resolve(string fileId) => PlayniteApi.Database.GetFullFilePath(fileId);

        void Notify(string text) =>
            PlayniteApi.Notifications.Add(new NotificationMessage("pcaptr-" + Guid.NewGuid(), text, NotificationType.Info));

        static T Safe<T>(Func<T> build) where T : class
        {
            try { return build(); }
            catch (Exception e) { logger.Error(e, "PCaptr payload failed"); return null; }
        }

        /// <summary>Runs off the UI thread; any failure is logged, never shown during a game launch.</summary>
        static void Fire(Func<Task<SendResult>> work) =>
            Task.Run(async () =>
            {
                try { await work().ConfigureAwait(false); }
                catch (Exception e) { logger.Error(e, "PCaptr request failed"); }
            });
    }

    public class ThemeCommands
    {
        public ICommand OpenCommand { get; set; }
        public ICommand OpenGameCommand { get; set; }
        public ICommand SaveCommand { get; set; }
        /// <summary>Parameter: a file path or an item with a FileName, such as a ScreenshotsVisualizer screenshot.</summary>
        public ICommand ShareCommand { get; set; }
    }

    public class SettingsData
    {
        public bool ShowInScreenshotsVisualizer { get; set; } = true;
    }

    public class SettingsModel : ObservableObject, ISettings
    {
        readonly PCaptrPlugin plugin;
        SettingsData data, saved;

        public SettingsModel(PCaptrPlugin plugin)
        {
            this.plugin = plugin;
            data = plugin.LoadPluginSettings<SettingsData>() ?? new SettingsData();
        }

        public bool ShowInScreenshotsVisualizer
        {
            get => data.ShowInScreenshotsVisualizer;
            set { data.ShowInScreenshotsVisualizer = value; OnPropertyChanged(); }
        }

        public void BeginEdit() => saved = new SettingsData { ShowInScreenshotsVisualizer = data.ShowInScreenshotsVisualizer };

        public void CancelEdit()
        {
            if (saved != null) ShowInScreenshotsVisualizer = saved.ShowInScreenshotsVisualizer;
        }

        public void EndEdit()
        {
            plugin.SavePluginSettings(data);
            plugin.ApplySettings();
        }

        public bool VerifySettings(out List<string> errors)
        {
            errors = new List<string>();
            return true;
        }
    }
}
