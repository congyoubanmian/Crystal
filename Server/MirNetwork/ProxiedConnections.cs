using System.Collections.Concurrent;
using System.Net;

namespace Server.MirNetwork
{
    /// <summary>
    /// Real client IPs for connections that reach the game port through an in-process gateway
    /// (e.g. the WebSocket gateway for browser clients). Without this every gateway connection would
    /// appear as 127.0.0.1, so MaxIP and IP blocks would apply to all web players together.
    /// The gateway registers its local endpoint before connecting; the server looks it up on accept.
    /// </summary>
    public static class ProxiedConnections
    {
        private static readonly ConcurrentDictionary<string, string> RealAddresses = new ConcurrentDictionary<string, string>();

        public static void Register(EndPoint gatewayLocalEndPoint, string realAddress)
        {
            RealAddresses[gatewayLocalEndPoint.ToString()] = realAddress;
        }

        public static void Unregister(EndPoint gatewayLocalEndPoint)
        {
            RealAddresses.TryRemove(gatewayLocalEndPoint.ToString(), out _);
        }

        /// <summary>Address to use for a remote endpoint: the real client IP if it came through a gateway.</summary>
        public static string ResolveAddress(EndPoint remoteEndPoint)
        {
            if (remoteEndPoint != null && RealAddresses.TryGetValue(remoteEndPoint.ToString(), out var real))
                return real;

            return remoteEndPoint?.ToString().Split(':')[0];
        }
    }
}
