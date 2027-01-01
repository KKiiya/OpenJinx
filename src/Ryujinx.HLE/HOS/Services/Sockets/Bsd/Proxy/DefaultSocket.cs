using Ryujinx.Common.Utilities;
using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Ryujinx.HLE.HOS.Services.Sockets.Bsd.Proxy
{
    class DefaultSocket : ISocketImpl
    {
        public Socket BaseSocket { get; }

        public EndPoint RemoteEndPoint => BaseSocket.RemoteEndPoint;

        public EndPoint LocalEndPoint => BaseSocket.LocalEndPoint;

        public bool Connected => BaseSocket.Connected;

        public bool IsBound => BaseSocket.IsBound;

        public AddressFamily AddressFamily => BaseSocket.AddressFamily;

        public SocketType SocketType => BaseSocket.SocketType;

        public ProtocolType ProtocolType => BaseSocket.ProtocolType;

        public bool Blocking { get => BaseSocket.Blocking; set => BaseSocket.Blocking = value; }

        public int Available => BaseSocket.Available;

        private readonly string _lanInterfaceId;

        public string LanInterfaceId => _lanInterfaceId;

        public DefaultSocket(Socket baseSocket, string lanInterfaceId)
        {
            _lanInterfaceId = lanInterfaceId;

            BaseSocket = baseSocket;

            DisableUdpConnReset(BaseSocket);
        }

        public DefaultSocket(AddressFamily domain, SocketType type, ProtocolType protocol, string lanInterfaceId)
        {
            _lanInterfaceId = lanInterfaceId;

            BaseSocket = new Socket(domain, type, protocol);

            EnableDualStack(domain, BaseSocket);

            DisableUdpConnReset(BaseSocket);
        }

        // [OpenPak] On Windows a UDP socket raises WSAECONNRESET (10054) on the NEXT recv when a
        // real Switch. Pia's NAT-check / P2P sprays UDP probes (some to ports with no listener),
        // so this spurious reset was surfaced to the game as ECONNRESET, which S2/MK8 read as the
        // network dropping -> it closed the online session -> "A communication error has occurred".
        // SIO_UDP_CONNRESET = false disables it so recv keeps working after an unreachable probe.
        private static void DisableUdpConnReset(Socket socket)
        {
            if (!OperatingSystem.IsWindows() || socket.SocketType != SocketType.Dgram)
            {
                return;
            }

            try
            {
                const int SIO_UDP_CONNRESET = unchecked((int)0x9800000C);

                socket.IOControl(SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null);
            }
            catch (SocketException)
            {
                // Best-effort: ignore if the platform/socket doesn't support this control code.
            }
        }

        // [OpenPak] IPv6 sockets must be dual-stack so the guest can reach an IPv4 target.
        // Our DNS-MITM redirects Nintendo hostnames to an IPv4 server (e.g. a Nintendo service
        // hostname -> 203.0.113.1), and Sfdnsres only ever hands the guest IPv4 addrinfo. But some
        // games' online client opens an AF_INET6 socket and connects to the IPv4 address mapped to
        // ::ffff:203.0.113.1. A default .NET IPv6 socket is V6ONLY, so that connect fails
        // instantly (surfaced to the game as ETIMEDOUT) and the online handshake never starts.
        // Enabling dual-stack makes the mapped-IPv4 connect succeed, matching real-hardware
        // behaviour where the socket layer bridges v4/v6 transparently.
        private static void EnableDualStack(AddressFamily domain, Socket socket)
        {
            if (domain != AddressFamily.InterNetworkV6)
            {
                return;
            }

            try
            {
                socket.DualMode = true;
            }
            catch (SocketException)
            {
                // Best-effort: platform without dual-stack support.
            }
            catch (NotSupportedException)
            {
                // Best-effort: socket type that doesn't support dual-stack.
            }
        }

        private void EnsureNetworkInterfaceBound()
        {
            if (_lanInterfaceId != "0" && !BaseSocket.IsBound)
            {
                (_, UnicastIPAddressInformation ipInfo) = NetworkHelpers.GetLocalInterface(_lanInterfaceId);

                BaseSocket.Bind(new IPEndPoint(ipInfo.Address, 0));
            }
        }

        // The network card chosen in the settings is left aside when the destination cannot be
        // reached from it: the pages the emulator serves itself (loopback), and the internet when
        // that card has no gateway (virtual or unplugged ones). The browser of the console showed
        // "Couldn't display page" (2800-1007) for both.
        private void EnsureNetworkInterfaceBoundFor(EndPoint remoteEP)
        {
            if (_lanInterfaceId == "0" || BaseSocket.IsBound)
            {
                return;
            }

            (IPInterfaceProperties properties, UnicastIPAddressInformation ipInfo) = NetworkHelpers.GetLocalInterface(_lanInterfaceId);

            if (ipInfo == null || (remoteEP is IPEndPoint ip && !CanReach(ip.Address, HasGateway(properties))))
            {
                return;
            }

            BaseSocket.Bind(new IPEndPoint(ipInfo.Address, 0));
        }

        private static bool HasGateway(IPInterfaceProperties properties)
        {
            foreach (GatewayIPAddressInformation gateway in properties.GatewayAddresses)
            {
                if (!gateway.Address.Equals(IPAddress.Any) && !gateway.Address.Equals(IPAddress.IPv6Any))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>If a network card, with a gateway or not, can reach an address.</summary>
        internal static bool CanReach(IPAddress address, bool hasGateway)
        {
            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            if (IPAddress.IsLoopback(address))
            {
                return false;
            }

            return hasGateway || IsLocalNetwork(address);
        }

        private static bool IsLocalNetwork(IPAddress address)
        {
            if (address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal || address.IsIPv6Multicast;
            }

            byte[] b = address.GetAddressBytes();

            return b[0] is 0 or 10 or >= 224 ||
                   (b[0] == 172 && b[1] is >= 16 and <= 31) ||
                   (b[0] == 192 && b[1] == 168) ||
                   (b[0] == 169 && b[1] == 254) ||
                   (b[0] == 100 && b[1] is >= 64 and <= 127);
        }

        public ISocketImpl Accept()
        {
            return new DefaultSocket(BaseSocket.Accept(), _lanInterfaceId);
        }

        public void Bind(EndPoint localEP)
        {
            // NOTE: The guest is able to receive on 0.0.0.0 without it being limited to the chosen network interface.
            // This is because it must get loopback traffic as well. This could allow other network traffic to leak in.

            BaseSocket.Bind(localEP);
        }

        public void Close()
        {
            BaseSocket.Close();
        }

        public void Connect(EndPoint remoteEP)
        {
            EnsureNetworkInterfaceBoundFor(remoteEP);

            BaseSocket.Connect(remoteEP);
        }

        public void Disconnect(bool reuseSocket)
        {
            BaseSocket.Disconnect(reuseSocket);
        }

        public void GetSocketOption(SocketOptionLevel optionLevel, SocketOptionName optionName, byte[] optionValue)
        {
            BaseSocket.GetSocketOption(optionLevel, optionName, optionValue);
        }

        public void Listen(int backlog)
        {
            BaseSocket.Listen(backlog);
        }

        public int Receive(Span<byte> buffer)
        {
            EnsureNetworkInterfaceBound();

            return BaseSocket.Receive(buffer);
        }

        public int Receive(Span<byte> buffer, SocketFlags flags)
        {
            EnsureNetworkInterfaceBound();

            return BaseSocket.Receive(buffer, flags);
        }

        public int Receive(Span<byte> buffer, SocketFlags flags, out SocketError socketError)
        {
            EnsureNetworkInterfaceBound();

            return BaseSocket.Receive(buffer, flags, out socketError);
        }

        public int ReceiveFrom(Span<byte> buffer, SocketFlags flags, ref EndPoint remoteEP)
        {
            EnsureNetworkInterfaceBound();

            // [OpenPak] Same spurious ICMP-induced reset that DisableUdpConnReset neutralises for
            // suppress. A prior sendto to a P2P peer drew back an ICMP error (TTL / transient
            // unreachable), so the NEXT recvfrom on the SHARED P2P socket fails with NetworkReset;
            // S2/MK8 read that as the network dropping and close the online session -> 2618-0006
            // (confirmed 6/6 in a prod capture: 6 network errors == 6 SocketException(10052)). One
            // flaky peer must not kill the socket every peer shares. Swallow it and read the next
            // datagram: the failed call already consumed the queued ICMP error.
            for (int attempt = 0; attempt < 16; attempt++)
            {
                try
                {
                    return BaseSocket.ReceiveFrom(buffer, flags, ref remoteEP);
                }
                catch (SocketException ex) when (
                    ex.SocketErrorCode == SocketError.NetworkReset ||
                    ex.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // transient per-peer ICMP error: drop it and retry the read instead of failing
                }
            }

            // A sustained storm of ICMP errors is unheard of; report "no data yet" (EWOULDBLOCK) so
            // the game simply polls again, never a fatal drop.
            throw new SocketException((int)SocketError.WouldBlock);
        }

        public int Send(ReadOnlySpan<byte> buffer)
        {
            EnsureNetworkInterfaceBound();

            return BaseSocket.Send(buffer);
        }

        public int Send(ReadOnlySpan<byte> buffer, SocketFlags flags)
        {
            EnsureNetworkInterfaceBound();

            return BaseSocket.Send(buffer, flags);
        }

        public int Send(ReadOnlySpan<byte> buffer, SocketFlags flags, out SocketError socketError)
        {
            EnsureNetworkInterfaceBound();

            return BaseSocket.Send(buffer, flags, out socketError);
        }

        public int SendTo(ReadOnlySpan<byte> buffer, SocketFlags flags, EndPoint remoteEP)
        {
            EnsureNetworkInterfaceBound();

            return BaseSocket.SendTo(buffer, flags, remoteEP);
        }

        public bool Poll(int microSeconds, SelectMode mode)
        {
            return BaseSocket.Poll(microSeconds, mode);
        }

        public void SetSocketOption(SocketOptionLevel optionLevel, SocketOptionName optionName, int optionValue)
        {
            BaseSocket.SetSocketOption(optionLevel, optionName, optionValue);
        }

        public void SetSocketOption(SocketOptionLevel optionLevel, SocketOptionName optionName, object optionValue)
        {
            BaseSocket.SetSocketOption(optionLevel, optionName, optionValue);
        }

        public void Shutdown(SocketShutdown how)
        {
            BaseSocket.Shutdown(how);
        }

        public void Dispose()
        {
            BaseSocket.Dispose();
        }
    }
}
