using System;
using System.Collections.Generic;
using System.IO;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace BasaltLauncher
{
    /// <summary>
    /// Long-lived LAN API keys are secrets. Store them with Windows DPAPI
    /// (current-user scope) and keep the launcher's temporary --api-key-file
    /// readable only by the current user.
    /// </summary>
    internal static class LanCredentials
    {
        internal const string ProtectedKey = "lan_api_key_dpapi";
        internal const string LegacyKey = "lan_api_key";

        internal static bool TryProtect(string plain, out string stored, out string error)
        {
            stored = "";
            error = "";
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(plain ?? "");
                byte[] protectedBytes = ProtectedData.Protect(bytes, null,
                    DataProtectionScope.CurrentUser);
                stored = Convert.ToBase64String(protectedBytes);
                return true;
            }
            catch (Exception ex)
            {
                error = "无法使用 Windows 用户级保护保存 API Key：" + ex.Message;
                return false;
            }
        }

        internal static bool TryUnprotect(string stored, out string plain, out string error)
        {
            plain = "";
            error = "";
            if (string.IsNullOrWhiteSpace(stored))
            {
                return true;
            }
            try
            {
                byte[] protectedBytes = Convert.FromBase64String(stored.Trim());
                byte[] bytes = ProtectedData.Unprotect(protectedBytes, null,
                    DataProtectionScope.CurrentUser);
                plain = Encoding.UTF8.GetString(bytes);
                return true;
            }
            catch (Exception ex)
            {
                error = "无法解密已保存的 API Key，请重新生成：" + ex.Message;
                return false;
            }
        }

        internal static string LoadFromPreferences(string readPath, string writePath,
            out string warning)
        {
            warning = "";
            string protectedValue = LauncherStorage.ReadValue(readPath, ProtectedKey);
            string legacyValue = LauncherStorage.ReadValue(readPath, LegacyKey);
            string key = "";
            bool protectedOk = false;
            if (!string.IsNullOrWhiteSpace(protectedValue))
            {
                string decryptError;
                protectedOk = TryUnprotect(protectedValue, out key, out decryptError);
                if (!protectedOk)
                {
                    warning = decryptError;
                }
            }

            if (string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(legacyValue))
            {
                // A failed decrypt must not destroy the only usable credential.
                key = legacyValue.Trim();
                string stored;
                string protectError;
                if (TryProtect(key, out stored, out protectError) &&
                    LauncherStorage.UpdateValues(writePath, new[]
                    {
                        new KeyValuePair<string, string>(ProtectedKey, stored),
                        new KeyValuePair<string, string>(LegacyKey, "")
                    }))
                {
                    // Migration is complete; the plaintext line is now blank.
                }
                else
                {
                    warning = string.IsNullOrWhiteSpace(protectError)
                        ? "API Key 仍以旧格式保存，迁移受保护值失败。"
                        : protectError;
                }
            }
            else if (protectedOk && !string.IsNullOrWhiteSpace(legacyValue) &&
                !string.IsNullOrWhiteSpace(protectedValue))
            {
                // Prefer the protected copy and remove a stale plaintext copy.
                LauncherStorage.UpdateValues(writePath, new[]
                {
                    new KeyValuePair<string, string>(LegacyKey, "")
                });
            }
            return key == null ? "" : key.Trim();
        }

        internal static bool RestrictFileToCurrentUser(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            try
            {
                WindowsIdentity identity = WindowsIdentity.GetCurrent();
                if (identity == null || identity.User == null) return false;
                var security = new FileSecurity();
                security.SetAccessRuleProtection(true, false);
                security.AddAccessRule(new FileSystemAccessRule(identity.User,
                    FileSystemRights.FullControl, AccessControlType.Allow));
                File.SetAccessControl(path, security);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
