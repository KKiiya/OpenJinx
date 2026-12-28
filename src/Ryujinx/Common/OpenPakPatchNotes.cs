using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FluentAvalonia.UI.Controls;
using Ryujinx.Ava.Common.Locale;
using Ryujinx.Ava.UI.Helpers;
using Ryujinx.Common.Configuration;
using Ryujinx.Common.Logging;
using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;

namespace Ryujinx.Ava.Common
{
    /// <summary>
    /// [OpenPak] "What's new" popup, shown once per version on the first launch of a new build.
    ///
    /// A flag file records the version whose notes were last shown. When the running version differs
    /// (comparing the base version, ignoring any "+githash" suffix so a rebuild of the same release
    /// doesn't re-trigger it) the condensed notes are shown and the flag is updated. Deleting
    /// openpak_patchnote_version re-shows them.
    /// </summary>
    public static class OpenPakPatchNotes
    {
        private const string FlagFileName = "openpak_patchnote_version";
        private const string ReleaseUrl = "https://api.github.com/repos/KKiiya/Ryujinx-OpenPak/releases/tags/";
        private const string ReleasesPage = "https://github.com/KKiiya/Ryujinx-OpenPak/releases";

        /// <summary>The same notes, as a page for the browser. A build made by hand may have none.</summary>
        public static string ReleasePage => Ryujinx.Common.ReleaseInformation.IsValid
            ? $"{ReleasesPage}/tag/{ReleaseTag(CurrentVersion())}"
            : ReleasesPage;

        private static string FlagPath => Path.Combine(AppDataManager.BaseDirPath, FlagFileName);

        // The base version (before any "+githash"), so the note isn't re-shown just because the
        // hash changed within the same release.
        private static string CurrentVersion()
        {
            string v = Ryujinx.Common.ReleaseInformation.Version ?? "";
            int plus = v.IndexOf('+');

            return plus >= 0 ? v[..plus] : v;
        }

        // As the workflows name them: v1.1.7, and nightly-1.1.7-20261228-8001 for 1.1.7-nightly.20261228.8001.
        internal static string ReleaseTag(string version)
        {
            string[] parts = version.Split("-nightly.");

            return parts.Length == 2 ? $"nightly-{parts[0]}-{parts[1].Replace('.', '-')}" : $"v{version}";
        }

        /// <summary>True when the running version's notes haven't been shown on this install yet.</summary>
        public static bool ShouldShow()
        {
            try
            {
                string cur = CurrentVersion();
                if (string.IsNullOrEmpty(cur))
                {
                    return false;
                }

                string seen = File.Exists(FlagPath) ? File.ReadAllText(FlagPath).Trim() : "";

                return seen != cur;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Records the running version as "notes seen", so they won't show again until the next
        /// release. Also seeds the flag on a fresh install (no "what's new" the very first time,
        /// once per new version).
        /// </summary>
        public static void MarkShown()
        {
            try
            {
                File.WriteAllText(FlagPath, CurrentVersion());
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.Application, $"[OpenPak] could not write patch-note flag: {ex.Message}");
            }
        }

        private const uint Accent = 0xFF3EE8C8;
        private const uint Divider = 0x33808080;

        /// <summary>
        /// Shows the notes of the GitHub release of this version as a modal dialog, then marks them seen.
        /// Without them (offline, no such release, or GitHub's request limit reached) nothing is shown or marked, so
        /// the next launch tries again.
        /// </summary>
        /// <param name="beforeShow">Runs right before the dialog opens.</param>
        /// <returns>False when the notes could not be loaded or shown.</returns>
        public static async Task<bool> ShowAsync(Action beforeShow = null)
        {
            try
            {
                if (await FetchReleaseAsync() is not { } release)
                {
                    return false;
                }

                beforeShow?.Invoke();

                FAContentDialog dialog = new()
                {
                    Title = release.title,
                    Content = BuildReleaseBody(release.body, release.url),
                    CloseButtonText = LocaleManager.Instance[LocaleKeys.Dialog_OpenPak_PatchNoteButton],
                };

                await ContentDialogHelper.ShowAsync(dialog);
                MarkShown();

                return true;
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.UI, $"[OpenPak] patch-note popup failed: {ex.Message}");

                return false;
            }
        }

