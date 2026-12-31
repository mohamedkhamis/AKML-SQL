#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AkmlSql.Core.Config;
using AkmlSql.Shell.Shared.Dialogs.Pages;
using AkmlSql.Shell.Shared.Ui.Theme;
using Xunit;
using static AkmlSql.Shell.Shared.Tests.AiPageTestKit;

namespace AkmlSql.Shell.Shared.Tests
{
    /// <summary>
    /// UI test 2026-12-29 — the "Add AI agent" / "Edit AI agent" window itself: Escape closes an
    /// open list before the window (SS-1), the form scrolls so OK and Cancel stay on a small screen
    /// (SS-5), and the boxes have an edge that can be seen in every theme (SS-9). The window is shown
    /// far off-screen, never activated, and keys are raised as WPF events.
    /// </summary>
    public class AiAgentDialogUxTests
    {
        private static AiAgentEditorDialog NewDialog(bool isNew = true, PageTheme? theme = null)
        {
            var draft = isNew ? MakeAgent("Agent 1", provider: "", model: "", apiKey: "") : MakeAgent("Claude");
            return new AiAgentEditorDialog(new AiAgentEditor(theme ?? PageTheme.Light, draft, Array.Empty<AiAgent>(), isNew, () => 30), null)
            {
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = 0,
                ShowActivated = false,
            };
        }

        private static AiAgentEditor EditorOf(AiAgentEditorDialog dialog) => GetField<AiAgentEditor>(dialog, "_editor");

