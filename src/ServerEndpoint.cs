using System;
using System.Net;
using System.Net.Sockets;

namespace BasaltLauncher
{
    /// <summary>
    /// One place for the console's local API address. The port is chosen from a
    /// small pool, remembered in prefs, and reused on the next launch so agent
    /// configs keep pointing at the same address.
    /// </summary>
    internal static class ServerEndpoint
    {
        internal const int DefaultPort = 8081;
        internal const int LastPort = 8089;

        private static int port = DefaultPort;

        internal static int Port
        {
            get { return port; }
        }

        internal static string BaseUrl
        {
            get { return BaseUrlFor(port); }
        }

        internal static string ApiBaseUrl
        {
            get { return BaseUrl + "/v1"; }
        }

        internal static string BaseUrlFor(int candidate)
        {
            return "http://127.0.0.1:" + candidate;
        }

        internal static bool InPool(int candidate)
        {
            return candidate >= DefaultPort && candidate <= LastPort;
        }

        internal static void Use(int candidate)
        {
            if (candidate < 1 || candidate > 65535)
            {
                throw new ArgumentOutOfRangeException("candidate");
            }
            port = candidate;
        }

        internal static string PoolLabel
        {
            get { return DefaultPort + "–" + LastPort; }
        }

        /// <summary>
        /// True when the port can be bound. Always probe the wildcard address:
        /// on Windows a non-exclusive listener on 0.0.0.0 still lets a loopback
        /// bind succeed, so probing 127.0.0.1 can wrongly report a busy port as
        /// free. The wildcard probe catches listeners on any local address.
        /// </summary>
        internal static bool IsFree(int candidate)
        {
            if (candidate < 1 || candidate > 65535)
            {
                return false;
            }
            TcpListener listener = null;
            try
            {
                listener = new TcpListener(IPAddress.Any, candidate);
                listener.ExclusiveAddressUse = true;
                listener.Start();
                return true;
            }
            catch (SocketException)
            {
                return false;
            }
            catch (ArgumentException)
            {
                return false;
            }
            finally
            {
                if (listener != null)
                {
                    try { listener.Stop(); }
                    catch { }
                }
            }
        }

        /// <summary>
        /// Keeps the remembered port when it is still free; otherwise walks the
        /// pool from 8081. Returns 0 when the whole pool is taken.
        /// </summary>
        internal static int FirstFree(int preferred)
        {
            if (InPool(preferred) && IsFree(preferred))
            {
                return preferred;
            }
            for (int candidate = DefaultPort; candidate <= LastPort; candidate++)
            {
                if (candidate == preferred)
                {
                    continue;
                }
                if (IsFree(candidate))
                {
                    return candidate;
                }
            }
            return 0;
        }
    }
}
