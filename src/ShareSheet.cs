using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Playnite.SDK;

namespace PCaptr.Playnite
{
    public class ShareChoice
    {
        public ShareTarget Target;
        public LengthChoice Length;
        /// <summary>No target is set up: open PCaptr's sharing settings instead.</summary>
        public bool OpenSettings;
    }

    /// <summary>Where to share one item, and for a clip how much of it. Rows, like Playnite's fullscreen menus.</summary>
    public static class ShareSheet
    {
        public static ShareChoice Choose(IPlayniteAPI api, string title, List<ShareTarget> targets, List<LengthChoice> lengths)
        {
            var fullscreen = DialogShell.IsFullscreen(api);
            ShareChoice result = null;
            Window window = null;
            var length = 0;

            var heading = DialogShell.Heading(api);
            heading.Text = targets.Count == 0 ? "Nothing to share to yet" : title;

            var list = new ListBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Margin = new Thickness(10) };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            TextBlock lengthText = null;
            if (targets.Count == 0)
                list.Items.Add(Row("Set up sharing in PCaptr", "Discord, YouTube, Fireshare, Immich and cloud drives", new ShareChoice { OpenSettings = true }, fullscreen, out _));
            else
            {
                if (lengths.Count > 1) list.Items.Add(Row("Length", lengths[0].Label, "length", fullscreen, out lengthText));
                foreach (var t in targets)
                    list.Items.Add(Row(t.Label, t.ExistingUrl != null ? "Already shared: copies the link" : null, t, fullscreen, out _));
            }

            void Press(ListBoxItem item)
            {
                if (item == null) return;
                if (item.Tag as string == "length")
                {
                    length = (length + 1) % lengths.Count;
                    lengthText.Text = lengths[length].Label;
                    return;
                }
                result = item.Tag as ShareChoice ?? new ShareChoice { Target = (ShareTarget)item.Tag, Length = lengths.ElementAtOrDefault(length) };
                window.Close();
            }

            window = DialogShell.Create(api, "Share with PCaptr", heading, list, DialogShell.Footer(api,
                new Hint("ButtonPromptA", "Choose", () => Press(list.SelectedItem as ListBoxItem ?? Keyboard.FocusedElement as ListBoxItem)),
                new Hint("ButtonPromptB", "Back", () => window.Close())), new Size(1100, 760), new Size(640, 520));

            list.MouseDoubleClick += (s, e) => Press(list.SelectedItem as ListBoxItem);
            window.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((s, e) =>
            {
                var button = DialogShell.ControllerButton(e);
                if (button == "A" || (button == null && e.Key == Key.Enter)) Press(Keyboard.FocusedElement as ListBoxItem);
                else if (button == "B" || e.Key == Key.Escape || e.Key == Key.Back) window.Close();
                else return;
                e.Handled = true;
            }), true);
            // Focus the first target, not the Length row: one press shares the whole clip.
            var first = list.Items.Count > 1 && lengthText != null ? 1 : 0;
            window.Dispatcher.BeginInvoke(new System.Action(() => ((ListBoxItem)list.Items[first]).Focus()), System.Windows.Threading.DispatcherPriority.Loaded);

            window.ShowDialog();
            return result;
        }

        static ListBoxItem Row(string name, string detail, object tag, bool fullscreen, out TextBlock detailText)
        {
            var title = new TextBlock { Text = name, FontSize = fullscreen ? 26 : 16 };
            detailText = new TextBlock { Text = detail ?? "", Opacity = 0.7, FontSize = fullscreen ? 18 : 12, Visibility = detail == null ? Visibility.Collapsed : Visibility.Visible };
            if (fullscreen)
            {
                title.SetResourceReference(FrameworkElement.StyleProperty, "TextBlockBaseStyle");
                detailText.SetResourceReference(FrameworkElement.StyleProperty, "TextBlockBaseStyle");
            }
            var stack = new StackPanel();
            stack.Children.Add(title);
            stack.Children.Add(detailText);
            var card = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 10, 18, 10), Child = stack };
            DialogShell.Themed(card, Border.BackgroundProperty, "ControlBackgroundBrush", Brushes.Transparent);
            var item = DialogShell.Item(card, tag, 10, 1.01);
            item.GotKeyboardFocus += (s, e) => item.IsSelected = true;
            return item;
        }
    }
}
