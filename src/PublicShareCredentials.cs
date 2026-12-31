using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace BasaltLauncher
{
    internal enum PublicTunnelMode
    {
        Quick = 0,
        CustomDomain = 1,
        Funnel = 2
    }

    internal sealed class PublicShareSettingsSnapshot
    {
        internal PublicTunnelMode Mode = PublicTunnelMode.Quick;
        internal string CustomDomain = "";
        internal int CustomOriginPort = PublicShareCredentials.DefaultOriginPort;
        internal string PublicApiKey = "";
        internal bool ApiKeyDecryptFailed;
        internal string ApiKeyWarning = "";
        internal bool RememberTunnelToken;
        internal string SavedTunnelToken = "";
        internal bool HasSavedTunnelToken;
        internal bool TokenDecryptFailed;
        internal string TokenWarning = "";
        internal bool ConsentAcknowledged;
    }

    /// <summary>
    /// Isolated credential & configuration store for Cloudflare Tunnel public sharing.
    /// Completely separate from LAN API keys:
    /// - Public API Key is >= 32 random bytes, stored encrypted with Windows DPAPI (CurrentUser).
    /// - Tunnel Token is NOT persisted by default; only stored DPAPI-encrypted when the user
    ///   explicitly opts in to "Remember token".
    /// - Decrypt failures never degrade to an empty key; callers must require explicit reset.
    /// </summary>
    internal static class PublicShareCredentials
    {
        internal const string ModePrefKey = "public_tunnel_mode";
        internal const string DomainPrefKey = "public_tunnel_domain";
        internal const string OriginPortPrefKey = "public_origin_port";
        internal const string ApiKeyProtectedPrefKey = "public_api_key_dpapi";
        internal const string RememberTokenPrefKey = "public_tunnel_remember_token";
        internal const string TokenProtectedPrefKey = "public_tunnel_token_dpapi";
        internal const string ConsentAckPrefKey = "public_tunnel_consent_ack";

        internal const int DefaultOriginPort = 19081;
        internal const int LastAutoOriginPort = 19180;
        internal const int MinPublicKeyEntropyBytes = 32;

        private static readonly byte[] ApiKeyEntropy =
            Encoding.UTF8.GetBytes("Basalt.PublicApiKey.v1");
        private static readonly byte[] TunnelTokenEntropy =
            Encoding.UTF8.GetBytes("Basalt.CloudflareTunnelToken.v1");

        internal static string NewPublicApiKey()
        {
            byte[] bytes = new byte[MinPublicKeyEntropyBytes];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            string encoded = Convert.ToBase64String(bytes)
                .Replace("+", "-")
                .Replace("/", "_")
                .TrimEnd('=');
            return "bsk-" + encoded;
        }

        internal static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null) return false;
            byte[] ba = Encoding.UTF8.GetBytes(a);
            byte[] bb = Encoding.UTF8.GetBytes(b);
            int diff = ba.Length ^ bb.Length;
            int maxLen = Math.Max(ba.Length, bb.Length);
            for (int i = 0; i < maxLen; i++)
            {
                byte ca = i < ba.Length ? ba[i] : (byte)0;
                byte cb = i < bb.Length ? bb[i] : (byte)0;
                diff |= ca ^ cb;
            }
            return diff == 0 && ba.Length > 0;
        }

        internal static bool TryProtectSecret(string plain, byte[] entropy,
            out string stored, out string error)
        {
            stored = "";
            error = "";
            if (string.IsNullOrEmpty(plain))
            {
                return true;
            }
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(plain);
                byte[] encrypted = ProtectedData.Protect(bytes, entropy,
                    DataProtectionScope.CurrentUser);
                stored = Convert.ToBase64String(encrypted);
                return true;
            }
            catch (Exception ex)
            {
                error = UiLanguage.T(
                    "无法使用 Windows 用户级保护保存凭据：" + ex.Message,
                    "Failed to protect credential with Windows DPAPI: " + ex.Message);
                return false;
            }
        }

        internal static bool TryUnprotectSecret(string stored, byte[] entropy,
            out string plain, out string error)
        {
            plain = "";
            error = "";
            if (string.IsNullOrWhiteSpace(stored))
            {
                return true;
            }
            try
            {
                byte[] encrypted = Convert.FromBase64String(stored.Trim());
                byte[] bytes = ProtectedData.Unprotect(encrypted, entropy,
                    DataProtectionScope.CurrentUser);
                plain = Encoding.UTF8.GetString(bytes);
                return true;
            }
            catch (Exception ex)
            {
                error = UiLanguage.T(
                    "无法解密已保存的凭据，请重新设置：" + ex.Message,
                    "Failed to decrypt saved credential; please reset it: " + ex.Message);
                return false;
            }
        }

        internal static PublicShareSettingsSnapshot Load(string readPath, string writePath)
        {
            var snap = new PublicShareSettingsSnapshot();

            string rawMode = LauncherStorage.ReadValue(readPath, ModePrefKey);
            snap.Mode = string.Equals(rawMode, "funnel", StringComparison.OrdinalIgnoreCase)
                ? PublicTunnelMode.Funnel : string.Equals(rawMode, "custom", StringComparison.OrdinalIgnoreCase)
                ? PublicTunnelMode.CustomDomain
                : PublicTunnelMode.Quick;

            string rawDomain = LauncherStorage.ReadValue(readPath, DomainPrefKey);
            string normalizedDomain;
            string ignoredDomainErr;
            snap.CustomDomain = ValidateCustomDomain(rawDomain, out normalizedDomain, out ignoredDomainErr)
                ? normalizedDomain
                : (rawDomain ?? "").Trim();

            snap.CustomOriginPort = ReadSavedOriginPort(readPath);

            string rawConsent = LauncherStorage.ReadValue(readPath, ConsentAckPrefKey);
            snap.ConsentAcknowledged = rawConsent == "1" ||
                string.Equals(rawConsent, "true", StringComparison.OrdinalIgnoreCase);

            string rawApiKey = LauncherStorage.ReadValue(readPath, ApiKeyProtectedPrefKey);
            if (!string.IsNullOrWhiteSpace(rawApiKey))
            {
                string keyPlain;
                string keyErr;
                if (TryUnprotectSecret(rawApiKey, ApiKeyEntropy, out keyPlain, out keyErr))
                {
                    snap.PublicApiKey = (keyPlain ?? "").Trim();
                    if (snap.PublicApiKey.Length == 0)
                    {
                        snap.ApiKeyDecryptFailed = true;
                        snap.ApiKeyWarning = UiLanguage.T(
                            "已保存的公网 API Key 为空或已损坏，请重置密钥。",
                            "Saved public API key is empty or corrupted; please reset it.");
                    }
                }
                else
                {
                    snap.ApiKeyDecryptFailed = true;
                    snap.ApiKeyWarning = UiLanguage.T(
                        "无法解密已保存的公网 API Key，请点击“重置”生成新密钥。",
                        "Could not decrypt the saved public API key. Click Reset to generate a new key.");
                }
            }

            string rawRemember = LauncherStorage.ReadValue(readPath, RememberTokenPrefKey);
            snap.RememberTunnelToken = rawRemember == "1" ||
                string.Equals(rawRemember, "true", StringComparison.OrdinalIgnoreCase);

            string rawToken = LauncherStorage.ReadValue(readPath, TokenProtectedPrefKey);
            if (snap.RememberTunnelToken && !string.IsNullOrWhiteSpace(rawToken))
            {
                string tokenPlain;
                string tokenErr;
                if (TryUnprotectSecret(rawToken, TunnelTokenEntropy, out tokenPlain, out tokenErr))
                {
                    string trimmed = (tokenPlain ?? "").Trim();
                    if (trimmed.Length > 0)
                    {
                        snap.SavedTunnelToken = trimmed;
                        snap.HasSavedTunnelToken = true;
                    }
                }
                else
                {
                    snap.TokenDecryptFailed = true;
                    snap.TokenWarning = UiLanguage.T(
                        "无法解密已记住的隧道凭据，请重新输入 Tunnel Token。",
                        "Could not decrypt the remembered tunnel token. Please enter it again.");
                }
            }

            return snap;
        }

        internal static int ReadSavedOriginPort(string readPath)
        {
            string rawPort = LauncherStorage.ReadValue(readPath, OriginPortPrefKey);
            int parsed;
            if (int.TryParse((rawPort ?? "").Trim(), NumberStyles.None,
                    CultureInfo.InvariantCulture, out parsed) &&
                parsed >= 1024 && parsed <= 65535)
            {
                return parsed;
            }
            return DefaultOriginPort;
        }

        internal static int LoadOrInitializeOriginPort(string readPath, string writePath)
        {
            string rawPort = LauncherStorage.ReadValue(readPath, OriginPortPrefKey);
            int parsed;
            if (int.TryParse((rawPort ?? "").Trim(), NumberStyles.None,
                    CultureInfo.InvariantCulture, out parsed) &&
                parsed >= 1024 && parsed <= 65535)
            {
                return parsed;
            }
            int chosen = FindFirstFreeOriginPort(DefaultOriginPort, LastAutoOriginPort);
            if (chosen <= 0) chosen = DefaultOriginPort;
            if (!string.IsNullOrWhiteSpace(writePath))
            {
                try
                {
                    LauncherStorage.WriteValue(writePath, OriginPortPrefKey,
                        chosen.ToString(CultureInfo.InvariantCulture));
                }
                catch
                {
                }
            }
            return chosen;
        }

        internal static int FindFirstFreeOriginPort(int start, int end)
        {
            for (int port = start; port <= end; port++)
            {
                if (port == ServerEndpoint.Port || port == WebUiLocalProxy.PreferredPort)
                {
                    continue;
                }
                if (ServerEndpoint.IsFree(port)) return port;
            }
            return 0;
        }

        internal static bool SavePublicApiKey(string writePath, string key, out string error)
        {
            error = "";
            string clean = (key ?? "").Trim();
            if (clean.Length < 32)
            {
                error = UiLanguage.T("公网 API Key 长度不足。", "Public API key is too short.");
                return false;
            }
            string protectedValue;
            if (!TryProtectSecret(clean, ApiKeyEntropy, out protectedValue, out error))
            {
                return false;
            }
            if (!LauncherStorage.UpdateValues(writePath, new[]
            {
                new KeyValuePair<string, string>(ApiKeyProtectedPrefKey, protectedValue)
            }))
            {
                error = UiLanguage.T("无法保存公网 API Key，请检查配置目录写入权限。",
                    "Could not save public API key; check folder write permissions.");
                return false;
            }
            return true;
        }

        internal static bool SaveModeAndDomain(string writePath, PublicTunnelMode mode,
            string customDomain, int originPort)
        {
            var updates = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>(ModePrefKey,
                    mode == PublicTunnelMode.Funnel ? "funnel" : mode == PublicTunnelMode.CustomDomain ? "custom" : "quick"),
                new KeyValuePair<string, string>(DomainPrefKey, (customDomain ?? "").Trim())
            };
            if (originPort >= 1024 && originPort <= 65535)
            {
                updates.Add(new KeyValuePair<string, string>(OriginPortPrefKey,
                    originPort.ToString(CultureInfo.InvariantCulture)));
            }
            return LauncherStorage.UpdateValues(writePath, updates);
        }

        internal static bool SaveConsentAcknowledged(string writePath, bool acknowledged)
        {
            return LauncherStorage.UpdateValues(writePath, new[]
            {
                new KeyValuePair<string, string>(ConsentAckPrefKey, acknowledged ? "1" : "0")
            });
        }

        internal static bool SaveRememberedToken(string writePath, bool remember,
            string plainToken, out string error)
        {
            error = "";
            if (!remember || string.IsNullOrWhiteSpace(plainToken))
            {
                return LauncherStorage.UpdateValues(writePath, new[]
                {
                    new KeyValuePair<string, string>(RememberTokenPrefKey, "0"),
                    new KeyValuePair<string, string>(TokenProtectedPrefKey, "")
                });
            }
            string protectedValue;
            if (!TryProtectSecret(plainToken.Trim(), TunnelTokenEntropy, out protectedValue, out error))
            {
                return false;
            }
            if (!LauncherStorage.UpdateValues(writePath, new[]
            {
                new KeyValuePair<string, string>(RememberTokenPrefKey, "1"),
                new KeyValuePair<string, string>(TokenProtectedPrefKey, protectedValue)
            }))
            {
                error = UiLanguage.T("无法保存隧道凭据，请检查配置目录写入权限。",
                    "Could not save tunnel token; check folder write permissions.");
                return false;
            }
            return true;
        }

        internal static bool ClearRememberedToken(string writePath)
        {
            return LauncherStorage.UpdateValues(writePath, new[]
            {
                new KeyValuePair<string, string>(RememberTokenPrefKey, "0"),
                new KeyValuePair<string, string>(TokenProtectedPrefKey, "")
            });
        }

        internal static bool ValidateCustomDomain(string raw, out string normalized, out string error)
        {
            normalized = "";
            error = "";
            string input = (raw ?? "").Trim();
            if (input.Length == 0)
            {
                error = UiLanguage.T("请填写自有域名，例如 ai.example.com。",
                    "Enter your custom domain, e.g. ai.example.com.");
                return false;
            }
            if (input.IndexOf("://", StringComparison.Ordinal) >= 0)
            {
                error = UiLanguage.T("请只填写纯主机名（不要包含 https:// 或路径）。",
                    "Enter a bare hostname only (omit https:// and any path).");
                return false;
            }
            if (input.IndexOf('/') >= 0 || input.IndexOf('\\') >= 0 ||
                input.IndexOf('?') >= 0 || input.IndexOf('#') >= 0 ||
                input.IndexOf(':') >= 0 || input.IndexOf('@') >= 0 ||
                input.IndexOf('*') >= 0)
            {
                error = UiLanguage.T("域名格式无效，请只填写纯主机名，例如 ai.example.com。",
                    "Invalid hostname. Enter a bare domain such as ai.example.com.");
                return false;
            }
            for (int i = 0; i < input.Length; i++)
            {
                if (char.IsWhiteSpace(input[i]) || input[i] < 0x20 || input[i] > 0x7e)
                {
                    error = UiLanguage.T("域名只能包含英文字母、数字、连字符和点。",
                        "Hostname may contain ASCII letters, digits, hyphens and dots only.");
                    return false;
                }
            }
            string lower = input.ToLowerInvariant().TrimEnd('.');
            if (lower.Length == 0 || lower.Length > 253)
            {
                error = UiLanguage.T("域名长度无效。", "Hostname length is invalid.");
                return false;
            }
            IPAddress parsedIp;
            if (IPAddress.TryParse(lower, out parsedIp))
            {
                error = UiLanguage.T("不能使用 IP 地址，请填写接入 Cloudflare 的域名。",
                    "IP addresses are not supported; enter a domain managed in Cloudflare.");
                return false;
            }
            if (lower == "localhost" || lower.EndsWith(".localhost", StringComparison.Ordinal) ||
                lower.EndsWith(".local", StringComparison.Ordinal) ||
                lower.EndsWith(".internal", StringComparison.Ordinal))
            {
                error = UiLanguage.T("不能使用本地域名，请填写公网自有域名。",
                    "Local hostnames are not allowed; enter a public custom domain.");
                return false;
            }
            if (lower == "trycloudflare.com" ||
                lower.EndsWith(".trycloudflare.com", StringComparison.Ordinal))
            {
                error = UiLanguage.T("trycloudflare.com 属于临时地址，请切换到“临时地址”模式或填写自有域名。",
                    "trycloudflare.com is a temporary domain; switch to Temporary URL or enter your own domain.");
                return false;
            }
            string[] labels = lower.Split('.');
            if (labels.Length < 2)
            {
                error = UiLanguage.T("请填写完整域名，例如 ai.example.com。",
                    "Enter a fully qualified domain such as ai.example.com.");
                return false;
            }
            for (int i = 0; i < labels.Length; i++)
            {
                string label = labels[i];
                if (label.Length == 0 || label.Length > 63 ||
                    label[0] == '-' || label[label.Length - 1] == '-')
                {
                    error = UiLanguage.T("域名格式无效，请检查各段字符。",
                        "Invalid hostname label format.");
                    return false;
                }
                for (int j = 0; j < label.Length; j++)
                {
                    char c = label[j];
                    bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-';
                    if (!ok)
                    {
                        error = UiLanguage.T("域名只能包含英文字母、数字、连字符和点。",
                            "Hostname may contain ASCII letters, digits, hyphens and dots only.");
                        return false;
                    }
                }
            }
            string tld = labels[labels.Length - 1];
            if (tld.Length < 2)
            {
                error = UiLanguage.T("域名后缀无效。", "Invalid top-level domain.");
                return false;
            }
            bool allDigitsTld = true;
            for (int i = 0; i < tld.Length; i++)
            {
                if (!char.IsDigit(tld[i])) { allDigitsTld = false; break; }
            }
            if (allDigitsTld)
            {
                error = UiLanguage.T("域名后缀无效。", "Invalid top-level domain.");
                return false;
            }

            normalized = lower;
            return true;
        }

        internal static bool ValidateTunnelToken(string raw, out string normalized, out string error)
        {
            normalized = "";
            error = "";
            string input = (raw ?? "").Trim();
            if (input.Length == 0)
            {
                error = UiLanguage.T("请粘贴 Cloudflare Tunnel Token。",
                    "Paste your Cloudflare Tunnel Token.");
                return false;
            }
            if (input.IndexOf("cloudflared", StringComparison.OrdinalIgnoreCase) >= 0 ||
                input.IndexOf("service install", StringComparison.OrdinalIgnoreCase) >= 0 ||
                input.IndexOf("--token", StringComparison.OrdinalIgnoreCase) >= 0 ||
                input.IndexOf(' ') >= 0 || input.IndexOf('\t') >= 0 ||
                input.IndexOf('\r') >= 0 || input.IndexOf('\n') >= 0)
            {
                error = UiLanguage.T(
                    "请只粘贴纯 Tunnel Token，不要粘贴完整安装命令（如 cloudflared service install …）。",
                    "Paste only the raw Tunnel Token, not the full install command.");
                return false;
            }
            if (input.Length < 32 || input.Length > 4096)
            {
                error = UiLanguage.T("Tunnel Token 长度异常，请确认已完整复制。",
                    "Tunnel Token length looks invalid; make sure you copied the full token.");
                return false;
            }
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '=' ||
                    c == '+' || c == '/' || c == '.';
                if (!ok)
                {
                    error = UiLanguage.T("Tunnel Token 包含非法字符，请仅粘贴纯 Token 字符串。",
                        "Tunnel Token contains invalid characters; paste the raw token only.");
                    return false;
                }
            }
            normalized = input;
            return true;
        }

        internal static bool IsValidQuickTunnelUrl(string url, out string normalizedHost)
        {
            normalizedHost = "";
            if (string.IsNullOrWhiteSpace(url)) return false;
            Uri uri;
            if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri)) return false;
            if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return false;
            if (!uri.IsDefaultPort) return false;
            if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) ||
                !string.IsNullOrEmpty(uri.Fragment))
            {
                return false;
            }
            if (uri.AbsolutePath != "/" && uri.AbsolutePath != "") return false;
            string host = (uri.Host ?? "").ToLowerInvariant();
            const string suffix = ".trycloudflare.com";
            if (!host.EndsWith(suffix, StringComparison.Ordinal)) return false;
            string sub = host.Substring(0, host.Length - suffix.Length);
            if (sub.Length < 3 || sub.Length > 63 || sub.IndexOf('.') >= 0 ||
                sub[0] == '-' || sub[sub.Length - 1] == '-')
            {
                return false;
            }
            for (int i = 0; i < sub.Length; i++)
            {
                char c = sub[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-';
                if (!ok) return false;
            }
            normalizedHost = host;
            return true;
        }

        internal static string RedactSecrets(string text, params string[] secrets)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string output = text;
            if (secrets != null)
            {
                for (int i = 0; i < secrets.Length; i++)
                {
                    string s = (secrets[i] ?? "").Trim();
                    if (s.Length >= 8)
                    {
                        output = output.Replace(s, "[REDACTED]");
                    }
                }
            }
            // Strip Bearer tokens and long JWT/base64-like tunnel tokens if any appeared.
            output = System.Text.RegularExpressions.Regex.Replace(
                output,
                @"(?i)(authorization\s*:\s*bearer\s+)[^\s""']+",
                "$1[REDACTED]");
            output = System.Text.RegularExpressions.Regex.Replace(
                output,
                @"(?i)(--token\s+|TUNNEL_TOKEN=)[^\s""']+",
                "$1[REDACTED]");
            output = System.Text.RegularExpressions.Regex.Replace(
                output,
                @"\beyJ[A-Za-z0-9_\-=]{24,}\b",
                "[REDACTED_TOKEN]");
            return output;
        }
    }
}