        private static void Pump()
            => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));

        /// <summary>One key press on <paramref name="target"/> as WPF routes it: the preview, then the key unless it was handled.</summary>
        private static void Press(UIElement target, Key key)
        {
            var source = PresentationSource.FromVisual(target)!;
            var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            target.RaiseEvent(preview);
            if (preview.Handled) return;
            target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
        }

        /// <summary>Runs <paramref name="act"/> while the dialog is modal, the only state in which it can set its result.</summary>
        private static void WhileModal(AiAgentEditorDialog dialog, Action act)
        {
            Exception? failure = null;
            dialog.Loaded += (_, _) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                try { act(); }
                catch (Exception ex) { failure = ex; }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }));
            dialog.ShowDialog();
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        // ── SS-1 ──────────────────────────────────────────────────────────────────

        [StaTheory]
        [InlineData("template", false)]
        [InlineData("template", true)]    // the focus is on a row of the open list, as after a click or an arrow key
        [InlineData("provider", false)]
        [InlineData("provider", true)]
        public void Escape_closes_an_open_list_and_only_then_the_window(string list, bool onRow)
        {
            var dialog = NewDialog();
            WhileModal(dialog, () =>
            {
                var editor = EditorOf(dialog);
                editor.NameBox.Text = "Typed by hand";
                editor.KeyBox.Text = "typed-key";
                var combo = list == "template" ? editor.TemplateCombo : editor.ProviderCombo;
                combo.IsDropDownOpen = true;
                Pump();
                var target = onRow ? (UIElement)combo.ItemContainerGenerator.ContainerFromIndex(2) : combo;

                Press(target, Key.Escape);

                Assert.False(combo.IsDropDownOpen, "Escape must close the list");
                Assert.True(dialog.IsVisible, "Escape in an open list closed the window");
                Assert.Null(dialog.DialogResult);
                Assert.Equal("Typed by hand", editor.NameBox.Text);
                Assert.Equal("typed-key", editor.KeyBox.Text);

                Press(combo, Key.Escape);
                Assert.False(dialog.DialogResult);
                Assert.False(dialog.IsVisible, "a second Escape closes the window");
            });
        }

        [StaFact]
        public void Escape_with_no_open_list_closes_the_window()
        {
            var dialog = NewDialog();
            WhileModal(dialog, () =>
            {
                Press(EditorOf(dialog).NameBox, Key.Escape);
                Assert.False(dialog.IsVisible);
            });
        }

        // ── SS-5 ──────────────────────────────────────────────────────────────────

        /// <summary>1920 x 1080 at 150 % leaves about 680 units. The help and a refusal make the form taller than that.</summary>
        [StaFact]
        public void On_a_small_screen_the_form_scrolls_and_OK_and_Cancel_stay_in_sight()
        {
            AkmlSql.Shell.Shared.Ui.WindowBounds.WorkAreaForTests = new Rect(-20000, 0, 1280, 680);
            var dialog = NewDialog();
            try
            {
                dialog.Top = 51;   // centred, as it opens
                dialog.Show();
                Pump();
                var editor = EditorOf(dialog);
                var form = LogicalTree.Descendants<ScrollViewer>(dialog).First();
                Assert.Equal(Visibility.Collapsed, form.ComputedVerticalScrollBarVisibility);   // it fits: no bar

                editor.TemplateCombo.SelectedItem = "Groq";
                Click(editor.KeyHelpLink);
                Pump();
                AssertInSight(dialog, editor.KeyHelp, form);

                var ok = LogicalTree.Descendants<Button>(dialog).Single(b => b.IsDefault);
                Click(ok);   // refused: Groq needs a key
                Pump();

                Assert.True(dialog.ActualHeight <= 680, $"the window is {dialog.ActualHeight:0} high");
                Assert.True(dialog.Top + dialog.ActualHeight <= 680.5, $"the window ends at {dialog.Top + dialog.ActualHeight:0}");
                Assert.Equal(-20000, dialog.Left);
                Assert.Equal(Visibility.Visible, form.ComputedVerticalScrollBarVisibility);
                Assert.Equal(Visibility.Visible, editor.ErrorLine.Visibility);
                AssertInSight(dialog, editor.ErrorLine, form);
                AssertInSight(dialog, ok, (FrameworkElement)dialog.Content);
                Assert.False(form.Focusable);

                Click(editor.KeyHelpLink);   // hidden again: the window goes back to the size of its form
                editor.TemplateCombo.SelectedIndex = 0;
                Pump();
                Assert.True(dialog.ActualHeight < 640, $"the window stayed {dialog.ActualHeight:0} high");
            }
            finally
            {
                AkmlSql.Shell.Shared.Ui.WindowBounds.WorkAreaForTests = null;
                dialog.Close();
            }
        }

        [StaFact]
        public void The_wheel_scrolls_the_form_and_never_changes_a_closed_list()
        {
            AkmlSql.Shell.Shared.Ui.WindowBounds.WorkAreaForTests = new Rect(-20000, 0, 1280, 400);
            var dialog = NewDialog();
            try
            {
                dialog.Show();
                Pump();
                var editor = EditorOf(dialog);
                editor.TemplateCombo.SelectedItem = "Groq";
                Pump();
                var form = LogicalTree.Descendants<ScrollViewer>(dialog).First();

                foreach (var under in new UIElement[] { editor.TemplateCombo, editor.NameBox })
                {
                    form.ScrollToTop();
                    Pump();
                    var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = Mouse.PreviewMouseWheelEvent };
                    under.RaiseEvent(wheel);
                    Pump();
                    Assert.True(wheel.Handled);
                    Assert.Equal(48, form.VerticalOffset, 1);
                    Assert.Equal("Groq", editor.TemplateCombo.SelectedItem);
                }
            }
            finally
            {
                AkmlSql.Shell.Shared.Ui.WindowBounds.WorkAreaForTests = null;
                dialog.Close();
            }
        }

        private static void AssertInSight(Window window, FrameworkElement element, FrameworkElement within)
        {
            var top = element.TranslatePoint(new Point(0, 0), within).Y;
            var bottom = top + element.ActualHeight;
            Assert.True(top >= -0.5 && bottom <= within.ActualHeight + 0.5,
                $"{element.GetType().Name} is at {top:0}..{bottom:0} of {within.ActualHeight:0} in a window {window.ActualHeight:0} high");
        }

        // ── SS-9 ──────────────────────────────────────────────────────────────────

        /// <summary>
        /// WCAG 1.4.11: a box's edge needs 3:1 against the window around it. Light, Dark (high
        /// contrast uses the system's own frame colour).
        /// </summary>
        [StaTheory]
        [InlineData(false)]
        [InlineData(true)]
        public void Every_box_has_an_edge_that_can_be_seen(bool dark)
        {
            var theme = dark ? PageTheme.Dark : PageTheme.Light;
            var editor = new AiAgentEditor(theme, MakeAgent("Claude"), Array.Empty<AiAgent>(), isNew: true, () => 30);
            var edges = new (string Name, Brush Edge)[]
            {
                ("name", editor.NameBox.BorderBrush),
                ("model", editor.ModelBox.BorderBrush),
                ("key", editor.KeyBox.BorderBrush),
                ("masked key", editor.KeyMask.BorderBrush),
                ("endpoint", editor.EndpointBox.BorderBrush),
                ("lists", theme.ComboBorder),
            };
            foreach (var (name, edge) in edges)
            {
                Assert.True(Contrast(edge, theme.Main) >= 3, $"{name}: {Contrast(edge, theme.Main):0.00}:1 against the window");
                Assert.True(Contrast(edge, theme.Input) >= 3, $"{name}: {Contrast(edge, theme.Input):0.00}:1 against its own fill");
            }
        }

        private static double Contrast(Brush edge, SolidColorBrush surface)
        {
            var over = surface.Color;
            var e = ((SolidColorBrush)edge).Color;
            double Mix(byte top, byte under) => (top * e.A + under * (255 - e.A)) / 255.0;
            static double Channel(double v)
            {
                v /= 255.0;
                return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
            }
            static double Luminance(double r, double g, double b) => 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);
            var a = Luminance(Mix(e.R, over.R), Mix(e.G, over.G), Mix(e.B, over.B));
            var c = Luminance(over.R, over.G, over.B);
            return (Math.Max(a, c) + 0.05) / (Math.Min(a, c) + 0.05);
        }
    }
}
