using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Playnite.SDK;
using Playnite.SDK.Models;

namespace PCaptr.Playnite
{
    /// <summary>Grid of PCaptr clips and screenshots (adapted from playnite-fireshare's CapturePicker). One pick.</summary>
    public static class MediaPicker
    {
        static readonly ILogger logger = LogManager.GetLogger();

        // Thumbnails come from clipd one by one; more than this per open gets slow.
        const int MaxShown = 60;
        const double TileWidth = 360, TileHeight = 203, TileRadius = 10;

        /// <param name="game">Null: every game's media, nothing to switch to.</param>
        public static ApiItem Pick(IPlayniteAPI api, Game game, Snapshot snap, Thumbs thumbs)
        {
            var showingAll = game == null;
            var generation = 0;
            ApiItem result = null;
            Window window = null;

            var list = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(10) };
            var scroller = new FrameworkElementFactory(typeof(ScrollViewer));
            scroller.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            scroller.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, DialogShell.IsFullscreen(api) ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto);
            scroller.SetValue(UIElement.FocusableProperty, false);
            // room for the focused tile to grow and show its ring
            var presenter = new FrameworkElementFactory(typeof(ItemsPresenter));
            presenter.SetValue(FrameworkElement.MarginProperty, new Thickness(16));
            scroller.AppendChild(presenter);
            list.Template = new ControlTemplate(typeof(ListBox)) { VisualTree = scroller };
            var wrap = new FrameworkElementFactory(typeof(WrapPanel));
            wrap.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            list.ItemsPanel = new ItemsPanelTemplate(wrap);

            var heading = DialogShell.Heading(api);

            void Show()
            {
                var gen = ++generation;
                var items = (showingAll ? snap.All : snap.For(game.Id)).Take(MaxShown).ToList();
                heading.Text = items.Count == 0 ? (showingAll ? "No PCaptr clips yet" : $"No PCaptr clips of {game.Name}") : showingAll ? "All PCaptr clips" : $"{game.Name} · PCaptr";
                list.Items.Clear();
                var tiles = items.Select(Tile).ToList();
                tiles.ForEach(t => list.Items.Add(t));
                if (tiles.Count > 0) window.Dispatcher.BeginInvoke(new Action(() => tiles[0].Focus()), System.Windows.Threading.DispatcherPriority.Loaded);

                // WPF decodes images reliably only on STA threads; a newer list stops an older load.
                var loader = new Thread(() =>
                {
                    for (var i = 0; i < items.Count && gen == generation; i++)
                    {
                        var thumb = Load(thumbs, items[i].Id);
                        var tile = tiles[i];
                        if (thumb != null) window.Dispatcher.BeginInvoke(new Action(() => ((Image)Parts(tile).Children[0]).Source = thumb));
                    }
                }) { IsBackground = true };
                loader.SetApartmentState(ApartmentState.STA);
                loader.Start();
            }

            void Choose()
            {
                if (!(Keyboard.FocusedElement is ListBoxItem item)) return;
                result = (ApiItem)item.Tag;
                window.Close();
            }

            void SwitchList()
            {
                if (game == null) return;
                showingAll = !showingAll;
                Show();
            }

            var hints = new List<Hint> { new Hint("ButtonPromptA", "Share", Choose) };
            if (game != null) hints.Add(new Hint("ButtonPromptY", "Switch list", SwitchList));
            hints.Add(new Hint("ButtonPromptB", "Back", () => window.Close()));
            window = DialogShell.Create(api, "Share with PCaptr", heading, list, DialogShell.Footer(api, hints.ToArray()), new Size(1640, 940), new Size(1240, 780));
            // Activating the window later (Alt+Tab, another app on top) leaves no tile focused.
            window.Activated += (s, e) =>
            {
                if (!(Keyboard.FocusedElement is ListBoxItem) && list.Items.Count > 0) ((ListBoxItem)list.Items[0]).Focus();
            };
            list.MouseDoubleClick += (s, e) => Choose();
            window.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((s, e) =>
            {
                var button = DialogShell.ControllerButton(e);
                if (button == "A" || button == "X" || (button == null && e.Key == Key.Enter)) Choose();
                else if (button == "Y") SwitchList();
                else if (button == "B" || e.Key == Key.Escape || e.Key == Key.Back) window.Close();
                else return;
                e.Handled = true;
            }), true);

            Show();
            window.ShowDialog();
            generation++;
            return result;
        }

        static ListBoxItem Tile(ApiItem item)
        {
            var grid = new Grid { Width = TileWidth, Height = TileHeight, Clip = new RectangleGeometry(new Rect(0, 0, TileWidth, TileHeight), TileRadius, TileRadius) };
            DialogShell.Themed(grid, Panel.BackgroundProperty, "ControlBackgroundBrush", new SolidColorBrush(Color.FromRgb(36, 36, 40)));
            grid.Children.Add(new Image { Stretch = Stretch.UniformToFill });
            var length = item.IsClip && item.DurationS is double d ? "▶ " + TimeSpan.FromSeconds(Math.Round(d)).ToString(d >= 3600 ? @"h\:mm\:ss" : @"m\:ss") + "   " : "";
            grid.Children.Add(Label(length + (item.Date == DateTime.MinValue ? "" : item.Date.ToString("g")), VerticalAlignment.Bottom));
            // Where it already is: sharing there again only copies the link.
            var on = (item.Shares ?? new List<ApiShare>()).Select(s => Sharing.Label(s.Target)).Distinct().ToList();
            if (on.Count > 0) grid.Children.Add(Label("✓ " + string.Join(" · ", on), VerticalAlignment.Top));
            return DialogShell.Item(grid, item, TileRadius);
        }

        static TextBlock Label(string text, VerticalAlignment at)
        {
            var t = new TextBlock { Text = text, Padding = new Thickness(12, 6, 12, 6), VerticalAlignment = at, HorizontalAlignment = at == VerticalAlignment.Top ? HorizontalAlignment.Left : HorizontalAlignment.Stretch };
            DialogShell.Themed(t, FrameworkElement.StyleProperty, "TextBlockBaseStyle", null);
            DialogShell.Themed(t, TextBlock.FontSizeProperty, "FontSizeSmall", 16.0);
            DialogShell.Themed(t, TextBlock.ForegroundProperty, "TextBrush", Brushes.White);
            DialogShell.Themed(t, TextBlock.BackgroundProperty, "OverlayBrush", new SolidColorBrush(Color.FromArgb(170, 0, 0, 0)));
            return t;
        }

        static Grid Parts(ListBoxItem item) => (Grid)((Grid)item.Content).Children[0];

        static BitmapSource Load(Thumbs thumbs, string id)
        {
            try
            {
                var path = thumbs.PathAsync(id).GetAwaiter().GetResult();
                if (path == null) return null;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(path);
                bmp.DecodePixelWidth = 640;
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
            catch (Exception ex)
            {
                logger.Warn(ex, $"No PCaptr thumbnail for {id}");
                return null;
            }
        }
    }
}
