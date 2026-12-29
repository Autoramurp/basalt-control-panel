using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace BasaltLauncher
{
    /// <summary>
    /// Public API address. Only automatic mode may fall back to another port.
    /// </summary>
    internal static class ServerEndpoint
    {
        internal const int DefaultPort = 8081;
        internal const int LastPort = 8089;

        private static int port = DefaultPort;
        internal static int FixedPort { get; private set; }

        internal static bool TryParsePort(string text, out int value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            return int.TryParse(text.Trim(), System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out value) &&
                value >= 1 && value <= 65535;
        }

        internal static void Configure(int fixedPort, int remembered)
        {
            Use(fixedPort != 0 ? fixedPort : InPool(remembered) ? remembered : DefaultPort);
            FixedPort = fixedPort;
        }

        internal static int AvailablePort()
        {
            return FixedPort == 0 ? FirstFree(Port) : IsFree(FixedPort) ? FixedPort : 0;
        }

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
        /// True when the port can be used. Check the OS listener table for any
        /// wildcard/local listener first, then probe 127.0.0.1 exclusively.
        /// Never bind 0.0.0.0 here: a transient wildcard listener makes Windows
        /// Firewall show the "allow public/private network access" prompt for
        /// Basalt Panel every time the port pool is probed.
        /// </summary>
        internal static bool IsFree(int candidate)
        {
            if (candidate < 1 || candidate > 65535)
            {
                return false;
            }
            try
            {
                foreach (IPEndPoint endpoint in
                         IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners())
                {
                    if (endpoint != null && endpoint.Port == candidate)
                    {
                        return false;
                    }
                }
            }
            catch
            {
                // Fall through to the loopback bind probe if enumeration is
                // unavailable on this system.
            }
            TcpListener listener = null;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, candidate);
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
