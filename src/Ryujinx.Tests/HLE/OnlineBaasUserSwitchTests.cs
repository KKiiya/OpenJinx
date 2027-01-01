using NUnit.Framework;
using Ryujinx.Online;
using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Ryujinx.Tests.HLE
{
    /// <summary>The social data of a user never ends up with another one (a fake server answers).</summary>
    [NonParallelizable]
    public class OnlineBaasUserSwitchTests
    {
        private const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
        private const string First = "aaaaaaaaaaaaaaaa";
        private const string Second = "bbbbbbbbbbbbbbbb";
        private const string Profile = "0000000000000000000000000000cafe";

        private static ManualResetEventSlim _gate;
        private static ManualResetEventSlim _asked;

        // How the fake server takes the answer to a friend request: it never replies to it.
        private static bool _makesTheChange;
        private static bool _changed;
        private static bool _addsTheFriend;
        private static int _answersReceived;

        private sealed class FakeServer : HttpMessageHandler
        {
            protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken token)
            {
                string url = request.RequestUri.ToString();

                if (request.Method == HttpMethod.Patch)
                {
                    _answersReceived++;
                    _changed = _makesTheChange;

                    throw new TaskCanceledException("no answer in time");
                }

                if (url.Contains(First) && _gate != null)
                {
                    _asked.Set();
                    _gate.Wait(5000, token);
                }

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer(url)) };
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(Send(request, token));

            private static string Answer(string url)
            {
                const string Person = "{\"nickname\":\"n\",\"thumbnailUrl\":\"\"}";
                string id = url.Contains(First) ? "00000000000000a1" : "00000000000000b1";

                if (url.Contains("/friends?") && !_addsTheFriend || url.Contains("/friend_requests/inbox") && _changed)
                {
                    return "{\"items\":[]}";
                }

                if (url.Contains("/friends?"))
                {
                    return $"{{\"items\":[{{\"friendId\":\"{id}\",\"friend\":{Person}}}]}}";
                }

                if (url.Contains("/friend_requests/inbox"))
                {
                    return $"{{\"items\":[{{\"id\":\"{id}\",\"senderId\":\"{id}\",\"sender\":{Person},\"state\":\"PENDING\",\"channels\":[\"FRIEND_CODE\"]}}]}}";
                }

                if (url.Contains("/friend_requests/") || url.Contains("/blocks"))
                {
                    return "{\"items\":[]}";
                }

                return $"{{\"id\":\"{id}\",\"nickname\":\"n\",\"thumbnailUrl\":\"\",\"links\":{{\"friendCode\":{{\"id\":\"1\"}}}}}}";
            }
        }

        [SetUp]
        public void SignInToFakeServer()
        {
            _gate = null;
            _makesTheChange = _changed = false;
            _addsTheFriend = true;
            _answersReceived = 0;
            _asked = new ManualResetEventSlim();

            OnlineSession.Configure("127.0.0.1", 1, "none");
            OnlineConfig.SetActiveProfile(Profile);

            Type identityType = typeof(OnlineSession).GetNestedType("Identity", Any);
            object identity = Activator.CreateInstance(identityType, true);
            identityType.GetField("IdToken").SetValue(identity, "x");
            identityType.GetField("ApplicationToken").SetValue(identity, "x");
            identityType.GetField("IdTokenExpiry").SetValue(identity, DateTime.UtcNow.AddHours(1));
            identityType.GetField("IdTokenApplication").SetValue(identity, State(typeof(OnlineSession), "ApplicationId"));

            object session = typeof(OnlineSession).GetField("S", Any).GetValue(null);
            ((IDictionary)State(typeof(OnlineSession), "Identities"))[Profile] = identity;
            session.GetType().GetField("Active").SetValue(session, Profile);

            var clients = (ConcurrentDictionary<string, HttpClient>)typeof(OnlineHttp).GetField("_clients", Any).GetValue(null);
            clients[$"console|{OnlineConfig.NormaliseHost(OnlineBaas.BaasHost)}|127.0.0.1|1|{OnlineSession.ServerKey}"] = new HttpClient(new FakeServer());

            Forget();
        }

        [TearDown]
        public void SignOut()
        {
            Forget();
            OnlineConfig.SetActiveProfile(string.Empty);
            OnlineSession.Configure(string.Empty, 443, null);
        }

        private static object State(Type type, string field)
        {
            object state = type.GetField("S", Any).GetValue(null);

            return state.GetType().GetField(field).GetValue(state);
        }

        private static void Forget()
        {
            OnlineBaas.Detach();
            ((IDictionary)State(typeof(OnlineBaas), "UserCache")).Clear();
        }

        private static string FriendIds => string.Join(",", OnlineBaas.Friends.Select(friend => friend.Id.ToString("x")));

        /// <summary>The user changes while the server still prepares the answer for the first one.</summary>
        private static void AnswerAfterSwitch(Action request)
        {
            OnlineBaas.Attach(First);
            _gate = new ManualResetEventSlim();
            Task pending = Task.Run(request);

            Assert.That(_asked.Wait(5000), Is.True, "the server was not asked");
            OnlineBaas.Attach(Second);
            _gate.Set();
            Assert.That(pending.Wait(5000), Is.True);
        }

        [Test]
        public void AnotherAccountStartsWithoutTheFriendsOfTheFirst()
        {
            OnlineBaas.Attach(First);
            Assert.That(OnlineBaas.SyncFriendList(true), Is.EqualTo(OnlineBaas.Ok));
            Assert.That(FriendIds, Is.EqualTo("a1"));

            OnlineBaas.Detach();
            OnlineBaas.Attach(Second);
            Assert.That(FriendIds, Is.Empty);
        }

        [Test]
        public void ReturningUserFindsTheirFriends()
        {
            OnlineBaas.Attach(First);
            OnlineBaas.SyncFriendList(true);
            OnlineBaas.Attach(Second);
            OnlineBaas.SyncFriendList(true);
            OnlineBaas.Attach(First);
            Assert.That(FriendIds, Is.EqualTo("a1"));
        }

        [Test]
        public void LateFriendListIsDropped()
        {
            AnswerAfterSwitch(() => OnlineBaas.SyncFriendList(true));
            Assert.That(FriendIds, Is.Empty);
        }

        [Test]
        public void LateBlockListIsDropped()
        {
            AnswerAfterSwitch(() => OnlineBaas.SyncBlockList());
            Assert.That(OnlineBaas.BlockListAvailable, Is.False);
        }

        [Test]
        public void LateSettingIsDropped()
        {
            AnswerAfterSwitch(() => OnlineBaas.SyncUserSetting());
            Assert.That(OnlineBaas.OwnUserSetting, Is.Null);
        }

        [Test]
        public void LateFriendRequestsAreDropped()
        {
            AnswerAfterSwitch(() => OnlineBaas.RefreshFriendRequests());
            Assert.That(OnlineBaas.InboxRequests, Is.Empty);
        }

        [TestCase("AUTHORIZED", true, true, true)]
        [TestCase("AUTHORIZED", true, false, false)] // no longer there, but not a friend: withdrawn by the sender
        [TestCase("AUTHORIZED", false, true, false)]
        [TestCase("REJECTED", true, false, true)]
        [TestCase("REJECTED", false, false, false)]
        public void AnswerWithoutReplyIsCheckedAndSentOnce(string state, bool makesTheChange, bool addsTheFriend, bool expected)
        {
            _makesTheChange = makesTheChange;
            _addsTheFriend = addsTheFriend;
            OnlineBaas.Attach(First);
            OnlineBaas.RefreshFriendRequests();
            Assert.That(OnlineBaas.InboxRequests, Has.Count.EqualTo(1));

            Assert.That(OnlineBaas.AnswerFriendRequest(0xA1, state), Is.EqualTo(expected));
            Assert.That(_answersReceived, Is.EqualTo(1));
        }
    }
}
