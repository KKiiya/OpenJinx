using NUnit.Framework;
using Ryujinx.Common.Network;
using Ryujinx.OpenPak;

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
        }

        [Test]
        public void OpenPakBoot_DoesNotRunWhenRustendoIsActive()
        {
            OnlineNetworkKind previous = OnlineNetworkManager.ActiveNetwork;
            try
            {
                OnlineNetworkManager.SetActiveNetwork(OnlineNetworkKind.Rustendo);
                OpenPakBootResult boot = OpenPakBoot.Run();
                Assert.That(boot.Enabled, Is.False);
            }
            finally
            {
                OnlineNetworkManager.SetActiveNetwork(previous);
            }
        }
    }
}
