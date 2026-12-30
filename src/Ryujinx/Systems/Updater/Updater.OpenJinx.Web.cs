using Ryujinx.Common.Configuration;
using Ryujinx.Common.Logging;
using System;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Ryujinx.Ava.Systems
{
    internal static partial class Updater
    {
        // The API of GitHub answers 60 requests an hour for each address, which a VPN shares between many
        // people. The pages of the site have no such limit and tell the same: the newest version, and its
        // files with their checksums.
        private const string OpenPakReleasesFeed = OpenPakReleasesPage + ".atom";

        [GeneratedRegex("/KKiiya/(?:OpenJinx|Ryujinx-OpenPak)/releases/tag/([^\"<>?#]+)")]
        private static partial Regex ReleaseTagInPage();

        private static async Task<OpenJinxRelease> QueryOpenPakReleaseFromWebAsync(OpenJinxUpdateChannel channel)
        {
            using HttpClient http = ConstructHttpClient();
            http.Timeout = TimeSpan.FromSeconds(10);

            using HttpResponseMessage feedResponse = await GetWithLegacyRepoFallbackAsync(http, OpenPakReleasesFeed);
            feedResponse.EnsureSuccessStatusCode();
            string feed = await feedResponse.Content.ReadAsStringAsync();
            OpenJinxRelease newest = null;

            foreach (Match match in ReleaseTagInPage().Matches(feed))
            {
                newest = NewerOf(newest, match.Groups[1].Value, channel);
            }

            if (channel == OpenJinxUpdateChannel.Stable)
            {
                // The feed only has the last releases: enough nightlies push the stable one out of it.
                using HttpResponseMessage latest = await GetWithLegacyRepoFallbackAsync(http, OpenPakReleasesPage + "/latest", HttpCompletionOption.ResponseHeadersRead);
                Match match = ReleaseTagInPage().Match(latest.RequestMessage?.RequestUri?.AbsoluteUri ?? string.Empty);

                if (match.Success)
                {
                    newest = NewerOf(newest, match.Groups[1].Value, channel);
                }
            }

            if (newest is null)
            {
                return null;
            }

            Logger.Info?.Print(LogClass.Application, $"[OpenJinx] Newest {channel} release found without the GitHub API: {newest.Tag}");

            return await ReadChecksumsAssetAsync(http, newest);
        }

        private static OpenJinxRelease NewerOf(OpenJinxRelease newest, string tag, OpenJinxUpdateChannel wanted)
        {
            if (!TryParseReleaseTag(tag, false, out OpenJinxUpdateChannel channel, out Version version,
                    out long date, out long run, out string display) || channel != wanted)
            {
                return newest;
            }

            OpenJinxRelease candidate = new(channel, version, date, run, tag, display, null, null, null, null);

            // Without nightly numbers this compares the versions, so it serves both channels.
            return IsNewerNightly(candidate, newest) ? candidate : newest;
        }

        private static async Task<OpenJinxRelease> ReadChecksumsAssetAsync(HttpClient http, OpenJinxRelease release)
        {
            string files = $"{OpenPakReleasesPage}/download/{release.Tag}/";
            using HttpResponseMessage response = await GetWithLegacyRepoFallbackAsync(http, files + ChecksumsAssetName);

            // Without the list the release still counts, as one whose files are not there yet.
            if (!response.IsSuccessStatusCode)
            {
                return release;
            }

            if (response.RequestMessage?.RequestUri is { } resolved &&
                resolved.AbsolutePath.Contains("/KKiiya/Ryujinx-OpenPak/", StringComparison.OrdinalIgnoreCase))
            {
                files = files.Replace("/KKiiya/OpenJinx/", "/KKiiya/Ryujinx-OpenPak/", StringComparison.OrdinalIgnoreCase);
            }

            int bestPreference = 0;

            foreach ((string name, string hash) in ReadChecksums(await response.Content.ReadAsStringAsync()))
            {
                int preference = AssetPreference(name);

                if (preference > bestPreference)
                {
                    bestPreference = preference;
                    release = release with { AssetName = name, AssetUrl = files + Uri.EscapeDataString(name), Digest = "sha256:" + hash };
                }
            }

            return release;
        }
    }
}
