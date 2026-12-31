using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Net.Sockets;

namespace BasaltLauncher
{
    // Each handset generates its own random bearer. Only its digest is retained.
    internal sealed class KaeloTunnelDevices
    {
        internal sealed class Device
        {
            internal string Digest;
            internal string Id;
            internal DateTime Seen;
            internal readonly Dictionary<TcpClient, bool> Clients = new Dictionary<TcpClient, bool>();
            internal readonly Dictionary<TcpClient, TcpClient> Upstreams = new Dictionary<TcpClient, TcpClient>();
            internal int Chats;
        }

        internal const string PairPath = "/v1/kaelo/pair";
        internal const string PresencePath = "/v1/kaelo/presence";
        private const string Pref = "kaelo_tunnel_grants_v1";
        private readonly object gate = new object();
        private readonly List<Device> grants = new List<Device>();
        private static readonly Regex KeyFormat = new Regex(@"\Abkd-[a-zA-Z0-9_-]{43}\z");
        private string file, epoch, ticket, pending, code;
        private DateTime expires;
        internal Func<DateTime> Clock = () => DateTime.UtcNow;

        private static string Hex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        private static string Hash(string value)
        {
            using (var sha = SHA256.Create()) return Hex(sha.ComputeHash(Encoding.ASCII.GetBytes(value)));
        }

        private static Device FromDigest(string digest)
        {
            return new Device { Digest = digest, Id = Hash(digest).Substring(0, 16) };
        }

        internal void Load(string path, string master)
        {
            lock (gate)
            {
                Cancel();
                foreach (var d in grants) CutOff(d);
                grants.Clear();
                file = path;
                epoch = string.IsNullOrEmpty(master) ? null : Hash(master);
                if (epoch == null) return;
                string raw, error;
                if (!PublicShareCredentials.TryUnprotectSecret(LauncherStorage.ReadValue(file, Pref),
                    Encoding.ASCII.GetBytes(epoch), out raw, out error) || string.IsNullOrEmpty(raw)) return;
                foreach (string part in raw.Split(','))
                    if (grants.Count < 8 && Regex.IsMatch(part, @"\A[0-9a-f]{64}\z") && Find(part) == null)
                        grants.Add(FromDigest(part));
            }
        }

        private bool Save()
        {
            string encrypted, error;
            if (epoch == null || !PublicShareCredentials.TryProtectSecret(
                string.Join(",", grants.ConvertAll(d => d.Digest).ToArray()), Encoding.ASCII.GetBytes(epoch),
                out encrypted, out error)) return false;
            return LauncherStorage.UpdateValues(file, new[] { new KeyValuePair<string, string>(Pref, encrypted) });
        }

        internal string Invite(string host, bool stream)
        {
            lock (gate)
            {
                Cancel();
                if (epoch == null || grants.Count >= 8) return null;
                ticket = PublicShareCredentials.NewPublicApiKey().Substring(4);
                expires = Clock().AddSeconds(120);
                return "basalt://tunnel?v=1&host=" + host + "&mode=" + (stream ? "domain" : "quick") + "&ticket=" + ticket;
            }
        }

        internal void Cancel()
        {
            lock (gate) { ticket = pending = code = null; expires = DateTime.MinValue; }
        }

        internal int Remaining(out string digits)
        {
            lock (gate)
            {
                if (Clock() >= expires) Cancel();
                digits = code;
                return ticket == null ? 0 : Math.Max(1, (int)Math.Ceiling((expires - Clock()).TotalSeconds));
            }
        }

        internal bool Approve(string displayedCode)
        {
            lock (gate)
            {
                if (pending == null || Clock() >= expires || code != displayedCode || grants.Count >= 8) return false;
                var device = FromDigest(pending);
                grants.Add(device);
                if (!Save()) { grants.Remove(device); return false; }
                Cancel();
                return true;
            }
        }

        private Device Find(string digest)
        {
            return grants.Find(d => PublicShareCredentials.FixedTimeEquals(d.Digest, digest));
        }

