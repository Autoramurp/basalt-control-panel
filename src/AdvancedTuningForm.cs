using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// The advanced page of the performance tuning dialog. The window is
    /// intentionally the same size as the old spec-only dialog; categories
    /// switch in place so the main tuning page stays compact.
    /// </summary>
    internal sealed class AdvancedTuningForm : B3PageControl
    {
        private static readonly int[] DraftExpertBase =
            { 0, 16, 32, 48, 64, 80, 96, 112, 128 };
        private static readonly int[] MtpMaxTBase =
            { 0, 2, 4, 6, 8, 10, 12, 14, 16 };
        private static readonly int[] MtpWindowBase =
            { 0, 4096, 8192, 16384, 32768, 65536, 131072, 262144, 524288, 1048576 };
        private static readonly int[] AdaptSwapBase =
            { 0, 16, 32, 48, 64, 96, 128, 192, 256 };
        private static readonly int[] ResidentBudgetBase =
            { 0, 4, 8, 12, 16, 24, 32, 48, 64, 96 };
        private static readonly int[] PleInflightBase =
            { 32, 64, 128, 192, 256, 384, 512, 768, 1024, 1536 };
        private static readonly int[] ConversationRamBase =
            { 0, 256, 512, 1024, 1536, 2048, 3072, 4096, 6144, 8192 };
        private static readonly int[] ConversationDiskBase =
            { 0, 512, 1024, 2048, 4096, 8192, 12288, 16384, 32768, 65536 };

        private readonly BasaltModelInfo info;
        private readonly bool supportsDrafterChoice;
        private readonly bool supportsDraftExperts;
        private readonly bool supportsMtpMaxT;
        private readonly bool supportsMtpWindow;
        private readonly bool supportsExpertCache;
        private readonly bool supportsPleIo;
        private readonly bool supportsPleInflight;
        private readonly bool supportsConversationCache;
        private readonly bool supportsRelaxedDrafting;
        private readonly bool supportsLossyRouting;
        private readonly int defaultDraftExperts;

        private readonly string[] drafterValues;
        private readonly string[] drafterLabels;
        private readonly string[] draftExpertLabels;
        private readonly int[] draftExpertValues;
        private readonly string[] mtpMaxTLabels;
        private readonly int[] mtpMaxTValues;
        private readonly string[] mtpWindowLabels;
        private readonly int[] mtpWindowValues;
        private readonly int[] adaptValues;
        private readonly int[] residentBudgetValues;
        private readonly int[] pleInflightValues;
        private readonly int[] conversationRamValues;
        private readonly int[] conversationDiskValues;
        private readonly double[] relaxedValues;
        private readonly string[] relaxedLabels;
        private readonly string[] routePriorValues;
        private readonly string[] routePriorLabels;
        private readonly string[] routeTailSkipValues;
        private readonly string[] routeTailSkipLabels;

        private readonly List<Panel> pages = new List<Panel>();
        private readonly List<string> tabTitles = new List<string>();
        private readonly List<string> tabHints = new List<string>();
        private readonly List<FlatButton> tabs = new List<FlatButton>();
        private readonly UiBufferedPanel pageHost = new UiBufferedPanel();
        private readonly CardPanel contentCard = new CardPanel();
        private readonly Label categoryHeading;
        private readonly Label categoryHint;
        private readonly Panel categoryDivider = new Panel();
        private int currentPageIndex = -1;

        private int drafterIndex;
        private int draftExpertIndex;
        private int mtpMaxTIndex;
        private int mtpWindowIndex;
        private int residentModeIndex;
        private int adaptIndex;
        private int residentBudgetIndex;
        private int pleIoIndex;
        private int pleInflightIndex;
        private int conversationRamIndex;
        private int conversationDiskIndex;
        private int relaxedIndex;
        private int routePriorIndex;
        private int routeTailSkipIndex;
        private OptionPopup activePopup;
        private SetupSelect pleInflightSelect;
        private SetupSelect drafterSelect;
        private SetupSelect draftExpertsSelect;
        private SetupSelect mtpMaxTSelect;
        private SetupSelect mtpWindowSelect;
        private SetupSelect residentModeSelect;
        private SetupSelect residentBudgetSelect;
        private SetupSelect adaptSwapsSelect;
        private SetupSelect relaxedDraftingSelect;
        private SetupSelect routePriorSelect;
        private SetupSelect routeTailSkipSelect;
        private readonly int currentSpec;
        private readonly Dictionary<SetupSelect, Label> rowDetails =
            new Dictionary<SetupSelect, Label>();
        private readonly Dictionary<SetupSelect, string> rowDetailDefaults =
            new Dictionary<SetupSelect, string>();

        public string DrafterValue = "";
        public int DraftExpertsValue;
        public int MtpMaxTValue;
        public int MtpWindowValue = 32768;
        public bool ResidentExpertsValue = true;
        public int AdaptSwapsValue = 96;
        public int ResidentBudgetGibValue;
        public string PleIoValue = "direct";
        public int PleInflightValue = 256;
        private SetupInput poolWorkersInput, slotsInput, minFreeInput;
        public int PoolWorkersValue, ConversationSlotsValue, ConversationMinFreeMibValue;
        public int ConversationCacheMibValue;
        public int ConversationCacheDiskMibValue;
        public double RelaxedDraftingValue;
        public string RoutePriorValue = "";
        public string RouteTailSkipValue = "";

        public AdvancedTuningForm(BasaltModelInfo info, string drafter,
            int draftExperts, int mtpMaxT, int mtpWindow, bool residentExperts,
            int adaptSwaps, int residentBudgetGib, string pleIo, int pleInflight,
            int conversationCacheMib, int conversationCacheDiskMib,
            bool dmtpSupported = true, string root = null,
            int poolWorkers = -1, int slots = -1, int minFreeMib = -1,
            int currentSpec = -1, double relaxedDrafting = 0,
            string routePrior = "", string routeTailSkip = "")
        {
            this.info = info;
            this.currentSpec = currentSpec;
            PoolWorkersValue = poolWorkers;
            ConversationSlotsValue = slots;
            ConversationMinFreeMibValue = minFreeMib;
            supportsDrafterChoice = BasaltModelInspector.SupportsDrafterChoice(info);
            supportsDraftExperts = BasaltModelInspector.SupportsDraftExperts(info);
            supportsMtpMaxT = BasaltModelInspector.SupportsMtpMaxT(info);
            supportsMtpWindow = BasaltModelInspector.SupportsMtpWindow(info);
            supportsExpertCache = BasaltModelInspector.SupportsExpertResidency(info);
            supportsPleIo = BasaltModelInspector.SupportsPleIo(info);
            supportsPleInflight = BasaltModelInspector.SupportsPleInflight(info);
            supportsConversationCache = info != null && info.Valid;
            supportsRelaxedDrafting = EngineTuning.SupportsRelaxedDraftingFlag(info, root);
            supportsLossyRouting = EngineTuning.SupportsLossyRoutingFlags(info, root);
            defaultDraftExperts = BasaltModelInspector.DefaultDraftExperts(info);

            var drafterValueList = new List<string> { "" };
            var drafterLabelList = new List<string> { UiLanguage.T("自动", "Auto") };
            if (info != null && info.Valid && info.HasDflash2)
            {
                drafterValueList.Add("dflash2");
                drafterLabelList.Add("DFlash2");
            }
            if (info != null && info.Valid && info.HasMtp)
            {
                drafterValueList.Add("mtp");
                drafterLabelList.Add("MTP");
            }
            if (info != null && info.Valid && info.HasDmtp && dmtpSupported)
            {
                drafterValueList.Add("dmtp");
                drafterLabelList.Add("DMTP");
            }
            drafterValues = drafterValueList.ToArray();
            drafterLabels = drafterLabelList.ToArray();
            if (drafterValues.Length <= 2)
            {
                // No real choice (one explicit drafter or none): leave the
                // engine's auto decision alone, as before.
                supportsDrafterChoice = false;
            }

            DrafterValue = drafter ?? "";
            DraftExpertsValue = draftExperts;
            MtpMaxTValue = mtpMaxT;
            MtpWindowValue = mtpWindow;
            ResidentExpertsValue = residentExperts;
            AdaptSwapsValue = adaptSwaps;
            ResidentBudgetGibValue = residentBudgetGib;
            PleIoValue = string.Equals(pleIo, "ram", StringComparison.OrdinalIgnoreCase)
                ? "ram" : "direct";
            PleInflightValue = pleInflight;
            ConversationCacheMibValue = conversationCacheMib;
            ConversationCacheDiskMibValue = conversationCacheDiskMib;
            RelaxedDraftingValue = EngineTuning.NormalizeRelaxedDrafting(relaxedDrafting);
            RoutePriorValue = EngineTuning.NormalizeRoutePrior(routePrior);
            RouteTailSkipValue = EngineTuning.NormalizeRouteTailSkip(info, routeTailSkip);

            var relaxedList = new List<double> { 0.0, 0.5, 0.35, 0.3, 0.25 };
            if (RelaxedDraftingValue > 0 && !relaxedList.Exists(x => Math.Abs(x - RelaxedDraftingValue) < 0.001))
                relaxedList.Add(RelaxedDraftingValue);
            relaxedList.Sort(delegate(double a, double b)
            {
                if (a <= 0) return b <= 0 ? 0 : -1;
                if (b <= 0) return 1;
                return b.CompareTo(a);
            });
            relaxedValues = relaxedList.ToArray();
            relaxedLabels = new string[relaxedValues.Length];
            for (int i = 0; i < relaxedValues.Length; i++)
            {
                double val = relaxedValues[i];
                relaxedLabels[i] = val <= 0
                    ? UiLanguage.T("关闭（精确）", "Off (exact)")
                    : Math.Abs(val - 0.5) < 0.001
                        ? "0.5" + UiLanguage.T("（推荐）", " (rec)")
                        : val.ToString("0.##", CultureInfo.InvariantCulture);
            }
            relaxedIndex = 0;
            for (int i = 0; i < relaxedValues.Length; i++)
            {
                if (Math.Abs(relaxedValues[i] - RelaxedDraftingValue) < 0.001) { relaxedIndex = i; break; }
            }

            var priorList = new List<string> { "", "auto", "0.25", "0.5", "1" };
            if (RoutePriorValue.Length > 0 &&
                !priorList.Exists(x => string.Equals(x, RoutePriorValue, StringComparison.OrdinalIgnoreCase)))
                priorList.Add(RoutePriorValue);
            routePriorValues = priorList.ToArray();
            routePriorLabels = new string[routePriorValues.Length];
            string defaultPrior = BasaltModelInspector.DefaultRoutePriorLabel(info);
            for (int i = 0; i < routePriorValues.Length; i++)
            {
                string val = routePriorValues[i];
                routePriorLabels[i] = val.Length == 0
                    ? UiLanguage.T("关闭（无损）", "Off (exact)")
                    : val == "auto"
                        ? (defaultPrior.Length > 0
                            ? UiLanguage.T("自动（", "Auto (") + defaultPrior + ")"
                            : UiLanguage.T("自动", "Auto"))
                        : val;
            }
            routePriorIndex = Math.Max(0, IndexOf(routePriorValues, RoutePriorValue));

            int maxTailSkip = BasaltModelInspector.MaxRouteTailSkip(info);
            var skipList = new List<string> { "", "auto" };
            for (int r = 1; r <= Math.Min(4, maxTailSkip); r++)
                skipList.Add(r.ToString(CultureInfo.InvariantCulture));
            if (RouteTailSkipValue.Length > 0 &&
                !skipList.Exists(x => string.Equals(x, RouteTailSkipValue, StringComparison.OrdinalIgnoreCase)))
                skipList.Add(RouteTailSkipValue);
            routeTailSkipValues = skipList.ToArray();
            routeTailSkipLabels = new string[routeTailSkipValues.Length];
            for (int i = 0; i < routeTailSkipValues.Length; i++)
            {
                string val = routeTailSkipValues[i];
                routeTailSkipLabels[i] = val.Length == 0
                    ? UiLanguage.T("关闭（无损）", "Off (exact)")
                    : val == "auto"
                        ? (maxTailSkip > 0
                            ? UiLanguage.T("自动（", "Auto (") + maxTailSkip + ")"
                            : UiLanguage.T("自动", "Auto"))
                        : val;
            }
            routeTailSkipIndex = Math.Max(0, IndexOf(routeTailSkipValues, RouteTailSkipValue));

            draftExpertValues = BuildIntValues(DraftExpertBase, draftExperts);
            draftExpertLabels = new string[draftExpertValues.Length];
            for (int i = 0; i < draftExpertValues.Length; i++)
            {
                draftExpertLabels[i] = DraftExpertsLabel(draftExpertValues[i]);
            }

            int mtpLimit = BasaltModelInspector.MaxMtpWindowTokens(info);
            mtpMaxT = Math.Max(0, Math.Min(mtpLimit, mtpMaxT));
            mtpMaxTValues = BuildIntValues(Array.FindAll(MtpMaxTBase, n => n <= mtpLimit), mtpMaxT);
            mtpMaxTLabels = new string[mtpMaxTValues.Length];
            for (int i = 0; i < mtpMaxTValues.Length; i++)
            {
                mtpMaxTLabels[i] = mtpMaxTValues[i] == 0
                    ? UiLanguage.T("跟随 spec", "Follow spec")
                    : mtpMaxTValues[i].ToString();
            }

            mtpWindowValues = BuildIntValues(MtpWindowBase,
                Math.Max(0, Math.Min(1048576, mtpWindow)));
            mtpWindowLabels = new string[mtpWindowValues.Length];
            for (int i = 0; i < mtpWindowValues.Length; i++)
            {
                mtpWindowLabels[i] = MtpWindowLabel(mtpWindowValues[i]);
            }

            adaptValues = BuildIntValues(AdaptSwapBase,
                Math.Max(0, Math.Min(4096, adaptSwaps)));
            residentBudgetValues = BuildIntValues(ResidentBudgetBase,
                Math.Max(0, Math.Min(1024, residentBudgetGib)));
            pleInflightValues = BuildIntValues(PleInflightBase,
                Math.Max(1, Math.Min(4096, pleInflight)));
            conversationRamValues = BuildIntValues(ConversationRamBase,
                Math.Max(0, Math.Min(1048576, conversationCacheMib)));
            conversationDiskValues = BuildIntValues(ConversationDiskBase,
                Math.Max(0, Math.Min(1048576, conversationCacheDiskMib)));

            drafterIndex = Math.Max(0, IndexOf(drafterValues, drafter));
            draftExpertIndex = IndexOf(draftExpertValues,
                IsDraftExpertsChoice(draftExperts) ? draftExperts : defaultDraftExperts);
            mtpMaxTIndex = IndexOf(mtpMaxTValues, mtpMaxT);
            mtpWindowIndex = IndexOf(mtpWindowValues,
                Math.Max(0, Math.Min(1048576, mtpWindow)));
            residentModeIndex = residentExperts ? 0 : 1;
            adaptIndex = IndexOf(adaptValues, Math.Max(0, Math.Min(4096, adaptSwaps)));
            residentBudgetIndex = IndexOf(residentBudgetValues,
                Math.Max(0, Math.Min(1024, residentBudgetGib)));
            pleIoIndex = string.Equals(PleIoValue, "ram", StringComparison.OrdinalIgnoreCase)
                ? 1 : 0;
            pleInflightIndex = IndexOf(pleInflightValues,
                Math.Max(1, Math.Min(4096, pleInflight)));
            conversationRamIndex = IndexOf(conversationRamValues,
                Math.Max(0, Math.Min(1048576, conversationCacheMib)));
            conversationDiskIndex = IndexOf(conversationDiskValues,
                Math.Max(0, Math.Min(1048576, conversationCacheDiskMib)));

            Text = UiLanguage.T("性能调优 · 高级", "Performance · advanced");
            ClientSize = new Size(520, 318);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular,
                GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;

            Label pageTitle = AddLabel(this, UiLanguage.T("性能调优 · 高级", "Performance · advanced"),
                18, 8, 360, 26, 14.5F, Color.FromArgb(232, 237, 243), true);
            Label intro = AddLabel(this, "",
                20, 38, 480, 18, 7.2F, DashboardPalette.Muted, false);
            intro.Visible = false;

            contentCard.BackColor = DashboardPalette.CardBack;
            contentCard.B3Style = true;
            contentCard.Radius = 9;
            contentCard.Visible = false;
            Controls.Add(contentCard);

            categoryHeading = AddLabel(contentCard, "", 18, 13, 200, 22, 9.4F,
                DashboardPalette.Ink, true);
            categoryHint = AddLabel(contentCard, "", 220, 14, 320, 20, 7.5F,
                DashboardPalette.Muted, false);
            categoryHint.TextAlign = ContentAlignment.MiddleRight;
            categoryDivider.BackColor = DashboardPalette.InnerLine;
            categoryDivider.Size = new Size(440, 1);
            contentCard.Controls.Add(categoryDivider);

            pageHost.Location = new Point(18, 94);
            pageHost.Size = new Size(484, 150);
            pageHost.BackColor = Color.Transparent;
            pageHost.Visible = false;
            Controls.Add(pageHost);

            if (supportsDrafterChoice || supportsDraftExperts ||
                supportsMtpMaxT || supportsMtpWindow)
            {
                AddPage(UiLanguage.T("投机解码", "Speculative"),
                    UiLanguage.T("草稿模型与注意力窗口", "Drafter & MTP attention window"),
                    BuildSpecPage);
            }
            if (supportsExpertCache)
            {
                AddPage(UiLanguage.T("专家缓存", "Expert cache"),
                    UiLanguage.T("MoE 专家内存驻留与换入", "MoE expert residency & swap"),
                    BuildExpertPage);
            }
            if (EngineTuning.SupportsPoolWorkers(info, root))
            {
                AddPage("CPU",
                    UiLanguage.T("专家卸载 CPU 线程池", "CPU expert worker pool"),
                    page =>
                    {
                        poolWorkersInput = AddNumber(page, 0, 1,
                                UiLanguage.T("CPU 专家线程数", "CPU expert threads"),
                                UiLanguage.T("留空默认；上限 ", "Blank = default; max ") +
                                    Math.Max(Environment.ProcessorCount, poolWorkers), poolWorkers);
                    });
            }
            if (supportsPleIo)
            {
                AddPage(UiLanguage.T("表读取", "PLE"),
                    UiLanguage.T("PLE 嵌入表 I/O 与并行深度", "PLE table I/O & queue depth"),
                    BuildPlePage);
            }
            if (supportsRelaxedDrafting || supportsLossyRouting)
            {
                AddPage(UiLanguage.T("速度加速", "Speed"),
                    UiLanguage.T("采样与溢出专家近似加速", "Approx. speedups for sampling & spill"),
                    BuildSpeedPage);
            }
            if (supportsConversationCache)
            {
                bool slotsSupported = EngineCapabilities.SupportsFlag(root, "conversation-cache-slots");
                bool minFreeSupported = EngineCapabilities.SupportsFlag(root, "conversation-cache-min-free-mib");
                AddPage(UiLanguage.T("会话缓存", "Sessions"),
                    UiLanguage.T("多轮前缀缓存容量与槽位", "Multi-turn prefix cache & slots"),
                    page => BuildConversationPage(page, slotsSupported, minFreeSupported));
            }

            BuildTabs();

            var cancel = MakeButton(UiLanguage.T("取消", "Cancel"),
                336, 272, 76, 30, false);
            cancel.Click += delegate { DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(cancel);
            var save = MakeButton(UiLanguage.T("确定", "OK"),
                432, 272, 70, 30, true);
            save.Click += delegate
            {
                if (!ReadNumber(poolWorkersInput, 1, Math.Max(Environment.ProcessorCount, poolWorkers), true, ref PoolWorkersValue) ||
                    !ReadNumber(slotsInput, 0, int.MaxValue, true, ref ConversationSlotsValue) ||
                    !ReadNumber(minFreeInput, 0, int.MaxValue, true, ref ConversationMinFreeMibValue))
                    return;
                if (supportsDrafterChoice)
                {
                    DrafterValue = drafterValues[drafterIndex];
                }
                if (supportsDraftExperts)
                {
                    DraftExpertsValue = draftExpertValues[draftExpertIndex];
                }
                if (supportsMtpMaxT)
                {
                    MtpMaxTValue = mtpMaxTValues[mtpMaxTIndex];
                }
                if (supportsMtpWindow)
                {
                    MtpWindowValue = mtpWindowValues[mtpWindowIndex];
                }
                if (supportsExpertCache)
                {
                    ResidentExpertsValue = residentModeIndex == 0;
                    AdaptSwapsValue = adaptValues[adaptIndex];
                    ResidentBudgetGibValue = residentBudgetValues[residentBudgetIndex];
                }
                if (supportsPleIo)
                {
                    PleIoValue = pleIoIndex == 1 ? "ram" : "direct";
                    PleInflightValue = supportsPleInflight
                        ? pleInflightValues[pleInflightIndex]
                        : 0;
                }
                if (supportsConversationCache)
                {
                    ConversationCacheMibValue = conversationRamValues[conversationRamIndex];
                    ConversationCacheDiskMibValue =
                        conversationDiskValues[conversationDiskIndex];
                }
                if (supportsRelaxedDrafting)
                {
                    RelaxedDraftingValue = relaxedValues[relaxedIndex];
                }
                if (supportsLossyRouting)
                {
                    RoutePriorValue = routePriorValues[routePriorIndex];
                    RouteTailSkipValue = routeTailSkipValues[routeTailSkipIndex];
                }
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(save);
            AcceptButton = save;
            CancelButton = cancel;
            WorkspaceLayout = delegate(int width, int height)
            {
                pageTitle.Visible = false;
                int cardW = width - 2;
                int tabGap = 8;
                int count = Math.Max(1, tabs.Count);
                for (int i = 0; i < tabs.Count; i++)
                {
                    int next = (i + 1) * (cardW + tabGap) / count;
                    int left = i * (cardW + tabGap) / count;
                    PlaceInPage(tabs[i], 1 + left, 2, next - left - tabGap, 34);
                }

                contentCard.Visible = true;
                if (pageHost.Parent != contentCard)
                {
                    contentCard.Controls.Add(pageHost);
                    pageHost.Visible = true;
                }

                int contentTop = tabs.Count > 0 ? 48 : 4;
                int footer = Math.Max(contentTop + 190, height - 36);
                int availH = footer - contentTop - 14;
                int contentH = Math.Max(190, availH);

                PlaceInPage(contentCard, 1, contentTop, cardW, contentH);
                int padX = 20;
                PlaceInPage(categoryHeading, padX, 14, 180, 22);
                PlaceInPage(categoryHint, 206, 15, Math.Max(60, cardW - 206 - padX), 20);
                int divY = 46;
                PlaceInPage(categoryDivider, padX, divY, cardW - padX * 2, 1);

                int hostTop = divY + 8;
                int hostH = Math.Max(128, contentH - hostTop - 14);
                PlaceInPage(pageHost, 0, hostTop, cardW, hostH);

                int controlW = Math.Max(176, Math.Min(240, (cardW - padX * 2) / 3));
                int controlX = padX + 148 + 12;
                int detailX = controlX + controlW + 16;
                int detailW = Math.Max(80, cardW - detailX - padX);

                foreach (Panel page in pages)
                {
                    if (page.Dock == DockStyle.Fill)
                    {
                        page.Bounds = new Rectangle(0, 0, pageHost.ClientSize.Width, pageHost.ClientSize.Height);
                    }
                    var rowYs = new List<int>();
                    foreach (Control field in page.Controls)
                    {
                        Rectangle r = OriginalBounds(field);
                        int anchorY = r.X == 0 ? r.Y : r.Y + 2;
                        if (!rowYs.Contains(anchorY)) rowYs.Add(anchorY);
                    }
                    rowYs.Sort();
                    int rows = Math.Max(1, rowYs.Count);
                    int rowH = 30;
                    int step = rows >= 4
                        ? Math.Min(48, Math.Max(40, (hostH - 20) / 4))
                        : 52;
                    int startY = 14;

                    foreach (Control field in page.Controls)
                    {
                        Rectangle r = OriginalBounds(field);
                        int anchorY = r.X == 0 ? r.Y : r.Y + 2;
                        int idx = Math.Max(0, rowYs.IndexOf(anchorY));
                        int fy = startY + idx * step;
                        if (r.X == 0)
                        {
                            PlaceInPage(field, padX, fy, 148, rowH);
                        }
                        else if (r.X == 150)
                        {
                            PlaceInPage(field, controlX, fy, controlW, rowH);
                        }
                        else
                        {
                            PlaceInPage(field, detailX, fy, detailW, rowH);
                        }
                    }
                }

                PlaceInPage(intro, 2, footer, Math.Max(120, width - 204), 32);
                PlaceInPage(cancel, width - 184, footer, 84, 32);
                PlaceInPage(save, width - 92, footer, 90, 32);
            };
        }

        private void AddPage(string title, string hint, Action<Panel> build)
        {
            var page = new UiBufferedPanel();
            page.Dock = DockStyle.Fill;
            page.BackColor = Color.Transparent;
            page.Visible = false;
            pageHost.Controls.Add(page);
            build(page);
            pages.Add(page);
            tabTitles.Add(title);
            tabHints.Add(hint);
        }

        private void BuildTabs()
        {
            if (pages.Count == 0)
            {
                return;
            }
            if (pages.Count == 1)
            {
                pageHost.Bounds = new Rectangle(18, 70, 484, 174);
                pageHost.Visible = true;
                ShowPage(0);
                return;
            }

            pageHost.Bounds = new Rectangle(18, 94, 484, 150);
            pageHost.Visible = true;
            int gap = 6;
            int width = (484 - gap * (pages.Count - 1)) / pages.Count;
            for (int i = 0; i < pages.Count; i++)
            {
                int page = i;
                var tab = new FlatButton();
                tab.Text = tabTitles[i];
                tab.Location = new Point(18 + i * (width + gap), 62);
                tab.Size = new Size(width, 26);
                tab.Font = new Font("Microsoft YaHei UI", 7.8F,
                    FontStyle.Regular, GraphicsUnit.Point);
                tab.BorderColor = DashboardPalette.Stroke;
                tab.Cursor = Cursors.Hand;
                tab.Click += delegate { ShowPage(page); };
                Controls.Add(tab);
                tabs.Add(tab);
            }
            ShowPage(0);
        }

        private void ShowPage(int index)
        {
            if (index < 0 || index >= pages.Count)
            {
                return;
            }
            if (currentPageIndex == index) return;
            Action apply = delegate
            {
                currentPageIndex = index;
                for (int i = 0; i < pages.Count; i++)
                {
                    Control page = pages[i];
                    if (i == index)
                    {
                        page.Visible = true;
                        if (page.Dock == DockStyle.Fill)
                        {
                            page.Bounds = new Rectangle(0, 0,
                                pageHost.ClientSize.Width, pageHost.ClientSize.Height);
                        }
                        page.BringToFront();
                    }
                    else
                    {
                        page.Visible = false;
                    }
                }
                pageHost.PerformLayout();
                for (int i = 0; i < tabs.Count; i++)
                {
                    bool selected = i == index;
                    FlatButton tab = tabs[i];
                    // Update the selected tab together with its page.
                    tab.AnimatePalette(
                        selected ? DashboardPalette.SelectionBack : DashboardPalette.CardBack,
                        selected ? DashboardPalette.SelectionBack : DashboardPalette.ButtonHoverBack,
                        selected ? DashboardPalette.SelectionBack : DashboardPalette.ButtonPressedBack,
                        selected ? DashboardPalette.Accent : DashboardPalette.Text,
                        selected ? DashboardPalette.SelectionEdge : DashboardPalette.Line,
                        0);
                }
                if (categoryHeading != null && index >= 0 && index < tabTitles.Count)
                {
                    categoryHeading.Text = tabTitles[index];
                    categoryHint.Text = tabHints[index];
                }
            };
            // Batch repaint without moving a snapshot over the fixed input rows.
            UiPageTransition.TransitionSurface(this, pageHost, apply, 0, false);
        }

        private void BuildSpecPage(Panel page)
        {
            int total = (supportsDrafterChoice ? 1 : 0) +
                (supportsDraftExperts ? 1 : 0) +
                (supportsMtpMaxT ? 1 : 0) +
                (supportsMtpWindow ? 1 : 0);
            int row = 0;
            if (supportsDrafterChoice)
            {
                drafterSelect = AddRow(page, row++, total, UiLanguage.T("草稿器", "Drafter"),
                    UiLanguage.T("单卡可选 DFlash2 / DMTP", "Single-GPU DFlash2 / DMTP"),
                    drafterLabels, drafterIndex, delegate(int index)
                    {
                        drafterIndex = index;
                        UpdateSpecRows();
                    });
            }
            if (supportsDraftExperts)
            {
                draftExpertsSelect = AddRow(page, row++, total, UiLanguage.T("草稿专家", "Draft experts"),
                    DraftExpertsDetail(), draftExpertLabels, draftExpertIndex,
                    delegate(int index)
                    {
                        draftExpertIndex = index;
                    });
            }
            if (supportsMtpMaxT)
            {
                mtpMaxTSelect = AddRow(page, row++, total, UiLanguage.T("MTP 草稿上限", "MTP draft cap"),
                    UiLanguage.T("0 = 跟随投机步长", "0 = follow spec"),
                    mtpMaxTLabels, mtpMaxTIndex, delegate(int index)
                    {
                        mtpMaxTIndex = index;
                    });
            }
            if (supportsMtpWindow)
            {
                mtpWindowSelect = AddRow(page, row++, total, UiLanguage.T("MTP 注意力窗口", "MTP attention window"),
                    UiLanguage.T("0 = 全上下文；默认 32768", "0 = full; default 32768"),
                    mtpWindowLabels, mtpWindowIndex, delegate(int index)
                    {
                        mtpWindowIndex = index;
                    });
            }
            UpdateSpecRows();
        }

        /// <summary>
        /// The draft rows keep the user's values but say when the current
        /// execution path will not use them: speculative decoding switched
        /// off on the main page, or DFlash2 picked instead of the MTP path.
        /// </summary>
        private void UpdateSpecRows()
        {
            bool specOff = currentSpec == 0;
            string drafterNow = drafterValues[
                Math.Max(0, Math.Min(drafterValues.Length - 1, drafterIndex))];
            bool mtpInactive = string.Equals(drafterNow, "dflash2",
                StringComparison.OrdinalIgnoreCase);
            string offHint = UiLanguage.T("投机解码已关闭，暂不使用",
                "Speculative decoding is off");
            string mtpHint = UiLanguage.T("仅启用 MTP 后生效",
                "Only used with the MTP drafter");
            if (drafterSelect != null)
            {
                drafterSelect.Enabled = !specOff;
                SetRowDetail(drafterSelect, specOff ? offHint : null);
            }
            if (draftExpertsSelect != null)
            {
                draftExpertsSelect.Enabled = !specOff;
                SetRowDetail(draftExpertsSelect, specOff ? offHint : null);
            }
            if (mtpMaxTSelect != null)
            {
                mtpMaxTSelect.Enabled = !specOff && !mtpInactive;
                SetRowDetail(mtpMaxTSelect, specOff ? offHint : mtpInactive ? mtpHint : null);
            }
            if (mtpWindowSelect != null)
            {
                mtpWindowSelect.Enabled = !specOff && !mtpInactive;
                SetRowDetail(mtpWindowSelect, specOff ? offHint : mtpInactive ? mtpHint : null);
            }
        }

        private void SetRowDetail(SetupSelect select, string overrideText)
        {
            Label label;
            if (select == null || !rowDetails.TryGetValue(select, out label))
            {
                return;
            }
            string original;
            rowDetailDefaults.TryGetValue(select, out original);
            bool overridden = !string.IsNullOrEmpty(overrideText);
            label.Text = overridden ? overrideText : (original ?? "");
            label.ForeColor = overridden
                ? DashboardPalette.Warning
                : DashboardPalette.Muted;
        }

        internal bool DrafterRowEnabled
        {
            get { return drafterSelect != null && drafterSelect.Enabled; }
        }

        internal bool MtpRowsEnabled
        {
            get
            {
                return mtpMaxTSelect != null && mtpMaxTSelect.Enabled &&
                    (mtpWindowSelect == null || mtpWindowSelect.Enabled);
            }
        }

        private void BuildExpertPage(Panel page)
        {
            residentModeIndex = ResidentExpertsValue ? 0 : 1;
            residentModeSelect = AddRow(page, 0, 3,
                UiLanguage.T("缓存方式", "Cache mode"),
                UiLanguage.T("常驻更快；映射更省内存",
                    "Resident faster; mmap saves RAM"),
                new[]
                {
                    UiLanguage.T("常驻内存", "Resident RAM"),
                    UiLanguage.T("文件映射", "File mapping")
                }, residentModeIndex, delegate(int index)
                {
                    residentModeIndex = index;
                    UpdateExpertRows();
                });
            adaptSwapsSelect = AddRow(page, 1, 3,
                UiLanguage.T("换入批量", "Swap batch"),
                UiLanguage.T("0 = 关闭；默认 96",
                    "0 = off; default 96"),
                AdaptSwapLabels(adaptValues), adaptIndex,
                delegate(int index)
                {
                    adaptIndex = index;
                });
            residentBudgetSelect = AddRow(page, 2, 3,
                UiLanguage.T("常驻上限 (GiB)", "Resident cap (GiB)"),
                UiLanguage.T("0 = 自动；超限将拒绝启动",
                    "0 = auto; excess fails load"),
                ResidentBudgetLabels(residentBudgetValues), residentBudgetIndex,
                delegate(int index)
                {
                    residentBudgetIndex = index;
                });
            UpdateExpertRows();
        }

        private void UpdateExpertRows()
        {
            if (residentBudgetSelect == null)
            {
                return;
            }
            bool resident = residentModeIndex == 0;
            residentBudgetSelect.Enabled = resident;
            SetRowDetail(residentBudgetSelect, resident ? null : UiLanguage.T(
                "仅“常驻内存”专家缓存可用；文件映射不需要上限",
                "Only for resident expert cache; file mapping has no cap"));
            if (adaptSwapsSelect != null)
            {
                adaptSwapsSelect.Enabled = resident;
                SetRowDetail(adaptSwapsSelect, resident ? null : UiLanguage.T(
                    "仅“常驻内存”专家缓存可用；文件映射不适用换入批量",
                    "Only for resident expert cache; file mapping has no swap batches"));
            }
            UpdateSpeedRows();
        }

        private void BuildSpeedPage(Panel page)
        {
            int total = (supportsRelaxedDrafting ? 1 : 0) + (supportsLossyRouting ? 2 : 0);
            int row = 0;
            if (supportsRelaxedDrafting)
            {
                relaxedDraftingSelect = AddRow(page, row++, total,
                    UiLanguage.T("宽松草稿", "Relaxed drafting"),
                    UiLanguage.T("仅采样放宽；JSON / 工具精确",
                        "Sampling only; JSON/tools exact"),
                    relaxedLabels, relaxedIndex, delegate(int index)
                    {
                        relaxedIndex = index;
                    });
            }
            if (supportsLossyRouting)
            {
                routePriorSelect = AddRow(page, row++, total,
                    UiLanguage.T("显存路由偏置", "Route prior"),
                    UiLanguage.T("优先命中显存专家（轻度近似）",
                        "Prefer VRAM experts (approx.)"),
                    routePriorLabels, routePriorIndex, delegate(int index)
                    {
                        routePriorIndex = index;
                    });
                routeTailSkipSelect = AddRow(page, row++, total,
                    UiLanguage.T("尾专家跳过", "Route tail skip"),
                    UiLanguage.T("跳过低权重溢出尾专家（轻度近似）",
                        "Skip low-weight spilled experts"),
                    routeTailSkipLabels, routeTailSkipIndex, delegate(int index)
                    {
                        routeTailSkipIndex = index;
                    });
            }
            UpdateSpeedRows();
        }

        private void UpdateSpeedRows()
        {
            if (relaxedDraftingSelect != null)
            {
                bool specOff = currentSpec == 0;
                relaxedDraftingSelect.Enabled = !specOff;
                SetRowDetail(relaxedDraftingSelect, specOff
                    ? UiLanguage.T("投机解码已关闭，暂不使用", "Speculative decoding is off")
                    : null);
            }
            bool routingDisabled = supportsExpertCache && residentModeIndex != 0;
            string mmapHint = UiLanguage.T(
                "仅“常驻内存”专家缓存可用；文件映射不适用",
                "Resident cache only; unused with file mapping");
            if (routePriorSelect != null)
            {
                routePriorSelect.Enabled = !routingDisabled;
                SetRowDetail(routePriorSelect, routingDisabled ? mmapHint : null);
            }
            if (routeTailSkipSelect != null)
            {
                routeTailSkipSelect.Enabled = !routingDisabled;
                SetRowDetail(routeTailSkipSelect, routingDisabled ? mmapHint : null);
            }
        }

        internal bool RelaxedDraftingRowEnabled
        {
            get { return relaxedDraftingSelect != null && relaxedDraftingSelect.Enabled; }
        }

        internal bool LossyRoutingRowsEnabled
        {
            get
            {
                return routePriorSelect != null && routePriorSelect.Enabled &&
                    (routeTailSkipSelect == null || routeTailSkipSelect.Enabled);
            }
        }

        internal bool AdaptSwapsRowEnabled
        {
            get { return adaptSwapsSelect != null && adaptSwapsSelect.Enabled; }
        }

        internal bool ResidentBudgetRowEnabled
        {
            get { return residentBudgetSelect != null && residentBudgetSelect.Enabled; }
        }

        private void BuildPlePage(Panel page)
        {
            int total = supportsPleInflight ? 2 : 1;
            AddRow(page, 0, total, UiLanguage.T("表读取方式", "Table reads"),
                UiLanguage.T("直接读盘省内存；锁定内存更快",
                    "Direct saves RAM; lock is faster"),
                new[]
                {
                    UiLanguage.T("直接读盘", "Direct SSD"),
                    UiLanguage.T("锁定内存", "Lock in RAM")
                }, pleIoIndex, delegate(int index)
                {
                    pleIoIndex = index;
                    UpdatePleRows();
                });
            if (supportsPleInflight)
            {
                pleInflightSelect = AddRow(page, 1, total,
                    UiLanguage.T("并行读取", "Parallel reads"),
                    UiLanguage.T("仅直接读盘生效；默认 256",
                        "Direct only; default 256"),
                    PleInflightLabels(pleInflightValues), pleInflightIndex,
                    delegate(int index)
                    {
                        pleInflightIndex = index;
                    });
            }
            UpdatePleRows();
        }

        private void UpdatePleRows()
        {
            if (pleInflightSelect != null)
            {
                pleInflightSelect.Enabled = pleIoIndex == 0;
            }
        }

        private void BuildConversationPage(Panel page, bool slotsSupported, bool minFreeSupported)
        {
            int total = 2 + (slotsSupported ? 1 : 0) + (minFreeSupported ? 1 : 0);
            AddRow(page, 0, total, UiLanguage.T("内存缓存", "RAM cache"),
                UiLanguage.T("0 = 关闭（独立于磁盘缓存）",
                    "0 = off (independent of disk)"),
                ConversationRamLabels(conversationRamValues), conversationRamIndex,
                delegate(int index)
                {
                    conversationRamIndex = index;
                });
            AddRow(page, 1, total, UiLanguage.T("磁盘缓存", "Disk cache"),
                UiLanguage.T("0 = 关闭（独立于内存缓存）",
                    "0 = off (independent of RAM)"),
                ConversationDiskLabels(conversationDiskValues), conversationDiskIndex,
                delegate(int index)
                {
                    conversationDiskIndex = index;
                });
            if (slotsSupported)
                slotsInput = AddNumber(page, 2, total,
                    UiLanguage.T("最多保留会话数", "Max parked sessions"),
                    UiLanguage.T("留空默认；0 = 不额外保留", "Blank = default; 0 = none"), ConversationSlotsValue);
            if (minFreeSupported)
                minFreeInput = AddNumber(page, slotsSupported ? 3 : 2, total,
                    UiLanguage.T("最低可用内存 (MiB)", "Free RAM floor (MiB)"),
                    UiLanguage.T("低于此值跳过缓存；留空默认", "Skip below floor; blank = default"), ConversationMinFreeMibValue);
        }

        private SetupInput AddNumber(Panel page, int index, int count, string title, string detail, int value)
        {
            int top = RowTop(index, count);
            AddLabel(page, title, 0, top, 148, 18, 8.8F, Color.FromArgb(224, 230, 237), true);
            var input = new SetupInput
            {
                Location = new Point(150, top - 2),
                Size = new Size(154, 28),
                Text = value < 0 ? "" : value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                AccessibleName = title
            };
            page.Controls.Add(input);
            AddLabel(page, detail, 312, top - 2, 172, 30, 6.8F, Color.FromArgb(119, 132, 147), false);
            return input;
        }

        private bool ReadNumber(SetupInput input, int min, int max, bool optional, ref int value)
        {
            if (input == null) return true;
            string text = input.Text.Trim();
            if (optional && text.Length == 0)
            {
                value = -1;
                return true;
            }
            int number;
            if (int.TryParse(text, out number) && number >= min && number <= max)
            {
                value = number;
                return true;
            }
            ShowPage(pages.IndexOf((Panel)input.Parent));
            input.Focus();
            UiPrompt.Show(this, input.AccessibleName + " · " + min + "–" + max,
                UiLanguage.T("请输入有效整数", "Enter a valid integer"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        private static int RowTop(int index, int count)
        {
            int step = count >= 4 ? 36 : 48;
            return Math.Max(2, (150 - count * step) / 2) + index * step;
        }

        private SetupSelect AddRow(Panel page, int index, int count, string title,
            string detail, string[] labels, int selected, Action<int> changed)
        {
            int top = RowTop(index, count);
            AddLabel(page, title, 0, top, 148, 18, 8.8F,
                Color.FromArgb(224, 230, 237), true);
            var select = new SetupSelect();
            select.Location = new Point(150, top - 2);
            select.Size = new Size(154, 28);
            select.Font = new Font("Microsoft YaHei UI", 8.2F, FontStyle.Regular,
                GraphicsUnit.Point);
            select.Text = labels[Math.Max(0, Math.Min(labels.Length - 1, selected))];
            select.Click += delegate
            {
                if (!select.Enabled)
                {
                    return;
                }
                ShowChoice(select, labels, selected, delegate(int choice)
                {
                    selected = choice;
                    select.Text = labels[choice];
                    changed(choice);
                });
            };
            page.Controls.Add(select);
            var detailLabel = AddLabel(page, detail, 312, top - 2, 172, 28, 6.7F,
                Color.FromArgb(119, 132, 147), false);
            rowDetails[select] = detailLabel;
            rowDetailDefaults[select] = detail ?? "";
            return select;
        }

        private void ShowChoice(SetupSelect anchor, string[] labels, int selected,
            Action<int> chosen)
        {
            if (activePopup != null && !activePopup.IsDisposed)
            {
                OptionPopup open = activePopup;
                bool sameAnchor = ReferenceEquals(open.AnchorControl, anchor);
                activePopup = null;
                try { open.Close(); } catch { }
                if (sameAnchor) return;
            }
            var details = new string[labels.Length];
            for (int i = 0; i < details.Length; i++)
            {
                details[i] = "";
            }
            var popup = new OptionPopup(anchor, labels, details, selected, chosen);
            popup.FormClosed += delegate
            {
                if (activePopup == popup)
                {
                    activePopup = null;
                }
            };
            activePopup = popup;
            popup.Show(this);
        }

        private string DraftExpertsLabel(int value)
        {
            if (value == defaultDraftExperts)
            {
                return UiLanguage.T("默认 ", "Default ") + value;
            }
            if (value == 0)
            {
                string arch = (info == null ? "" : info.Architecture ?? "")
                    .Trim().ToLowerInvariant();
                return arch == "ernie55"
                    ? UiLanguage.T("CPU 模式（0）", "CPU only (0)")
                    : UiLanguage.T("全部（0）", "All (0)");
            }
            return value.ToString();
        }

        private string DraftExpertsDetail()
        {
            string arch = (info == null ? "" : info.Architecture ?? "")
                .Trim().ToLowerInvariant();
            return arch == "ernie55"
                ? UiLanguage.T("0 释放草稿专家显存", "0 frees draft expert VRAM")
                : UiLanguage.T("0 = 全部 128 个专家", "0 = all 128 experts");
        }

        private static string[] AdaptSwapLabels(int[] values)
        {
            var labels = new string[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                labels[i] = values[i] == 0
                    ? UiLanguage.T("0（关闭）", "0 (off)")
                    : values[i].ToString();
            }
            return labels;
        }

        private static string[] ResidentBudgetLabels(int[] values)
        {
            var labels = new string[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                labels[i] = values[i] == 0
                    ? UiLanguage.T("自动", "Auto")
                    : values[i] + " GiB";
            }
            return labels;
        }

        private static string[] PleInflightLabels(int[] values)
        {
            var labels = new string[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                labels[i] = values[i].ToString();
            }
            return labels;
        }

        private static string[] ConversationRamLabels(int[] values)
        {
            var labels = new string[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                labels[i] = MemoryLabel(values[i]);
            }
            return labels;
        }

        private static string[] ConversationDiskLabels(int[] values)
        {
            var labels = new string[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                labels[i] = MemoryLabel(values[i]);
            }
            return labels;
        }

        private static string MemoryLabel(int mib)
        {
            if (mib <= 0)
            {
                return UiLanguage.T("关闭", "Off");
            }
            if (mib >= 1024 && mib % 1024 == 0)
            {
                return (mib / 1024) + " GiB";
            }
            return mib + " MiB";
        }

        private static string MtpWindowLabel(int value)
        {
            if (value <= 0) return UiLanguage.T("全部", "All");
            if (value >= 1048576) return "1M";
            return (value / 1024) + "K";
        }

        private static int[] BuildIntValues(int[] baseline, int current)
        {
            var values = new List<int>();
            for (int i = 0; i < baseline.Length; i++)
            {
                AddInt(values, baseline[i]);
            }
            AddInt(values, current);
            values.Sort();
            return values.ToArray();
        }

        private static bool IsDraftExpertsChoice(int value)
        {
            return EngineTuning.IsDraftExpertsChoice(value);
        }

        private static int IndexOf(string[] values, string value)
        {
            if (values == null) return 0;
            for (int i = 0; i < values.Length; i++)
            {
                if (string.Equals(values[i], value ?? "",
                        StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
            return 0;
        }

        private static int IndexOf(int[] values, int value)
        {
            if (values == null) return 0;
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i] == value) return i;
            }
            return 0;
        }

        private static void AddInt(List<int> values, int value)
        {
            if (!values.Contains(value)) values.Add(value);
        }

        private Label AddLabel(Control parent, string text, int x, int y, int w, int h,
            float size, Color color, bool bold)
        {
            var label = new Label();
            label.AutoSize = false;
            label.Location = new Point(x, y);
            label.Size = new Size(w, h);
            label.Font = new Font("Microsoft YaHei UI", size,
                bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            label.ForeColor = color;
            label.BackColor = Color.Transparent;
            label.Text = text;
            label.UseMnemonic = false;
            label.AutoEllipsis = true;
            label.TextAlign = ContentAlignment.MiddleLeft;
            parent.Controls.Add(label);
            return label;
        }

        private FlatButton MakeButton(string text, int x, int y, int w, int h,
            bool accent)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(w, h);
            button.B3Variant = accent ? B3ButtonVariant.Primary : B3ButtonVariant.Secondary;
            button.Font = new Font("Microsoft YaHei UI", 8.1F,
                accent ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point);
            button.BackColor = Color.Transparent;
            button.Cursor = Cursors.Hand;
            return button;
        }
    }
}
