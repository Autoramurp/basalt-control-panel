using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BasaltLauncher
{
    internal enum ModelLibraryFilter
    {
        All,
        FitsThisPc,
        Installed,
        UpdateAvailable,
        ActiveOrPaused
    }

    internal enum ModelLibrarySort
    {
        DefaultOrder,
        SizeAsc,
        SizeDesc,
        RecentlyUpdated
    }

    /// <summary>
    /// Groups quantization variants that share the exact same channel,
    /// publisher, and base/fine-tune family identity. Official and community
    /// builds, distinct fine-tunes, and distinct model generations never merge.
    /// </summary>
    internal sealed class ModelFamilyGroup
    {
        internal readonly string GroupKey;
        internal readonly bool IsCommunity;
        internal readonly string Publisher;
        internal readonly string FamilyId;
        internal readonly string DisplayName;
        internal readonly List<ModelCatalogEntry> Variants = new List<ModelCatalogEntry>();
        internal int SelectedIndex;

        internal ModelFamilyGroup(string groupKey, bool isCommunity, string publisher,
            string familyId, string displayName)
        {
            GroupKey = groupKey;
            IsCommunity = isCommunity;
            Publisher = publisher ?? "";
            FamilyId = familyId ?? "";
            DisplayName = displayName ?? "";
        }

        internal bool HasMultipleVariants
        {
            get { return Variants.Count > 1; }
        }

        internal ModelCatalogEntry SelectedEntry
        {
            get
            {
                if (Variants.Count == 0) return null;
                int idx = Math.Max(0, Math.Min(Variants.Count - 1, SelectedIndex));
                return Variants[idx];
            }
        }

        internal int FindVariantIndex(string packageKey)
        {
            if (string.IsNullOrWhiteSpace(packageKey)) return -1;
            for (int i = 0; i < Variants.Count; i++)
            {
                if (string.Equals(Variants[i].Key, packageKey, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        internal bool ContainsEntry(ModelCatalogEntry entry)
        {
            if (entry == null) return false;
            return FindVariantIndex(entry.Key) >= 0;
        }

        internal string GetPreferenceKey()
        {
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(GroupKey));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8 && i < hash.Length; i++)
                    sb.Append(hash[i].ToString("x2"));
                return "model_lib_variant_" + sb.ToString();
            }
        }

        internal void ResolveDefaultSelection(string modelsFolder,
            Func<string, string> readPreference)
        {
            ResolveDefaultSelection(
                string.IsNullOrWhiteSpace(modelsFolder) ? null : new[] { modelsFolder },
                readPreference);
        }

        internal void ResolveDefaultSelection(IList<string> modelsFolders,
            Func<string, string> readPreference)
        {
            if (Variants.Count == 0)
            {
                SelectedIndex = 0;
                return;
            }
            // 1. Honor explicit user selection saved for this family.
            string savedKey = readPreference != null ? readPreference(GetPreferenceKey()) : null;
            if (!string.IsNullOrWhiteSpace(savedKey))
            {
                int savedIdx = FindVariantIndex(savedKey);
                if (savedIdx >= 0)
                {
                    SelectedIndex = savedIdx;
                    return;
                }
            }
            // 2. Otherwise prefer an installed variant (best recommended order first).
            if (modelsFolders != null && modelsFolders.Count > 0)
            {
                int bestInstalled = -1;
                int bestOrder = int.MaxValue;
                for (int i = 0; i < Variants.Count; i++)
                {
                    if (!ModelCatalogGrouping.IsInstalledAnywhere(Variants[i], modelsFolders)) continue;
                    int order = Variants[i].RecommendedOrder;
                    if (order < bestOrder)
                    {
                        bestOrder = order;
                        bestInstalled = i;
                    }
                }
                if (bestInstalled >= 0)
                {
                    SelectedIndex = bestInstalled;
                    return;
                }
            }
            // 3. Otherwise choose the lowest recommended order.
            int bestIdx = 0;
            int minOrder = Variants[0].RecommendedOrder;
            for (int i = 1; i < Variants.Count; i++)
            {
                if (Variants[i].RecommendedOrder < minOrder)
                {
                    minOrder = Variants[i].RecommendedOrder;
                    bestIdx = i;
                }
            }
            SelectedIndex = bestIdx;
        }
    }

    internal static class ModelCatalogGrouping
    {
        internal static bool IsInstalledAnywhere(ModelCatalogEntry entry, IList<string> modelsFolders)
        {
            if (entry == null || modelsFolders == null) return false;
            for (int i = 0; i < modelsFolders.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(modelsFolders[i]) && entry.IsInstalled(modelsFolders[i]))
                    return true;
            }
            return false;
        }

        internal static string FindInstalledFolder(ModelCatalogEntry entry, IList<string> modelsFolders)
        {
            if (entry == null || modelsFolders == null) return null;
            for (int i = 0; i < modelsFolders.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(modelsFolders[i]) && entry.IsInstalled(modelsFolders[i]))
                    return modelsFolders[i];
            }
            return null;
        }

        internal static bool PersistPreferences = true;
        private static readonly Dictionary<string, string> MemoryPreferences =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal static void ResetMemoryPreferencesForTests()
        {
            MemoryPreferences.Clear();
        }

        internal static string ReadVariantPreference(string prefKey)
        {
            if (string.IsNullOrWhiteSpace(prefKey)) return "";
            string value;
            if (MemoryPreferences.TryGetValue(prefKey, out value)) return value;
            if (!PersistPreferences) return "";
            try
            {
                return LauncherStorage.ReadValue(LauncherStorage.PrefsReadPath, prefKey);
            }
            catch
            {
                return "";
            }
        }

        internal static void SaveVariantPreference(ModelFamilyGroup group, ModelCatalogEntry entry)
        {
            if (group == null || entry == null) return;
            string prefKey = group.GetPreferenceKey();
            MemoryPreferences[prefKey] = entry.Key;
            if (!PersistPreferences) return;
            try
            {
                LauncherStorage.WriteValue(LauncherStorage.PrefsWritePath, prefKey, entry.Key);
            }
            catch
            {
            }
        }

        internal static List<ModelFamilyGroup> BuildGroups(IList<ModelCatalogEntry> entries,
            string modelsFolder, Func<string, string> readPreference = null)
        {
            return BuildGroups(entries,
                string.IsNullOrWhiteSpace(modelsFolder) ? null : new[] { modelsFolder },
                readPreference);
        }

        internal static List<ModelFamilyGroup> BuildGroups(IList<ModelCatalogEntry> entries,
            IList<string> modelsFolders, Func<string, string> readPreference = null)
        {
            var groups = new List<ModelFamilyGroup>();
            var map = new Dictionary<string, ModelFamilyGroup>(StringComparer.OrdinalIgnoreCase);
            if (entries == null) return groups;

            for (int i = 0; i < entries.Count; i++)
            {
                ModelCatalogEntry entry = entries[i];
                if (entry == null) continue;
                string publisher = (entry.Publisher ?? "").Trim().ToLowerInvariant();
                string familyId = string.IsNullOrWhiteSpace(entry.FamilyId)
                    ? entry.Key
                    : entry.FamilyId.Trim().ToLowerInvariant();
                string groupKey = (entry.IsCommunity ? "community" : "official") +
                    "|" + publisher + "|" + familyId;

                ModelFamilyGroup group;
                if (!map.TryGetValue(groupKey, out group))
                {
                    string displayName = !string.IsNullOrWhiteSpace(entry.FamilyDisplayName)
                        ? entry.FamilyDisplayName
                        : entry.DisplayName;
                    group = new ModelFamilyGroup(groupKey, entry.IsCommunity,
                        entry.Publisher, familyId, displayName);
                    map[groupKey] = group;
                    groups.Add(group);
                }
                group.Variants.Add(entry);
            }

            Func<string, string> reader = readPreference ?? ReadVariantPreference;
            for (int i = 0; i < groups.Count; i++)
            {
                groups[i].Variants.Sort(delegate(ModelCatalogEntry a, ModelCatalogEntry b)
                {
                    int c = a.RecommendedOrder.CompareTo(b.RecommendedOrder);
                    if (c != 0) return c;
                    return b.Length.CompareTo(a.Length);
                });
                groups[i].ResolveDefaultSelection(modelsFolders, reader);
            }
            return groups;
        }
    }

    internal static class ModelLibraryQuery
    {
        internal static List<ModelFamilyGroup> Apply(
            IList<ModelFamilyGroup> groups,
            string searchText,
            ModelLibraryFilter filter,
            ModelLibrarySort sort,
            string modelsFolder,
            string activeDownloadKey,
            Func<ModelCatalogEntry, ModelFitAssessment> fitEvaluator)
        {
            return Apply(groups, searchText, filter, sort,
                string.IsNullOrWhiteSpace(modelsFolder) ? null : new[] { modelsFolder },
                activeDownloadKey, fitEvaluator);
        }

        internal static List<ModelFamilyGroup> Apply(
            IList<ModelFamilyGroup> groups,
            string searchText,
            ModelLibraryFilter filter,
            ModelLibrarySort sort,
            IList<string> modelsFolders,
            string activeDownloadKey,
            Func<ModelCatalogEntry, ModelFitAssessment> fitEvaluator)
        {
            var result = new List<ModelFamilyGroup>();
            if (groups == null) return result;
            string needle = (searchText ?? "").Trim();

            for (int i = 0; i < groups.Count; i++)
            {
                ModelFamilyGroup group = groups[i];
                if (group == null || group.Variants.Count == 0) continue;

                if (needle.Length > 0 && !GroupMatchesSearch(group, needle))
                    continue;

                if (filter != ModelLibraryFilter.All &&
                    !GroupMatchesFilter(group, filter, modelsFolders, activeDownloadKey, fitEvaluator))
                    continue;

                result.Add(group);
            }

            if (sort != ModelLibrarySort.DefaultOrder)
            {
                result.Sort(delegate(ModelFamilyGroup a, ModelFamilyGroup b)
                {
                    ModelCatalogEntry ea = a.SelectedEntry;
                    ModelCatalogEntry eb = b.SelectedEntry;
                    if (ea == null && eb == null) return 0;
                    if (ea == null) return 1;
                    if (eb == null) return -1;
                    switch (sort)
                    {
                        case ModelLibrarySort.SizeAsc:
                            return ea.Length.CompareTo(eb.Length);
                        case ModelLibrarySort.SizeDesc:
                            return eb.Length.CompareTo(ea.Length);
                        case ModelLibrarySort.RecentlyUpdated:
                            string da = EffectiveDate(ea);
                            string db = EffectiveDate(eb);
                            return string.Compare(db, da, StringComparison.OrdinalIgnoreCase);
                        default:
                            return 0;
                    }
                });
            }
            return result;
        }

        private static string EffectiveDate(ModelCatalogEntry entry)
        {
            if (!string.IsNullOrWhiteSpace(entry.UpdatedAt)) return entry.UpdatedAt;
            if (!string.IsNullOrWhiteSpace(entry.PublishedAt)) return entry.PublishedAt;
            if (!string.IsNullOrWhiteSpace(entry.AuditDate)) return entry.AuditDate;
            return "";
        }

        private static bool GroupMatchesSearch(ModelFamilyGroup group, string needle)
        {
            if (ContainsIgnoreCase(group.DisplayName, needle) ||
                ContainsIgnoreCase(group.FamilyId, needle) ||
                ContainsIgnoreCase(group.Publisher, needle))
                return true;

            for (int i = 0; i < group.Variants.Count; i++)
            {
                ModelCatalogEntry e = group.Variants[i];
                if (ContainsIgnoreCase(e.DisplayName, needle) ||
                    ContainsIgnoreCase(e.Key, needle) ||
                    ContainsIgnoreCase(e.FileName, needle) ||
                    ContainsIgnoreCase(e.Repository, needle) ||
                    ContainsIgnoreCase(e.BaseModel, needle) ||
                    ContainsIgnoreCase(e.FineTuneSource, needle) ||
                    ContainsIgnoreCase(e.Publisher, needle) ||
                    ContainsIgnoreCase(e.Quantization, needle) ||
                    ContainsIgnoreCase(e.VariantLabel, needle) ||
                    ContainsIgnoreCase(e.Architecture, needle) ||
                    ContainsIgnoreCase(e.Description, needle) ||
                    ContainsIgnoreCase(e.DescriptionEn, needle))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool GroupMatchesFilter(
            ModelFamilyGroup group,
            ModelLibraryFilter filter,
            IList<string> modelsFolders,
            string activeDownloadKey,
            Func<ModelCatalogEntry, ModelFitAssessment> fitEvaluator)
        {
            string primaryFolder = modelsFolders != null && modelsFolders.Count > 0
                ? modelsFolders[0] : null;
            for (int i = 0; i < group.Variants.Count; i++)
            {
                ModelCatalogEntry e = group.Variants[i];
                bool installed = ModelCatalogGrouping.IsInstalledAnywhere(e, modelsFolders);
                switch (filter)
                {
                    case ModelLibraryFilter.Installed:
                        if (installed) return true;
                        break;
                    case ModelLibraryFilter.UpdateAvailable:
                        if (!string.IsNullOrWhiteSpace(primaryFolder) &&
                            e.IsInstalled(primaryFolder) && e.HasUpdate(primaryFolder)) return true;
                        break;
                    case ModelLibraryFilter.ActiveOrPaused:
                        bool active = !string.IsNullOrWhiteSpace(activeDownloadKey) &&
                            string.Equals(e.Key, activeDownloadKey, StringComparison.OrdinalIgnoreCase);
                        bool paused = !installed && !string.IsNullOrWhiteSpace(primaryFolder) &&
                            e.HasPartial(primaryFolder);
                        if (active || paused) return true;
                        break;
                    case ModelLibraryFilter.FitsThisPc:
                        if (fitEvaluator == null) return true;
                        ModelFitAssessment fit = fitEvaluator(e);
                        if (fit != null && fit.FitsThisPc) return true;
                        break;
                    default:
                        return true;
                }
            }
            return false;
        }

        private static bool ContainsIgnoreCase(string text, string needle)
        {
            return !string.IsNullOrEmpty(text) &&
                text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static string FilterLabel(ModelLibraryFilter filter)
        {
            switch (filter)
            {
                case ModelLibraryFilter.FitsThisPc: return UiLanguage.T("适合我的电脑", "Fits this PC");
                case ModelLibraryFilter.Installed: return UiLanguage.T("已安装", "Installed");
                case ModelLibraryFilter.UpdateAvailable: return UiLanguage.T("可更新", "Update available");
                case ModelLibraryFilter.ActiveOrPaused: return UiLanguage.T("下载中 / 已暂停", "Active / paused");
                default: return UiLanguage.T("全部模型", "All models");
            }
        }

        internal static string SortLabel(ModelLibrarySort sort)
        {
            switch (sort)
            {
                case ModelLibrarySort.SizeAsc: return UiLanguage.T("体积从小到大", "Size: smallest");
                case ModelLibrarySort.SizeDesc: return UiLanguage.T("体积从大到小", "Size: largest");
                case ModelLibrarySort.RecentlyUpdated: return UiLanguage.T("最近更新", "Recently updated");
                default: return UiLanguage.T("默认顺序", "Default order");
            }
        }
    }
}
