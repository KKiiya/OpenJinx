using NUnit.Framework;
using Ryujinx.HLE.HOS;
using Ryujinx.HLE.HOS.Services.Am.AppletAE;
using Ryujinx.HLE.HOS.Services.Settings;
using Ryujinx.HLE.HOS.Services.Ssl.SslService;
using Ryujinx.HLE.HOS.Services.Ssl.Types;
using System;
using System.Buffers.Binary;
using System.Security.Authentication;
using System.Threading;

namespace Ryujinx.Tests.HLE
{
    public class HomeMenuTests
    {
        [Test]
        public void PlayTimeLeavesOutTheTimeSuspended()
        {
            RunningApplication application = new();

            application.CountPlayTime(true);
            Thread.Sleep(100);
            application.CountPlayTime(false);

            TimeSpan played = application.TakePlayTime();

            application.CountPlayTime(false);
            Thread.Sleep(100);

            Assert.That(played, Is.GreaterThanOrEqualTo(TimeSpan.FromMilliseconds(90)));
            Assert.That(application.TakePlayTime(), Is.EqualTo(TimeSpan.Zero), "suspended, and the first part already counted");
        }

        [TestCase(0x13, 0x0100000000001043ul)]
        [TestCase(0x17, 0x010000000000100Ful)]
        [TestCase(0x32, 0x010000000000100Ful)]
        [TestCase(0x33, 0x010000000000100Ful)]
        public void WebAppletsHaveTheirProgram(int appletId, ulong programId)
        {
            Assert.That(RealAppletManager.ProgramIdOf((AppletId)appletId), Is.EqualTo(programId));
        }

        [Test]
        public void AddressesTheProgramOpensAreKept()
        {
            const string Video = "https://parentalcontrols-movie-%.cdn.nintendo.net/default/switchpc_en.mp4";

            Assert.That(OpenJinxBranding.Rebrand(Video, "en"), Is.EqualTo(Video));
            Assert.That(OpenJinxBranding.Rebrand("https://support.nintendo.com/switch/", "en"), Is.EqualTo("https://openpak.org"));
        }

        // What the HOME Menu checks before it shows the picture: a PNG with a size.
        [Test]
        public void WirelessCertificationIsAPng()
        {
            byte[] file = WirelessCertification.File;

            Assert.That(file.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }), Is.True);
            Assert.That(BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(16)), Is.GreaterThan(0));
            Assert.That(BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(20)), Is.GreaterThan(0));
        }

        // The version of the interface is in the upper byte.
        [TestCase(0x5000020u, SslProtocols.Tls12)]
        [TestCase(0x5000040u, SslProtocols.Tls13)]
        [TestCase(0x5000060u, SslProtocols.Tls12 | SslProtocols.Tls13)]
        public void SslVersionsCanBeCombined(uint version, SslProtocols expected)
        {
            Assert.That(SslManagedSocketConnection.TranslateSslVersion((SslVersion)version), Is.EqualTo(expected));
        }

        [Test]
        public void PathOfGamePagesIsReadBack()
        {
            string path = Ryujinx.HLE.HOS.Services.Ns.ApplicationDocument.PathOf(0x0100F8F0000A2000, LibHac.Ncm.ContentType.LegalInformation);

            Assert.That(path.Length, Is.LessThan(0x300));
            Assert.That(Ryujinx.HLE.HOS.Services.Ns.ApplicationDocument.TryParsePath(path, out ulong id, out LibHac.Ncm.ContentType type), Is.True);
            Assert.That(id, Is.EqualTo(0x0100F8F0000A2000));
            Assert.That(type, Is.EqualTo(LibHac.Ncm.ContentType.LegalInformation));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("@SystemContent://registered/a.nca")]
        [TestCase("@OpenPakDocument:/0100f8f0000a2000")]
        [TestCase("@OpenPakDocument:/0100f8f0000a2000/1")]
        [TestCase("@OpenPakDocument:/../5")]
        public void OtherPathsAreNotGamePages(string path)
        {
            Assert.That(Ryujinx.HLE.HOS.Services.Ns.ApplicationDocument.TryParsePath(path, out _, out _), Is.False);
        }
    }
}