        // Pair uses a ticket and a fresh device credential in a single redacted Authorization field.
        // No credential is returned to the network. Presence doubles as approval polling.
        internal string Control(bool pair, string auth, out string json)
        {
            json = "{\"error\":\"unauthorized\"}";
            if (auth == null || !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return "401 Unauthorized";
            string key = auth.Substring(7);
            lock (gate)
            {
                if (Clock() >= expires) Cancel();
                if (pair)
                {
                    if (ticket == null || key.Length != 91 || key[43] != '.' ||
                        !PublicShareCredentials.FixedTimeEquals(ticket, key.Substring(0, 43))) return "401 Unauthorized";
                    key = key.Substring(44);
                }
                if (!KeyFormat.IsMatch(key)) return "401 Unauthorized";
                string digest = Hash(key);
                Device device = Find(digest);
                if (pair && pending == null && device == null)
                {
                    pending = digest;
                    byte[] bytes = new byte[4];
                    using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
                    code = (BitConverter.ToUInt32(bytes, 0) % 1000000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
                }
                if (PublicShareCredentials.FixedTimeEquals(pending, digest))
                {
                    json = "{\"status\":\"pending\",\"code\":\"" + code + "\"}";
                    return "202 Accepted";
                }
                if (pair || device == null) return "401 Unauthorized";
                device.Seen = Clock();
                json = "{\"status\":\"approved\",\"device_id\":\"" + device.Id + "\"}";
                return "200 OK";
            }
        }

        internal Device Enter(string auth, TcpClient client, bool chat)
        {
            if (auth == null || !auth.StartsWith("Bearer bkd-", StringComparison.Ordinal) || !KeyFormat.IsMatch(auth.Substring(7))) return null;
            lock (gate)
            {
                var d = Find(Hash(auth.Substring(7)));
                if (d == null) return null;
                d.Seen = Clock();
                d.Clients.Add(client, chat);
                if (chat) d.Chats++;
                return d;
            }
        }

        internal bool BindUpstream(Device d, TcpClient client, TcpClient upstream)
        {
            lock (gate)
            {
                if (!grants.Contains(d)) return false;
                d.Upstreams[client] = upstream;
                return true;
            }
        }

        internal void Leave(Device d, TcpClient client)
        {
            lock (gate)
            {
                bool chat;
                if (d.Clients.TryGetValue(client, out chat) && chat) d.Chats--;
                d.Upstreams.Remove(client);
                d.Clients.Remove(client);
            }
        }

        private static void CutOff(Device d)
        {
            foreach (var upstream in d.Upstreams.Values) { try { upstream.Close(); } catch { } }
            foreach (var client in d.Clients.Keys) { try { client.Close(); } catch { } }
        }

        internal bool Revoke(string id)
        {
            lock (gate)
            {
                int i = grants.FindIndex(item => item.Id == id);
                if (i < 0) return false;
                Device d = grants[i];
                grants.RemoveAt(i);
                if (!Save()) { grants.Insert(i, d); return false; }
                CutOff(d);
                return true;
            }
        }

        internal List<KeyValuePair<string, string>> Rows(bool connected)
        {
            lock (gate)
            {
                var rows = new List<KeyValuePair<string, string>>();
                foreach (var d in grants)
                {
                    bool online = connected && (d.Clients.Count != 0 || (Clock() - d.Seen).TotalSeconds < 35);
                    string state = !online ? UiLanguage.T("离线", "Offline") : d.Chats > 0 ?
                        UiLanguage.T("对话中", "Chatting") : UiLanguage.T("在线", "Online");
                    rows.Add(new KeyValuePair<string, string>(d.Id, d.Id.Substring(0, 8) + "    " + state +
                        (d.Seen == DateTime.MinValue ? "" : "    " + d.Seen.ToLocalTime().ToString("MM-dd HH:mm"))));
                }
                return rows;
            }
        }

        // A LAN client must prove that the proposed destination came from the paired computer
        // before it presents a device credential to a different HTTPS host.
        internal string Route(string id, string nonce, string host, bool stream)
        {
            if (string.IsNullOrEmpty(nonce) || !Regex.IsMatch(nonce, @"\A[0-9a-f]{32}\z") ||
                string.IsNullOrEmpty(host) || !Regex.IsMatch(host, @"\A[a-z0-9.-]+\z")) return null;
            lock (gate)
            {
                Device d = grants.Find(item => item.Id == id);
                if (d == null) return null;
                string mode = stream ? "domain" : "quick";
                string message = "kaelo-route-v1\n" + id + "\n" + nonce + "\n" + host + "\n" + mode;
                using (var mac = new HMACSHA256(Encoding.ASCII.GetBytes(d.Digest)))
                {
                    string proof = Hex(mac.ComputeHash(Encoding.ASCII.GetBytes(message)));
                    return "{\"host\":\"" + host + "\",\"mode\":\"" + mode + "\",\"proof\":\"" + proof + "\"}";
                }
            }
        }
    }
}
