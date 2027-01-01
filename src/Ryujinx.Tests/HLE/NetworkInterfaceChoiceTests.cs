using NUnit.Framework;
using Ryujinx.HLE.HOS.Services.Sockets.Bsd.Proxy;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Ryujinx.Tests.HLE
{
    public class NetworkInterfaceChoiceTests
    {
        [TestCase("127.0.0.1", true, false)]
        [TestCase("::ffff:127.0.0.1", true, false)]
        [TestCase("203.0.113.1", true, true)]
        [TestCase("203.0.113.1", false, false)]
        [TestCase("::ffff:203.0.113.1", false, false)]
        [TestCase("192.168.1.20", false, true)]
        [TestCase("10.13.0.1", false, true)]
        [TestCase("172.32.0.1", false, false)]
        [TestCase("224.0.0.1", false, true)]
        public void CardIsUsedOnlyForWhatItReaches(string address, bool hasGateway, bool expected)
        {
            Assert.That(DefaultSocket.CanReach(IPAddress.Parse(address), hasGateway), Is.EqualTo(expected));
        }

        [Test]
        public void PageServedByTheEmulatorIsReachedWithAnyCardChosen()
        {
            NetworkInterface[] cards = NetworkInterface.GetAllNetworkInterfaces()
                .Where(card => card.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                               card.GetIPProperties().UnicastAddresses.Any(info => info.Address.AddressFamily == AddressFamily.InterNetwork))
                .ToArray();

            if (cards.Length == 0)
            {
                Assert.Ignore("No network card on this computer");
            }

            TcpListener page = new(IPAddress.Loopback, 0);
            page.Start();

            try
            {
                foreach (NetworkInterface card in cards)
                {
                    DefaultSocket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, card.Id);

                    Assert.DoesNotThrow(() => socket.Connect(page.LocalEndpoint), card.Name);
                    Assert.That(socket.Connected, Is.True);
                    socket.Close();
                }
            }
            finally
            {
                page.Stop();
            }
        }
    }
}
