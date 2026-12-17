using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace BasaltLauncher
{
    /// <summary>
    /// Removes only old package documentation from the install root after the
    /// installer has placed readably new copies in {app}\Docs. A file is removed
    /// only when its SHA-256 is one of the known released package originals; a
    /// user-edited README or any unknown file is kept. The installer never uses
    /// a wildcard [InstallDelete] and never touches preferences, history,
    /// models, runtime files or user backups.
    /// </summary>
    internal static class LegacyDocsCleanup
    {
        private sealed class KnownDocument
        {
            internal string Name;
            internal string Sha256;
            internal KnownDocument(string name, string sha256)
            {
                Name = name;
                Sha256 = sha256;
            }
        }

        // Old install-root document hashes from released packages:
        // 3.1.17 and the pre-layout 3.1.18 package. New hashes are never added
        // here automatically: only originals already shipped at the root belong.
        private static readonly KnownDocument[] KnownOldDocuments =
        {
            new KnownDocument("README.md", "66a2fb01ad717848ae39bc896d373402a6181bd53f28cd6cd76c347438193c32"),
            new KnownDocument("README.md", "c771a95eada41b0f15b6ecbe59b984f65dc8e26f7af53263b35fa38c2ccd09ba"),
            new KnownDocument("LICENSE", "52ae6fa906cf153e54bc525572171dfce3d6b2c9be82d84048ea8090fc8604b4"),
            new KnownDocument("THIRD_PARTY_NOTICES.md", "684d12825cba308bf011194894b1943ad594da3d6bd70860ef78bf1ecf03f79b"),
            new KnownDocument("guide.html", "56fa45d4b314140830df9c7ed9835ae2628d00c4b35128e943dfca1eda124c2d"),
            new KnownDocument("guide.html", "d52089a937fc3642b2b0d2319a188715e8830f5066a64523e1bdf715068555c8")
        };

        internal static int Run(string installRoot)
        {
            if (string.IsNullOrWhiteSpace(installRoot)) return 2;
            try
            {
                string root = Path.GetFullPath(installRoot.Trim());
                int removed = 0;
                foreach (KnownDocument doc in KnownOldDocuments)
                {
                    string ignored;
                    if (TryCleanupDocument(root, doc.Name, new[] { doc.Sha256 }, out ignored))
                        removed++;
                }
                return 0;
            }
            catch
            {
                return 1;
            }
        }

        internal static bool TryCleanupDocument(string installRoot, string fileName,
            IEnumerable<string> knownOldSha256, out string result)
        {
            result = "";
            try
            {
                if (string.IsNullOrWhiteSpace(installRoot) ||
                    string.IsNullOrWhiteSpace(fileName) ||
                    fileName.IndexOfAny(new[] { '\\', '/', ':', '*' }) >= 0 ||
                    fileName == "." || fileName == "..")
                {
                    result = "invalid arguments";
                    return false;
                }
                string root = Path.GetFullPath(installRoot.Trim());
                string doc = Path.Combine(root, "Docs", fileName);
                string legacy = Path.Combine(root, fileName);
                if (!File.Exists(legacy))
                {
                    result = "no legacy root file";
                    return false;
                }
                if (!IsReadableNewCopy(doc))
                {
                    result = "new Docs copy is missing or unreadable; legacy kept";
                    return false;
                }
                string actual = ComputeSha256(legacy);
                bool known = false;
                if (knownOldSha256 != null)
                {
                    foreach (string expected in knownOldSha256)
                    {
                        if (!string.IsNullOrWhiteSpace(expected) &&
                            string.Equals(actual, expected.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            known = true;
                            break;
                        }
                    }
                }
                if (!known)
                {
                    result = "legacy file hash is not a known old package original; kept";
                    return false;
                }
                File.Delete(legacy);
                result = "removed verified old package copy";
                return true;
            }
            catch (Exception ex)
            {
                result = ex.Message;
                return false;
            }
        }

        private static bool IsReadableNewCopy(string path)
        {
            try
            {
                if (!File.Exists(path)) return false;
                var info = new FileInfo(path);
                if (info.Length <= 0) return false;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite))
                {
                    return stream.ReadByte() >= 0;
                }
            }
            catch
            {
                return false;
            }
        }

        private static string ComputeSha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite))
            {
                byte[] hash = sha.ComputeHash(stream);
                var text = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++)
                    text.Append(hash[i].ToString("x2"));
                return text.ToString();
            }
        }
    }
}