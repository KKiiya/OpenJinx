using NUnit.Framework;
using Ryujinx.Common.Configuration;


namespace Ryujinx.Tests.HLE
{
    /// <summary>
    /// </summary>
    [NonParallelizable]
    public class FriendSamePresenceGroupTests
    {
        private string _previous;
        private ulong _previousGroup;

        [SetUp]
        public void Save()
        {
            _previous = OnlineFriends.CurrentTitleId;
            _previousGroup = OnlineFriends.CurrentPresenceGroupId;
        }

        [TearDown]
        public void Restore()
        {
            OnlineFriends.CurrentTitleId = _previous;
            OnlineFriends.CurrentPresenceGroupId = _previousGroup;
        }

        private static OnlineFriends.Entry Friend(int status, ulong appId)
            => new(101, "a", null, status: status) { AppId = appId };

        [Test]
        public void FriendInAnotherGameIsNotInCurrentGame()
        {
            OnlineFriends.CurrentTitleId = "0100abd01785c000"; // Portal 2
            Assert.That(OnlineFriends.PlaysCurrentGame(Friend(2, 0x0100C2500FC20000)), Is.False); // Splatoon 3
        }

        [Test]
        public void FriendInSameGame()
        {
            OnlineFriends.CurrentTitleId = "0100ABD01785C000";
            Assert.That(OnlineFriends.PlaysCurrentGame(Friend(2, 0x0100ABD01785C000)), Is.True);
        }

        [Test]
        public void OfflineOrNoGameIsNeverInGame()
        {
            OnlineFriends.CurrentTitleId = "0100152000022000"; // MK8
            Assert.That(OnlineFriends.PlaysCurrentGame(Friend(0, 0x0100152000022000)), Is.False);
            Assert.That(OnlineFriends.PlaysCurrentGame(Friend(1, 0)), Is.False);
            OnlineFriends.CurrentTitleId = "";
            Assert.That(OnlineFriends.PlaysCurrentGame(Friend(2, 0x0100152000022000)), Is.False);
        }

        [Test]
        public void Splatoon2RegionalVersions()
        {
            OnlineFriends.CurrentPresenceGroupId = 0;
            OnlineFriends.CurrentTitleId = "0100f8f0000a2000";
            Assert.That(OnlineFriends.PlaysCurrentGame(Friend(2, 0x01003BC0000A0000)), Is.True);
            Assert.That(OnlineFriends.PlaysCurrentGame(Friend(2, 0x01003C700009C000)), Is.True);
            Assert.That(OnlineFriends.PlaysCurrentGame(Friend(2, 0x01003C700009C800)), Is.True);
        }

        [Test]
        public void DeclaredPresenceGroupIsUsed()
        {
            OnlineFriends.CurrentPresenceGroupId = 0x01003C700009C000;
            OnlineFriends.CurrentTitleId = "0100f8f0000a2000";
            Assert.That(OnlineFriends.PlaysCurrentGame(new OnlineFriends.Entry(101, "a", null, status: 2)
            {
                AppId = 0x01003C700009C000,
                PresenceGroupId = 0x01003C700009C000,
            }), Is.True);
            Assert.That(OnlineFriends.PlaysCurrentGame(new OnlineFriends.Entry(101, "a", null, status: 2)
            {
                AppId = 0x0100152000022000,
                PresenceGroupId = 0x0100152000022000,
            }), Is.False);
        }
    }
}
