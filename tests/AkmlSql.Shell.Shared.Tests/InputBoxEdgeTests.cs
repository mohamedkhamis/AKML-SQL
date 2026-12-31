#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;
using AkmlSql.Shell.Shared.Ui.Theme;
using Xunit;

namespace AkmlSql.Shell.Shared.Tests
{
    /// <summary>
    /// UI test 2026-12-29, CC-8: the boxes of the agent window and of Options got a readable edge (SS-9), those of the other
    /// windows kept the separator colour, 1.2 to 1.3:1 in the dark theme. A box that takes input has
    /// <see cref="ThemeTokens.BorderControl"/>, also after it lost the focus or its wrong value.
    /// </summary>
    public sealed class InputBoxEdgeTests
    {
        private static readonly Regex Declared = new Regex(@"(\w+)\s*=\s*new (?:TextBox|PasswordBox)\b", RegexOptions.CultureInvariant);
        private static readonly Regex Initializer = new Regex(@"new (?:TextBox|PasswordBox)\s*\{([^{}]*)\}", RegexOptions.CultureInvariant);

        /// <summary>A box without an edge of its own: the border around it is the edge.</summary>
        private static readonly string[] Frames = { "Formatting/FormatStylesEditorWindow.cs|frame", "History/HistoryToolWindowControl.cs|searchBorder" };

        [Fact]
        public void Every_input_box_has_the_edge_of_a_box()
        {
            var root = SourceRoot();
            var wrong = new List<string>();
            var seen = 0;
            foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                var file = path.Substring(root.Length + 1).Replace('\\', '/');
                var text = File.ReadAllText(path);
                var names = Declared.Matches(text).Cast<Match>().Select(m => m.Groups[1].Value)
                    .Concat(Frames.Where(f => f.StartsWith(file + "|", StringComparison.Ordinal)).Select(f => f.Split('|')[1])).Distinct();
                foreach (var name in names)
                    foreach (Match m in Regex.Matches(text, $@"\b{name}\.SetResourceReference\([\w.]*BorderBrushProperty, ThemeTokens\.(\w+)\)"))
                    {
                        seen++;
                        if (m.Groups[1].Value is nameof(ThemeTokens.BorderDefault) or nameof(ThemeTokens.BorderStrong) or nameof(ThemeTokens.BorderSubtle))
                            wrong.Add($"{file}: {name} has {m.Groups[1].Value}");
                    }
                foreach (Match box in Initializer.Matches(text))
                {
                    var brush = Regex.Match(box.Groups[1].Value, @"BorderBrush = ([\w.]+)").Groups[1].Value;
                    if (brush.Length == 0) continue;
                    seen++;
                    if (brush.EndsWith("ComboBorder", StringComparison.Ordinal) || brush == "boxEdge") continue;
                    wrong.Add($"{file}: a box has {brush}");
                }
            }
            Assert.True(seen >= 15, $"only {seen} boxes were found: the scan reads the source wrongly");
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }

        [Fact]
        public void The_edge_is_readable_on_what_it_stands_on()
        {
            foreach (var (name, palette) in new[] { ("light", ThemePalette.Light), ("dark", ThemePalette.Dark), ("high contrast", ThemePalette.HighContrast) })
                foreach (var surface in new[] { ThemeTokens.SurfaceCanvas, ThemeTokens.SurfacePanel, ThemeTokens.SurfaceInput })
                {
                    var ratio = Contrast(Color(palette, ThemeTokens.BorderControl), Color(palette, surface));
                    Assert.True(ratio >= 3, $"{name}, {surface}: {ratio:0.00}:1");
                }
        }

        private static Color Color(ThemePalette palette, string token) => ((SolidColorBrush)palette.Brushes[token]).Color;

        private static string SourceRoot()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AKML-SQL.slnx"))) dir = dir.Parent;
            return Path.Combine(dir!.FullName, "src", "AkmlSql.Shell.Shared");
        }

        private static double Contrast(Color a, Color b)
        {
            double Channel(byte v) { var c = v / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }
            double Light(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
            var (x, y) = (Light(a), Light(b));
            return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
        }
    }
}
