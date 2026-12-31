using NUnit.Framework;
using Ryujinx.Common.Network;
using Ryujinx.Online;

namespace Ryujinx.Tests.Common
{
    public class OnlineNetworkManagerTests
    {
        [Test]
        public void NormalizeServerUrl_AcceptsHttpsAndLoopbackHttp()
        {
            Assert.That(OnlineNetworkManager.NormalizeServerUrl("https://rustendo.network/"), Is.EqualTo("https://rustendo.network"));
            Assert.That(OnlineNetworkManager.NormalizeServerUrl("  https://pandoproject.net  "), Is.EqualTo("https://pandoproject.net"));
            Assert.That(OnlineNetworkManager.NormalizeServerUrl("http://127.0.0.1:8080/"), Is.EqualTo("http://127.0.0.1:8080"));
            Assert.That(OnlineNetworkManager.NormalizeServerUrl("http://localhost:3000"), Is.EqualTo("http://localhost:3000"));
        }

        [Test]
        public void NormalizeServerUrl_RejectsInsecureRemoteAndInvalidUrls()
        {
            Assert.That(OnlineNetworkManager.NormalizeServerUrl("http://rustendo.network"), Is.Null);
            Assert.That(OnlineNetworkManager.NormalizeServerUrl("https://rustendo.network/?x=1"), Is.Null);
            Assert.That(OnlineNetworkManager.NormalizeServerUrl("https://user:pass@rustendo.network"), Is.Null);
            Assert.That(OnlineNetworkManager.NormalizeServerUrl("not a url"), Is.Null);
        }

        [Test]
        public void DisplayNamesAndDefaults_AreDistinctPerNetwork()
        {
            Assert.That(OnlineNetworkManager.DisplayName(OnlineNetworkKind.OpenPak), Is.EqualTo("OpenPak"));
            Assert.That(OnlineNetworkManager.DisplayName(OnlineNetworkKind.Rustendo), Is.EqualTo("Rustendo"));
            Assert.That(OnlineNetworkManager.DisplayName(OnlineNetworkKind.Pando), Is.EqualTo("Pando"));

            Assert.That(OnlineNetworkManager.DefaultServerUrl(OnlineNetworkKind.Rustendo), Is.EqualTo("https://rustendo.network"));
            Assert.That(OnlineNetworkManager.DefaultServerUrl(OnlineNetworkKind.Pando), Is.EqualTo("https://pandoproject.net"));

            Assert.That(OnlineNetworkManager.BcatSeedFolderName(OnlineNetworkKind.OpenPak), Is.EqualTo("bcat-seed"));
            Assert.That(OnlineNetworkManager.BcatSeedFolderName(OnlineNetworkKind.Rustendo), Is.EqualTo("bcat-seed-rustendo"));
            Assert.That(OnlineNetworkManager.BcatSeedFolderName(OnlineNetworkKind.Pando), Is.EqualTo("bcat-seed-pando"));
            Assert.That(OnlineNetworkManager.BcatSeedFolderName(OnlineNetworkKind.LinkSol), Is.EqualTo("bcat-seed-linksol"));
        }

        [Test]
        public void OpenPakBoot_DoesNotRunWhenRustendoIsActive()
        {
            OnlineNetworkKind previous = OnlineNetworkManager.ActiveNetwork;
            try
            {
                OnlineNetworkManager.SetActiveNetwork(OnlineNetworkKind.Rustendo);
                OnlineBootResult boot = OnlineBoot.Run();
                Assert.That(boot.Enabled, Is.False);
            }
            finally
            {
                OnlineNetworkManager.SetActiveNetwork(previous);
            }
        }

        [Test]
        public void OpenPakBoot_DoesNotRunWhenPandoIsActive()
        {
            OnlineNetworkKind previous = OnlineNetworkManager.ActiveNetwork;
            try
            {
                OnlineNetworkManager.SetActiveNetwork(OnlineNetworkKind.Pando);
                OnlineBootResult boot = OnlineBoot.Run();
                Assert.That(boot.Enabled, Is.False);
                Assert.That(ExternalNetworkClient.PandoPrimaryServerIp, Is.EqualTo("38.7.24.63"));
                Assert.That(ExternalNetworkClient.PandoNatServerIp, Is.EqualTo("18.224.159.34"));
            }
            finally
            {
                OnlineNetworkManager.SetActiveNetwork(previous);
            }
        }