        private static async Task<(string title, string body, string url)?> FetchReleaseAsync()
        {
            try
            {
                using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(8) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Ryujinx-OpenPak");
                http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                using HttpResponseMessage response = await http.GetAsync(ReleaseUrl + ReleaseTag(CurrentVersion()));
                response.EnsureSuccessStatusCode();
                using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                JsonElement root = document.RootElement;
                string tag = root.TryGetProperty("tag_name", out JsonElement tagElement) ? tagElement.GetString() ?? "" : "";
                string name = root.TryGetProperty("name", out JsonElement nameElement) ? nameElement.GetString() ?? "" : "";
                string body = root.TryGetProperty("body", out JsonElement bodyElement) ? bodyElement.GetString() ?? "" : "";
                string url = root.TryGetProperty("html_url", out JsonElement urlElement) ? urlElement.GetString() ?? "" : "";
                string title = string.IsNullOrWhiteSpace(name) ? $"What's New: {tag}" : $"What's New: {name}";

                return string.IsNullOrWhiteSpace(body) ? null : (title, body, url);
            }
            catch (Exception ex)
            {
                Logger.Warning?.Print(LogClass.UI, $"[OpenPak] could not load GitHub release notes: {ex.Message}");
                return null;
            }
        }

        private static Control BuildReleaseBody(string markdown, string releaseUrl)
        {
            SolidColorBrush accent = new(Accent);
            SolidColorBrush divider = new(Divider);
            StackPanel root = new() { Margin = new Thickness(2, 0, 2, 0), Spacing = 4 };
            bool firstSection = true;

            foreach (string line in markdown.Replace("\r", "").Split('\n'))
            {
                string text = line.Trim();
                if (text.Length == 0)
                {
                    continue;
                }

                if (text.StartsWith("## ", StringComparison.Ordinal) || text.StartsWith("### ", StringComparison.Ordinal))
                {
                    string heading = text.TrimStart('#', ' ').Trim();
                    root.Children.Add(BuildVersionHeader(heading, firstSection, accent, divider));
                    firstSection = false;
                }
                else
                {
                    if (text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("* ", StringComparison.Ordinal))
                    {
                        text = text[2..].Trim();
                    }
                    root.Children.Add(BuildBullet(text, accent));
                }
            }

            if (Uri.TryCreate(releaseUrl, UriKind.Absolute, out Uri uri) && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            {
                Button link = new()
                {
                    Content = "View release on GitHub",
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 8, 0, 0),
                };
                link.Click += (_, _) => Ryujinx.Common.Helper.OpenHelper.OpenUrl(uri.ToString());
                root.Children.Add(link);
            }

            return new ScrollViewer
            {
                Content = root,
                MaxHeight = 560,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            };
        }

        private static StackPanel BuildVersionHeader(string version, bool first, IBrush accent, IBrush divider)
        {
            TextBlock label = new()
            {
                Text = version,
                FontSize = 16,
                FontWeight = FontWeight.SemiBold,
                Foreground = accent,
                Margin = new Thickness(0, first ? 0 : 14, 0, 2),
            };

            Border line = new()
            {
                Height = 1,
                Background = divider,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 8),
            };

            StackPanel header = new();
            header.Children.Add(label);
            header.Children.Add(line);

            return header;
        }

        private static Grid BuildBullet(string text, IBrush accent)
        {
            TextBlock glyph = new()
            {
                Text = "•",
                FontSize = 14,
                Foreground = accent,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0),
            };

            TextBlock body = new()
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                LineHeight = 20,
            };

            Grid row = new()
            {
                Margin = new Thickness(0, 0, 0, 7),
                ColumnDefinitions =
                {
                    new ColumnDefinition(new GridLength(18)),
                    new ColumnDefinition(GridLength.Star),
                },
            };

            Grid.SetColumn(glyph, 0);
            Grid.SetColumn(body, 1);
            row.Children.Add(glyph);
            row.Children.Add(body);

            return row;
        }
    }
}
