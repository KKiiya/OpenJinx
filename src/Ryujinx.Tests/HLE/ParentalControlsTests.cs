using NUnit.Framework;
using Ryujinx.Common.Configuration;
using Ryujinx.HLE.HOS;
using Ryujinx.HLE.HOS.SystemState;
using System;
using System.IO;

namespace Ryujinx.Tests.HLE
{
    [NonParallelizable]
    public class ParentalControlsTests
    {
        private const RegionCode Region = RegionCode.USA;
        private const SystemLanguage Language = SystemLanguage.AmericanEnglish;
        private const int Esrb = 3;
        private const int Iarc = 12;

        private string _folder;
        private string _previousFolder;

        [SetUp]
        public void SetUp()
        {
            _folder = Directory.CreateTempSubdirectory("openpak-pctl").FullName;
            _previousFolder = AppDataManager.BaseDirPath;
            SetFolder(_folder);
            ParentalControls.Reload();
        }

        [TearDown]
        public void TearDown()
        {
            SetFolder(_previousFolder);
            ParentalControls.Reload();
            Directory.Delete(_folder, true);
        }

        private static void SetFolder(string folder)
            => typeof(AppDataManager).GetProperty(nameof(AppDataManager.BaseDirPath))!.SetValue(null, folder);

        private static sbyte[] Ratings(params (int Organization, sbyte Age)[] ages)
        {
            sbyte[] ratings = new sbyte[32];

            Array.Fill(ratings, (sbyte)-1);

            foreach ((int organization, sbyte age) in ages)
            {
                ratings[organization] = age;
            }

            return ratings;
        }

        private static bool Restricted(sbyte[] ratings) => ParentalControls.IsRatingRestricted(ratings, Region, Language);

        [Test]
        public void SettingsAreKept()
        {
            ParentalControls.SetCustomSettings(new ParentalControlSettings(13, true, false), Region, Language);
            ParentalControls.SetLevel(ParentalControlLevel.Custom, Region, Language);
            ParentalControls.AddCommunicationApplication(0x0100F8F0000A2000, false);
            ParentalControls.StereoVision = true;
            Assert.That(ParentalControls.SetPin("90901"), Is.True);

            ParentalControls.Reload();

            Assert.That(ParentalControls.Enabled, Is.True);
            Assert.That(ParentalControls.IsPin("90901"), Is.True);
            Assert.That(ParentalControls.IsPin("9090"), Is.False);
            Assert.That(ParentalControls.Level, Is.EqualTo(ParentalControlLevel.Custom));
            Assert.That(ParentalControls.Current, Is.EqualTo(new ParentalControlSettings(13, true, false)));
            Assert.That(ParentalControls.Organization(RegionCode.Japan, Language), Is.EqualTo(Esrb));
            Assert.That(ParentalControls.CommunicationApplications, Has.Length.EqualTo(1));
            Assert.That(ParentalControls.IsStereoVisionRestricted, Is.True);
        }

        [TestCase("123")]
        [TestCase("123456789")]
        [TestCase("12a4")]
        [TestCase("１２３４")]
        public void OtherPinsAreRefused(string pin)
        {
            Assert.That(ParentalControls.SetPin(pin), Is.False);
            Assert.That(ParentalControls.Enabled, Is.False);
        }

        [Test]
        public void NothingIsRestrictedWithoutPin()
        {
            ParentalControls.SetLevel(ParentalControlLevel.YoungChild, Region, Language);

            Assert.That(Restricted(Ratings((Esrb, 17))), Is.False);
            Assert.That(ParentalControls.IsSnsPostRestricted, Is.False);
            Assert.That(ParentalControls.IsFreeCommunicationRestricted(1), Is.False);
            Assert.That(ParentalControls.RestrictedFeatures, Is.Zero);
        }

        [Test]
        public void GamesAboveTheAgeAreRestrictedUntilUnlocked()
        {
            ParentalControls.SetLevel(ParentalControlLevel.Teen, Region, Language);
            ParentalControls.SetPin("9090");

            Assert.That(Restricted(Ratings((Esrb, 17))), Is.True);
            Assert.That(Restricted(Ratings((Esrb, 16))), Is.False);
            Assert.That(Restricted(Ratings()), Is.True);
            Assert.That(Restricted([]), Is.True);

            ParentalControls.Unlock();
            Assert.That(Restricted(Ratings((Esrb, 17))), Is.False);

            ParentalControls.StartSession();
            Assert.That(Restricted(Ratings((Esrb, 17))), Is.True);
        }

        [Test]
        public void OtherRatingsCountWhenTheRegionHasNone()
        {
            Assert.That(ParentalControls.IsAgeAllowed(12, Esrb, Ratings((Iarc, 12), (6, 18))), Is.True);
            Assert.That(ParentalControls.IsAgeAllowed(12, Esrb, Ratings((0, 7), (6, 18))), Is.False);
            Assert.That(ParentalControls.IsAgeAllowed(12, Esrb, Ratings((0, 7), (6, 12))), Is.True);

            // Germany only takes its own.
            Assert.That(ParentalControls.IsAgeAllowed(12, 5, Ratings((Iarc, 3))), Is.False);
        }

        [Test]
        public void GamesAllowedOneByOneOnlyCountForTheCustomLevel()
        {
            ParentalControls.SetPin("9090");
            ParentalControls.SetLevel(ParentalControlLevel.Child, Region, Language);
            ParentalControls.AddCommunicationApplication(1, false);
            Assert.That(ParentalControls.IsFreeCommunicationRestricted(1), Is.True);

            ParentalControls.SetCustomSettings(new ParentalControlSettings(0, false, true), Region, Language);
            ParentalControls.SetLevel(ParentalControlLevel.Custom, Region, Language);
            Assert.That(ParentalControls.IsFreeCommunicationRestricted(1), Is.False);
            Assert.That(ParentalControls.IsFreeCommunicationRestricted(2), Is.True);
        }

        [Test]
        public void DeletingTurnsThemOff()
        {
            ParentalControls.SetLevel(ParentalControlLevel.Child, Region, Language);
            ParentalControls.SetPin("9090");
            ParentalControls.Delete();
            ParentalControls.Reload();

            Assert.That(ParentalControls.Enabled, Is.False);
            Assert.That(ParentalControls.Level, Is.EqualTo(ParentalControlLevel.None));
        }
    }
}