        [Test]
        public void ExternalProfileParsing_HandlesNestedAvatarObjectWithoutThrowing()
        {
            System.Text.Json.Nodes.JsonNode profile = System.Text.Json.Nodes.JsonNode.Parse(
                """{"pid": 123456, "username": "Kiiya", "avatar": {"type": "mii", "url": "/api/avatar/123456"}}""");

            Assert.That(ExternalNetworkClient.TryGetUlong(profile["pid"]), Is.EqualTo(123456UL));
            Assert.That(ExternalNetworkClient.TryGetString(profile["username"]), Is.EqualTo("Kiiya"));
            Assert.That(ExternalNetworkClient.ExtractAvatarUrl(profile), Is.EqualTo("/api/avatar/123456"));

            System.Text.Json.Nodes.JsonNode avatarNoUrl = System.Text.Json.Nodes.JsonNode.Parse(
                """{"pid": "789", "username": "Kiiya", "avatar": {"background": null, "frame": null, "icon": "NSc109"}}""");
            Assert.That(ExternalNetworkClient.TryGetUlong(avatarNoUrl["pid"]), Is.EqualTo(789UL));
            Assert.That(ExternalNetworkClient.ExtractAvatarUrl(avatarNoUrl), Is.EqualTo("/icons/NSc109.png"));
        }

        [Test]
        public void ClampPresenceDescription_StripsControlsAndLimitsUtf8To64Bytes()
        {
            Assert.That(ExternalNetworkClient.ClampPresenceDescription("  Friend\n\troom  "), Is.EqualTo("Friendroom"));
            Assert.That(ExternalNetworkClient.ClampPresenceDescription("   \r\n "), Is.Null);

            string longAscii = new('a', 100);
            string clampedAscii = ExternalNetworkClient.ClampPresenceDescription(longAscii);
            Assert.That(System.Text.Encoding.UTF8.GetByteCount(clampedAscii), Is.LessThanOrEqualTo(64));

            string longUnicode = new('あ', 40); // 3 bytes each = 120 bytes
            string clampedUnicode = ExternalNetworkClient.ClampPresenceDescription(longUnicode);
            Assert.That(System.Text.Encoding.UTF8.GetByteCount(clampedUnicode), Is.LessThanOrEqualTo(64));
            Assert.That(clampedUnicode.Length, Is.EqualTo(21));
        }

        [Test]
        public void ExtractPandoDiscordTicket_ParsesUrlFragmentAndRawHex()
        {
            string ticket = new('a', 64);
            Assert.That(
                ExternalNetworkClient.ExtractPandoDiscordTicket($"https://pandoproject.net/login#discord={ticket}"),
                Is.EqualTo(ticket));
            Assert.That(
                ExternalNetworkClient.ExtractPandoDiscordTicket(ticket.ToUpperInvariant()),
                Is.EqualTo(ticket));
            Assert.That(
                ExternalNetworkClient.ExtractPandoDiscordTicket("not-a-ticket-session-token"),
                Is.Null);
        }

        [Test]
        public void SetActiveNetwork_BlockedWhileGameIsRunning()
        {
            OnlineNetworkKind previous = OnlineNetworkManager.ActiveNetwork;
            var prevApp = Ryujinx.Common.TitleIDs.CurrentApplication.Value;
            try
            {
                Ryujinx.Common.TitleIDs.CurrentApplication.Value = default;
                OnlineNetworkManager.SetActiveNetwork(OnlineNetworkKind.Pando);
                Assert.That(OnlineNetworkManager.ActiveNetwork, Is.EqualTo(OnlineNetworkKind.Pando));

                Ryujinx.Common.TitleIDs.CurrentApplication.Value = "0100152000022000";
                Assert.That(OnlineNetworkManager.IsGameRunning, Is.True);
                OnlineNetworkManager.SetActiveNetwork(OnlineNetworkKind.Rustendo);
                Assert.That(OnlineNetworkManager.ActiveNetwork, Is.EqualTo(OnlineNetworkKind.Pando));
            }
            finally
            {
                Ryujinx.Common.TitleIDs.CurrentApplication.Value = prevApp;
                OnlineNetworkManager.SetActiveNetwork(previous);
            }
        }
    }
}
