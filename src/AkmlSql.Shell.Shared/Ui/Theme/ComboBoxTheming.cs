#nullable enable
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace AkmlSql.Shell.Shared.Ui.Theme
{
    /// <summary>
    /// Single home for theming a (non-editable) WPF <see cref="ComboBox"/>. The stock Aero2
    /// ComboBox cannot be themed by property or resource assignment alone: its ToggleButton
    /// template paints a HARDCODED light gradient face that ignores <c>Background</c>, which left
    /// near-white dark-theme text invisible on a light face in the Options dialog. Every themed
    /// combo therefore gets its own ControlTemplate built from <see cref="PageTheme"/> brushes —
    /// cached per theme; the palettes are singletons (<see cref="PageTheme.Dark"/>/<see cref="PageTheme.Light"/>).
    ///
    /// Items MUST be plain strings: a UIElement as item content makes WPF render the closed
    /// selection box as a Rectangle+VisualBrush snapshot (blurry, no ClearType) and breaks
    /// keyboard type-ahead, and a local Foreground on a ComboBoxItem beats the style triggers.
    /// </summary>
    internal static class ComboBoxTheming
    {
        // Template and item style are both immutable once sealed and built purely from frozen
        // singleton brushes, so one shared pair per theme serves every combo.
        private static readonly Dictionary<PageTheme, (ControlTemplate Template, Style ItemStyle)> ThemeCache = new();

        // The menu look (ApplyMenuStyle — the chat agent picker) caches APART: its template and
        // item style deliberately differ from the Options-dialog pair pinned by
        // OptionsHoverContrastTests, and neither may leak into the other.
        private static readonly Dictionary<PageTheme, (ControlTemplate Template, Style ItemStyle)> MenuThemeCache = new();

        // Row template for BOTH item styles. It bakes in no palette brush — every visual is a
        // TemplateBinding to the item's own (trigger-set) Background/Padding — so a single sealed
        // instance serves every theme and is never rebuilt per item.
        private static readonly ControlTemplate ItemTemplate = BuildItemTemplate();

        // Room reserved INSIDE the menu popup for the card's drop shadow (blur 8, depth 2 pointing
        // down, so the bottom needs the most). Cancelled again by the popup's negative offsets.
        private static readonly Thickness ShadowPadding = new Thickness(10, 8, 10, 10);

        /// <summary>
        /// Themes <paramref name="combo"/> for the CURRENT theme variant. No-op under High
        /// Contrast — there the stock template's system colors are the accessible rendering and
        /// fixed palette brushes would regress it.
        /// </summary>
        public static void Apply(ComboBox combo)
        {
            if (ThemeRegistry.Instance.Current == ThemeVariant.HighContrast) return;
            Apply(combo, ThemeRegistry.Instance.Current == ThemeVariant.Dark ? PageTheme.Dark : PageTheme.Light);
        }

        public static void Apply(ComboBox combo, PageTheme theme)
        {
            var (template, itemStyle) = GetThemeArtifacts(theme);

            // Load-bearing: the template's ContentPresenter renders the selected string via a
            // TextBlock that INHERITS Foreground. Every other visual (face, border, popup) is
            // painted by the template itself — setting Background/BorderBrush here would be dead.
            combo.Foreground = theme.FgPrimary;
            combo.Template = template;
            combo.ItemContainerStyle = itemStyle;
        }

        private static (ControlTemplate Template, Style ItemStyle) GetThemeArtifacts(PageTheme theme)
        {
            lock (ThemeCache)
            {
                if (!ThemeCache.TryGetValue(theme, out var artifacts))
                {
                    artifacts = (BuildComboBoxTemplate(theme), BuildItemStyle(theme));
                    ThemeCache[theme] = artifacts;
                }
                return artifacts;
            }
        }

        /// <summary>
        /// Themes <paramref name="combo"/> as a dropdown MENU (the chat header's agent picker):
        /// the same toggle face as <see cref="Apply"/>, but the popup is a padded, rounded,
        /// softly shadowed card and its items use the subtle hover / accent-TINT selection
        /// brushes — the saturated accent surface with white text read wrong in light mode.
        /// No-op under High Contrast, same as <see cref="Apply"/>.
        /// </summary>
        public static void ApplyMenuStyle(ComboBox combo)
        {
            if (ThemeRegistry.Instance.Current == ThemeVariant.HighContrast) return;
            ApplyMenuStyle(combo, ThemeRegistry.Instance.Current == ThemeVariant.Dark ? PageTheme.Dark : PageTheme.Light);
        }

        public static void ApplyMenuStyle(ComboBox combo, PageTheme theme)
        {
            var (template, itemStyle) = GetMenuThemeArtifacts(theme);

            // Same contract as Apply: only Foreground is a live property — the template paints
            // every other visual itself.
            combo.Foreground = theme.FgPrimary;
            combo.Template = template;
            combo.ItemContainerStyle = itemStyle;
        }

        private static (ControlTemplate Template, Style ItemStyle) GetMenuThemeArtifacts(PageTheme theme)
        {
            lock (MenuThemeCache)
            {
                if (!MenuThemeCache.TryGetValue(theme, out var artifacts))
                {
                    artifacts = (BuildMenuComboBoxTemplate(theme), BuildMenuItemStyle(theme));
                    MenuThemeCache[theme] = artifacts;
                }
                return artifacts;
            }
        }

        /// <summary>
        /// Menu item rows: transparent on the popup card, subtle gray hover (<see cref="PageTheme.TreeHover"/>)
        /// in both themes, and an accent-TINT selection (<see cref="PageTheme.SelectionTint"/>)
        /// under the primary text color. The accent SURFACE pair (Selected/SelectedText) stays
        /// out: FgAccent is a TEXT color — white on it is only ~2.2:1 and unreadable (see the
        /// note on <see cref="BuildItemStyle"/>'s selected trigger), and the full-saturation
        /// surface is exactly what looked wrong on a light menu.
        /// </summary>
        private static Style BuildMenuItemStyle(PageTheme theme)
        {
            var itemStyle = new Style(typeof(ComboBoxItem));
            // Same stock-template hazard as the Options pair: the menu pairing only survived the
            // Aero2 wash by accident (FgPrimary stays legible on it) — see BuildItemTemplate.
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, ItemTemplate));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, theme.Transparent));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, theme.FgPrimary));
            itemStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 5, 10, 5)));

            var hoverTrigger = new Trigger { Property = ComboBoxItem.IsHighlightedProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Control.BackgroundProperty, theme.TreeHover));
            hoverTrigger.Setters.Add(new Setter(Control.ForegroundProperty, theme.FgPrimary));
            itemStyle.Triggers.Add(hoverTrigger);

            var selectedTrigger = new Trigger { Property = ComboBoxItem.IsSelectedProperty, Value = true };
            selectedTrigger.Setters.Add(new Setter(Control.BackgroundProperty, theme.SelectionTint));
            selectedTrigger.Setters.Add(new Setter(Control.ForegroundProperty, theme.FgPrimary));
            itemStyle.Triggers.Add(selectedTrigger);

            itemStyle.Seal();
            return itemStyle;
        }

        /// <summary>
        /// The menu twin of <see cref="BuildComboBoxTemplate"/>: identical toggle face and
        /// selection box, but the dropdown Border is a rounded, padded card on a subtle drop
        /// shadow with the theme's subtle separator as its edge.
        /// </summary>
        private static ControlTemplate BuildMenuComboBoxTemplate(PageTheme theme)
        {
            var root = new FrameworkElementFactory(typeof(Grid));

            var toggle = new FrameworkElementFactory(typeof(ToggleButton), "toggleButton");
            toggle.SetValue(UIElement.FocusableProperty, false);
            toggle.SetValue(ToggleButton.ClickModeProperty, ClickMode.Press);
            toggle.SetBinding(ToggleButton.IsCheckedProperty, new Binding("IsDropDownOpen")
            {
                RelativeSource = RelativeSource.TemplatedParent,
                Mode = BindingMode.TwoWay
            });
            toggle.SetValue(Control.TemplateProperty, BuildToggleTemplate(theme));
            root.AppendChild(toggle);

            var content = new FrameworkElementFactory(typeof(ContentPresenter), "contentPresenter");
            content.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemProperty));
            content.SetValue(ContentPresenter.ContentTemplateProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemTemplateProperty));
            content.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 24, 0));
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            content.SetValue(UIElement.IsHitTestVisibleProperty, false);
            root.AppendChild(content);

            var itemsPresenter = new FrameworkElementFactory(typeof(ItemsPresenter));

            var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
            scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            scroll.AppendChild(itemsPresenter);

            var shadow = new DropShadowEffect
            {
                Color = Colors.Black,   // neutral — the one sanctioned non-token color
                Direction = 270,
                BlurRadius = 8,
                ShadowDepth = 2,
                Opacity = 0.18,
                RenderingBias = RenderingBias.Quality
            };
            shadow.Freeze();

            var dropDownBorder = new FrameworkElementFactory(typeof(Border), "dropDownBorder");
            dropDownBorder.SetValue(Border.BackgroundProperty, theme.Input);
            dropDownBorder.SetValue(Border.BorderBrushProperty, theme.Sep);
            dropDownBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            dropDownBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
            dropDownBorder.SetValue(Border.PaddingProperty, new Thickness(2));
            dropDownBorder.SetValue(UIElement.EffectProperty, shadow);
            dropDownBorder.SetBinding(FrameworkElement.MinWidthProperty, new Binding("ActualWidth")
            {
                RelativeSource = RelativeSource.TemplatedParent
            });
            dropDownBorder.SetValue(FrameworkElement.MaxHeightProperty, new TemplateBindingExtension(ComboBox.MaxDropDownHeightProperty));
            dropDownBorder.AppendChild(scroll);

            // A Popup sizes its window to its child and a drop shadow paints OUTSIDE that child's
            // layout bounds, so as the popup's direct child the card lost every shadow pixel to
            // clipping (and still paid for the effect pass on every open). This host reserves the
            // blur's room INSIDE the popup window. Its Background stays null — invisible AND
            // non-hit-testable, where a transparent brush would swallow the click that should
            // dismiss the menu. Sizing stays on the inner card (MinWidth / MaxHeight untouched).
            var shadowHost = new FrameworkElementFactory(typeof(Border), "dropDownShadowHost");
            shadowHost.SetValue(Border.PaddingProperty, ShadowPadding);
            shadowHost.AppendChild(dropDownBorder);

            var popup = new FrameworkElementFactory(typeof(Popup), "PART_Popup");
            popup.SetValue(Popup.AllowsTransparencyProperty, true);
            popup.SetValue(Popup.PlacementProperty, PlacementMode.Bottom);
            popup.SetValue(UIElement.FocusableProperty, false);
            // Cancel the host's padding so the card lands exactly where it did before the fix —
            // flush under the toggle face, left edges aligned.
            popup.SetValue(Popup.HorizontalOffsetProperty, -ShadowPadding.Left);
            popup.SetValue(Popup.VerticalOffsetProperty, -ShadowPadding.Top);
            popup.SetBinding(Popup.IsOpenProperty, new Binding("IsDropDownOpen")
            {
                RelativeSource = RelativeSource.TemplatedParent
            });
            popup.AppendChild(shadowHost);
            root.AppendChild(popup);

            var template = new ControlTemplate(typeof(ComboBox)) { VisualTree = root };
            template.Triggers.Add(DisabledTextTrigger(theme));
            template.Seal();
            return template;
        }

        /// <summary>
        /// Minimal Border+ContentPresenter row template, the ComboBoxItem twin of
        /// <see cref="Dialogs.Pages.AiAgentListView.BuildItemTemplate"/>. Both item styles MUST own
        /// it: the stock Aero2 ComboBoxItem template paints its own ~12%-alpha highlight wash on
        /// IsHighlighted from a TEMPLATE trigger, which outranks the TemplateBinding to the item's
        /// Background — so the accent surface set by our triggers never landed and SelectedText
        /// white sat on a near-white wash in Light theme (the unreadable dropdown row).
        /// </summary>
        private static ControlTemplate BuildItemTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border), "Bd");
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.HorizontalAlignmentProperty,
                new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            content.SetValue(FrameworkElement.VerticalAlignmentProperty,
                new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
            border.AppendChild(content);

            var template = new ControlTemplate(typeof(ComboBoxItem)) { VisualTree = border };
            template.Seal();
            return template;
        }

        private static Style BuildItemStyle(PageTheme theme)
        {
            var itemStyle = new Style(typeof(ComboBoxItem));
            // Without this the triggers below are dead paint — see BuildItemTemplate.
            itemStyle.Setters.Add(new Setter(Control.TemplateProperty, ItemTemplate));
            itemStyle.Setters.Add(new Setter(Control.BackgroundProperty, theme.Input));
            itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, theme.FgPrimary));
            itemStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 4, 6, 4)));

            var hoverTrigger = new Trigger { Property = ComboBoxItem.IsHighlightedProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(Control.BackgroundProperty, theme.Selected));
            hoverTrigger.Setters.Add(new Setter(Control.ForegroundProperty, theme.SelectedText));
            itemStyle.Triggers.Add(hoverTrigger);

            // Selected item: same brush pair as hover. Selected is the accent SURFACE designed to
            // carry SelectedText (ThemeTokens.TextOnAccent); FgAccent is a TEXT color — white on
            // it is only ~2.2:1 and unreadable, so it must never be used as a row background here.
            var selectedTrigger = new Trigger { Property = ComboBoxItem.IsSelectedProperty, Value = true };
            selectedTrigger.Setters.Add(new Setter(Control.BackgroundProperty, theme.Selected));
            selectedTrigger.Setters.Add(new Setter(Control.ForegroundProperty, theme.SelectedText));
            itemStyle.Triggers.Add(selectedTrigger);

            itemStyle.Seal();
            return itemStyle;
        }

        /// <summary>
        /// True when a key event's source is an open drop-down list — the box itself or a row in it. A
        /// window that closes on Escape leaves that key to the list (UI test 2026-12-29, SS-1).
        /// </summary>
        internal static bool IsInOpenList(object? source)
        {
            var combo = source as ComboBox ?? ItemsControl.ItemsControlFromItemContainer(source as DependencyObject) as ComboBox;
            return combo is { IsDropDownOpen: true };
        }

        /// <summary>
        /// Non-editable ComboBox template: full-size ToggleButton face (own template — flat themed
        /// Border + arrow glyph), read-only ContentPresenter for the selection box, and a popup
        /// whose dropdown Border carries the theme brushes directly (no reliance on system-brush
        /// resource lookup reaching the popup's visual tree).
        /// </summary>
        private static ControlTemplate BuildComboBoxTemplate(PageTheme theme)
        {
            var root = new FrameworkElementFactory(typeof(Grid));

            var toggle = new FrameworkElementFactory(typeof(ToggleButton), "toggleButton");
            toggle.SetValue(UIElement.FocusableProperty, false);
            toggle.SetValue(ToggleButton.ClickModeProperty, ClickMode.Press);
            toggle.SetBinding(ToggleButton.IsCheckedProperty, new Binding("IsDropDownOpen")
            {
                RelativeSource = RelativeSource.TemplatedParent,
                Mode = BindingMode.TwoWay
            });
            toggle.SetValue(Control.TemplateProperty, BuildToggleTemplate(theme));
            root.AppendChild(toggle);

            var content = new FrameworkElementFactory(typeof(ContentPresenter), "contentPresenter");
            content.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemProperty));
            content.SetValue(ContentPresenter.ContentTemplateProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemTemplateProperty));
            content.SetValue(FrameworkElement.MarginProperty, new Thickness(8, 0, 24, 0));
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            content.SetValue(UIElement.IsHitTestVisibleProperty, false);
            root.AppendChild(content);

            var itemsPresenter = new FrameworkElementFactory(typeof(ItemsPresenter));

            var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
            scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            scroll.AppendChild(itemsPresenter);

            var dropDownBorder = new FrameworkElementFactory(typeof(Border), "dropDownBorder");
            dropDownBorder.SetValue(Border.BackgroundProperty, theme.Input);
            dropDownBorder.SetValue(Border.BorderBrushProperty, theme.ComboBorder);
            dropDownBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            dropDownBorder.SetBinding(FrameworkElement.MinWidthProperty, new Binding("ActualWidth")
            {
                RelativeSource = RelativeSource.TemplatedParent
            });
            dropDownBorder.SetValue(FrameworkElement.MaxHeightProperty, new TemplateBindingExtension(ComboBox.MaxDropDownHeightProperty));
            dropDownBorder.AppendChild(scroll);

            var popup = new FrameworkElementFactory(typeof(Popup), "PART_Popup");
            popup.SetValue(Popup.AllowsTransparencyProperty, true);
            popup.SetValue(Popup.PlacementProperty, PlacementMode.Bottom);
            popup.SetValue(UIElement.FocusableProperty, false);
            popup.SetBinding(Popup.IsOpenProperty, new Binding("IsDropDownOpen")
            {
                RelativeSource = RelativeSource.TemplatedParent
            });
            popup.AppendChild(dropDownBorder);
            root.AppendChild(popup);

            var template = new ControlTemplate(typeof(ComboBox)) { VisualTree = root };
            template.Triggers.Add(DisabledTextTrigger(theme));
            template.Seal();
            return template;
        }

        /// <summary>
        /// Disabled selection text. Apply sets the combo's Foreground as a LOCAL value, which
        /// outranks a template trigger on the combo itself, so the inheritable
        /// TextElement.Foreground is set on the ContentPresenter instead: the TextBlock it
        /// generates inherits from there. Without it a disabled combo (an option switched off by
        /// another, e.g. the JOIN alignment while "Place JOIN on new line" is off) looked exactly
        /// like an active one. No blanket Opacity, for the reason ThemedButton gives.
        /// </summary>
        private static Trigger DisabledTextTrigger(PageTheme theme)
        {
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(TextElement.ForegroundProperty, theme.FgSecondary, "contentPresenter"));
            return disabled;
        }

        private static ControlTemplate BuildToggleTemplate(PageTheme theme)
        {
            var face = new FrameworkElementFactory(typeof(Border), "Bd");
            face.SetValue(Border.BackgroundProperty, theme.Input);
            face.SetValue(Border.BorderBrushProperty, theme.ComboBorder);
            face.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            face.SetValue(Border.CornerRadiusProperty, new CornerRadius(2));

            var arrow = new FrameworkElementFactory(typeof(System.Windows.Shapes.Path), "Arrow");
            arrow.SetValue(System.Windows.Shapes.Path.DataProperty, Geometry.Parse("M 0 0 L 4 4 L 8 0 Z"));
            arrow.SetValue(System.Windows.Shapes.Shape.FillProperty, theme.FgSecondary);
            arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            arrow.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
            face.AppendChild(arrow);

            var template = new ControlTemplate(typeof(ToggleButton)) { VisualTree = face };

            // Disabled face: the read-only input surface, a subtle edge and a faint arrow, so an
            // unavailable dropdown reads as unavailable (the toggle inherits the combo's IsEnabled).
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(Border.BackgroundProperty, theme.InputReadOnly, "Bd"));
            disabled.Setters.Add(new Setter(Border.BorderBrushProperty, theme.Sep, "Bd"));
            disabled.Setters.Add(new Setter(System.Windows.Shapes.Shape.FillProperty, theme.Border, "Arrow"));
            template.Triggers.Add(disabled);

            template.Seal();
            return template;
        }
    }
}
