using NUnit.Framework;
using Ryujinx.Common.Configuration;

namespace Ryujinx.Tests.HLE
{
    public class OnlineBaasNsaTests
    {
        private const ulong Pid = 1800000123;
        private const ulong Baas = 0x8f3a5c0e12d4b679;

        [Test]
        public void AcnhOnlyUsesBaasNsaId()
        {
            Assert.That(OnlineBaasNsa.TitleUsesBaasNsa(0x01006F8002326000UL), Is.True);
            Assert.That(OnlineBaasNsa.TitleUsesBaasNsa("01006f8002326000"), Is.True);
            Assert.That(OnlineBaasNsa.TitleUsesBaasNsa("01006F8002326000"), Is.True);
            Assert.That(OnlineBaasNsa.TitleUsesBaasNsa(0x0100C2500FC20000UL), Is.False); // Splatoon 3 : NPLN, inchange
            Assert.That(OnlineBaasNsa.TitleUsesBaasNsa(0x0100152000022000UL), Is.False); // Mario Kart 8 Deluxe
            Assert.That(OnlineBaasNsa.TitleUsesBaasNsa(""), Is.False);
            Assert.That(OnlineBaasNsa.TitleUsesBaasNsa("pas-un-titre"), Is.False);
        }

        [Test]
        public void ChooseAnnouncedNsa()
        {
            Assert.That(OnlineBaasNsa.Choose(0x01006F8002326000UL, Pid, Baas), Is.EqualTo(Baas));
            Assert.That(OnlineBaasNsa.Choose(0x01006F8002326000UL, Pid, 0), Is.EqualTo(Pid));
            Assert.That(OnlineBaasNsa.Choose(0x0100152000022000UL, Pid, Baas), Is.EqualTo(Pid));
        }

        [Test]
        public void ParseHexAcceptsSixteenDigitHexOnly()
        {
            Assert.That(OnlineBaasNsa.ParseHex(" 8F3A5C0E12D4B679 "), Is.EqualTo(Baas));
            Assert.That(OnlineBaasNsa.ParseHex(null), Is.EqualTo(0UL));
            Assert.That(OnlineBaasNsa.ParseHex("8f3a5c0e12d4b67"), Is.EqualTo(0UL));
        }
    }
}
