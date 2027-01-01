using NUnit.Framework;
using Ryujinx.HLE.HOS.Services.Sockets.Bsd;
using Ryujinx.HLE.HOS.Services.Sockets.Bsd.Impl;
using Ryujinx.HLE.HOS.Services.Sockets.Bsd.Types;
using System;
using System.Net.Sockets;

namespace Ryujinx.Tests.HLE
{
    /// <summary>The options console programs set on their connections, on every system the emulator runs on.</summary>
    public class SocketOptionTests
    {
        [TestCase(nameof(BsdSocketOption.SoNoSigpipe), SocketOptionLevel.Socket)]
        [TestCase(nameof(BsdSocketOption.SoUseLoopBack), SocketOptionLevel.Socket)]
        [TestCase(nameof(BsdSocketOption.SoDontRoute), SocketOptionLevel.Socket)]
        [TestCase(nameof(BsdSocketOption.SoKeepAlive), SocketOptionLevel.Socket)]
        [TestCase(nameof(BsdSocketOption.SoReuseAddr), SocketOptionLevel.Socket)]
        [TestCase(nameof(BsdSocketOption.SoReusePort), SocketOptionLevel.Socket)]
        [TestCase(nameof(BsdSocketOption.SoBroadcast), SocketOptionLevel.Socket)]
        [TestCase(nameof(BsdSocketOption.SoLinger), SocketOptionLevel.Socket)]
        [TestCase(nameof(BsdSocketOption.SoOobInline), SocketOptionLevel.Socket)]
        [TestCase(nameof(BsdSocketOption.SoSndBuf), SocketOptionLevel.Socket)]
        [TestCase(nameof(BsdSocketOption.SoRcvBuf), SocketOptionLevel.Socket)]
        [TestCase(nameof(BsdSocketOption.SoSndTimeo), SocketOptionLevel.Socket)]
        [TestCase(nameof(BsdSocketOption.SoRcvTimeo), SocketOptionLevel.Socket)]
        [TestCase(nameof(BsdSocketOption.TcpNoDelay), SocketOptionLevel.Tcp)]
        [TestCase(nameof(BsdSocketOption.TcpKeepIdle), SocketOptionLevel.Tcp)]
        [TestCase(nameof(BsdSocketOption.TcpKeepIntvl), SocketOptionLevel.Tcp)]
        [TestCase(nameof(BsdSocketOption.TcpKeepCnt), SocketOptionLevel.Tcp)]
        public void OptionIsAccepted(string name, SocketOptionLevel level)
        {
            BsdSocketOption option = Enum.Parse<BsdSocketOption>(name);
            ManagedSocket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp, "0");

            try
            {
                byte[] value = new byte[option == BsdSocketOption.SoLinger ? 8 : 4];
                value[0] = 1;

                Assert.That(socket.SetSocketOption(option, level, value), Is.EqualTo(LinuxError.SUCCESS), "set");
                Assert.That(socket.GetSocketOption(option, level, new byte[value.Length]), Is.EqualTo(LinuxError.SUCCESS), "get");
            }
            finally
            {
                socket.Dispose();
            }
        }
    }
}
