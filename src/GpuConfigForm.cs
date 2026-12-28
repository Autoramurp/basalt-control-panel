using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace BasaltLauncher
{
    /// <summary>
    /// Local GPU selection. Every row has three mutually exclusive roles:
    /// main, secondary, or stopped. The model limits the number of secondary
    /// cards and selects peer or split mode. Cards are persisted by UUID
    /// outside this dialog, because nvidia-smi indexes are not stable when the
    /// driver or the slot order changes.
    /// </summary>
    internal sealed class GpuConfigForm : B3PageControl
    {
        private const int RowHeight = 64;
        private const int ReservedRowsForSingle = 2;
        private const int MaxVisibleRows = 4;

        private sealed class GpuRow
        {
            internal GpuReading Gpu;
            internal Label Name;
            internal Label Detail;
            internal FlatButton Main;
            internal FlatButton Peer;
            internal FlatButton Off;
        }

        private readonly BasaltModelInfo info;
        private readonly List<GpuReading> gpus = new List<GpuReading>();
        private readonly List<GpuRow> rows = new List<GpuRow>();
        private readonly List<FlatButton> roleButtons = new List<FlatButton>();
        private readonly Label status;
        private readonly FlatButton save;
        private readonly FlatButton cancel;
        private readonly FlatButton auto;
        private readonly UiBufferedPanel rowHost;
        private readonly UiBufferedPanel rowCanvas;
        private readonly DarkScrollBar scroll;
        private readonly GpuDeviceView view;
        private readonly Label titleLabel;
        private readonly Label subtitleLabel;
        private readonly Label emptyLabel;
        private readonly CardPanel cardPanel;
        private readonly int maxReservedRows;
        private readonly int selectionLimit;
        private readonly bool showMulti;
        private readonly bool multiAllowed;
        private readonly EngineChannelSnapshot channel;
        private int mainIndex = -1;
        private readonly List<int> peers = new List<int>();
        private int peerIndex { get { return peers.Count == 0 ? -1 : peers[0]; } }

        internal bool SuppressRoleConfirmation { get; set; }
        internal int MainCardIndex { get { return mainIndex; } }
        internal int PeerCardIndex { get { return peerIndex; } }
        public List<int> SelectedCards { get; private set; }
        public List<string> SelectedUuids { get; private set; }

        public GpuConfigForm(IList<GpuReading> detected, IList<int> selected,
            BasaltModelInfo modelInfo)
            : this(detected, selected, modelInfo, null, null)
        {
        }

        public GpuConfigForm(IList<GpuReading> detected, IList<int> selected,
            BasaltModelInfo modelInfo, GpuDeviceView deviceView)
            : this(detected, selected, modelInfo, deviceView, null)
        {
        }

        public GpuConfigForm(IList<GpuReading> detected, IList<int> selected,
            BasaltModelInfo modelInfo, GpuDeviceView deviceView, EngineChannelSnapshot engineChannel)
        {
            info = modelInfo;
            channel = engineChannel;
            if (detected != null)
            {
                foreach (GpuReading gpu in detected)
                {
                    if (gpu != null && gpu.Index >= 0)
                    {
                        gpus.Add(gpu);
                    }
                }
            }
            gpus.Sort(delegate(GpuReading a, GpuReading b)
            {
                int byDisplay = GpuInfo.DisplayNumber(a).CompareTo(GpuInfo.DisplayNumber(b));
                return byDisplay != 0 ? byDisplay : a.Index.CompareTo(b.Index);
            });
            view = deviceView ?? GpuDeviceView.Create(gpus, null);
            selectionLimit = GpuInfo.SelectionLimit(info, channel);
            showMulti = gpus.Count > 1;
            multiAllowed = selectionLimit >= 2;
            SelectedCards = new List<int>();
            SelectedUuids = new List<string>();

            Text = UiLanguage.T("多显卡配置", "Multi-GPU");
            int reservedRows = showMulti
                ? Math.Min(MaxVisibleRows, Math.Max(2, gpus.Count))
                : ReservedRowsForSingle;
            maxReservedRows = reservedRows;
            int rowsHeight = reservedRows * RowHeight;
            int cardHeight = 38 + rowsHeight + 8;
            ClientSize = new Size(520, 66 + cardHeight + 82);
            StartPosition = FormStartPosition.Manual;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = DashboardPalette.WorkspaceBack;
            ForeColor = DashboardPalette.Ink;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            titleLabel = new Label();
            titleLabel.AutoSize = false;
            titleLabel.Location = new Point(20, 10);
            titleLabel.Size = new Size(360, 32);
            titleLabel.Font = new Font("Microsoft YaHei UI", 15.5F, FontStyle.Bold, GraphicsUnit.Point);
            titleLabel.ForeColor = DashboardPalette.Ink;
            titleLabel.BackColor = Color.Transparent;
            titleLabel.Text = UiLanguage.T("多显卡配置", "Multi-GPU");
            Controls.Add(titleLabel);

            subtitleLabel = new Label();
            subtitleLabel.AutoSize = false;
            subtitleLabel.Location = new Point(22, 41);
            subtitleLabel.Size = new Size(476, 18);
            subtitleLabel.Font = new Font("Microsoft YaHei UI", 7.6F, FontStyle.Regular, GraphicsUnit.Point);
            subtitleLabel.ForeColor = DashboardPalette.Muted;
            subtitleLabel.BackColor = Color.Transparent;
            subtitleLabel.Text = SubtitleText();
            Controls.Add(subtitleLabel);

            cardPanel = new CardPanel();
            cardPanel.Location = new Point(20, 66);
            cardPanel.Size = new Size(480, cardHeight);
            cardPanel.BackColor = DashboardPalette.CardBack;
            cardPanel.B3Style = true;
            cardPanel.Radius = 9;
            Controls.Add(cardPanel);
            var deviceHeading = new Label {
                Name = "deviceColumn", Text = UiLanguage.T("显卡设备", "Device"),
                Font = B3Fonts.TextPx(12f, FontStyle.Bold), ForeColor = DashboardPalette.Muted,
                TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent,
                AutoSize = false, Bounds = new Rectangle(16, 6, 188, 26)
            };
            var roleHeading = new Label {
                Name = "roleColumn", Text = UiLanguage.T("分配角色", "Assignment"),
                Font = deviceHeading.Font, ForeColor = DashboardPalette.Muted,
                TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.Transparent,
                AutoSize = false, Bounds = new Rectangle(280, 6, 176, 26)
            };
            cardPanel.Controls.Add(deviceHeading);
            cardPanel.Controls.Add(roleHeading);

            auto = AddSmallButton(this, UiLanguage.T("自动选择", "Auto"), 396, 16, 104);
            auto.TabStop = true;
            auto.Enabled = showMulti && VisibleMainCount() > 0;
            auto.Click += delegate { SelectAutomatic(); };

            rowHost = new UiBufferedPanel();
            rowHost.Location = new Point(0, 38);
            rowHost.Size = new Size(466, rowsHeight);
            rowHost.BackColor = cardPanel.BackColor;
            cardPanel.Controls.Add(rowHost);

            rowCanvas = new UiBufferedPanel();
            rowCanvas.Location = new Point(0, 0);
            rowCanvas.Size = new Size(472, Math.Max(rowsHeight, gpus.Count * RowHeight));
            rowCanvas.BackColor = cardPanel.BackColor;
            rowHost.Controls.Add(rowCanvas);

            scroll = new DarkScrollBar();
            scroll.Location = new Point(470, 38);
            scroll.Size = new Size(10, rowsHeight);
            scroll.BackColor = Color.Transparent;
            scroll.ValueChanged += delegate
            {
                rowCanvas.Top = -scroll.Value;
            };
            cardPanel.Controls.Add(scroll);
            HookWheel(rowHost);
            HookWheel(rowCanvas);

            for (int i = 0; i < gpus.Count; i++)
            {
                int top = 8 + i * RowHeight;
                GpuReading gpu = gpus[i];
                var row = new GpuRow();
                row.Gpu = gpu;

                var name = new Label();
                name.AutoSize = false;
                name.Location = new Point(16, top);
                name.Size = new Size(250, 18);
                name.Font = new Font("Microsoft YaHei UI", 8.3F, FontStyle.Bold, GraphicsUnit.Point);
                name.ForeColor = Color.FromArgb(150, 162, 175);
                name.BackColor = Color.Transparent;
                name.AutoEllipsis = true;
                name.Text = "GPU " + GpuInfo.DisplayNumber(gpu) +
                    (string.IsNullOrWhiteSpace(gpu.Name) ? "" : "  " + GpuInfo.ShortName(gpu.Name));
                rowCanvas.Controls.Add(name);
                row.Name = name;

                var detail = new Label();
                detail.AutoSize = false;
                detail.Location = new Point(16, top + 19);
                detail.Size = new Size(250, 17);
                detail.Font = new Font("Microsoft YaHei UI", 7.1F, FontStyle.Regular, GraphicsUnit.Point);
                detail.ForeColor = Color.FromArgb(139, 152, 166);
                detail.BackColor = Color.Transparent;
                detail.AutoEllipsis = true;
                detail.Text = DetailText(gpu);
                rowCanvas.Controls.Add(detail);
                row.Detail = detail;

                int captured = i;
                row.Main = AddRoleButton(rowCanvas, UiLanguage.T("主卡", "Main"),
                    280, top + 10, captured, "main",
                    DashboardPalette.PrimaryFill, DashboardPalette.OnPrimary);
                row.Main.Click += delegate { ChooseMain(captured); };
                row.Peer = AddRoleButton(rowCanvas, UiLanguage.T("副卡", "Peer"),
                    340, top + 10, captured, "peer",
                    DashboardPalette.Second, DashboardPalette.OnAccent);
                row.Peer.Click += delegate { ChoosePeer(captured); };
                row.Off = AddRoleButton(rowCanvas, UiLanguage.T("停用", "Off"),
                    400, top + 10, captured, "off",
                    DashboardPalette.TableHeader, DashboardPalette.Text);
                row.Off.Click += delegate { ChooseOff(captured); };
                rows.Add(row);
            }

            if (gpus.Count == 0)
            {
                emptyLabel = new Label();
                emptyLabel.AutoSize = false;
                emptyLabel.Location = new Point(16, 42);
                emptyLabel.Size = new Size(448, 50);
                emptyLabel.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
                emptyLabel.ForeColor = Color.FromArgb(150, 162, 175);
                emptyLabel.BackColor = Color.Transparent;
                emptyLabel.Text = UiLanguage.T("未检测到 NVIDIA 显卡。", "No NVIDIA GPU detected.");
                rowCanvas.Controls.Add(emptyLabel);
            }

            int noteTop = 66 + cardHeight + 10;
            status = new Label();
            status.AutoSize = false;
            status.Location = new Point(22, noteTop);
            status.Size = new Size(476, 20);
            status.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            status.ForeColor = Color.FromArgb(139, 152, 166);
            status.BackColor = Color.Transparent;
            status.Text = StatusText();
            Controls.Add(status);

            cancel = AddDialogButton(UiLanguage.T("取消", "Cancel"),
                336, ClientSize.Height - 42, 76, false);
            cancel.TabStop = true;
            cancel.Click += delegate
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            save = AddDialogButton(UiLanguage.T("保存", "Save"),
                420, ClientSize.Height - 42, 76, true);
            save.TabStop = true;
            save.Click += delegate
            {
                List<int> result = BuildSelection();
                if (result.Count == 0)
                {
                    status.ForeColor = DashboardPalette.Red;
                    status.Text = UiLanguage.T("至少保留一张可用的主卡。",
                        "Keep at least one usable main GPU.");
                    return;
                }
                SelectedCards = result;
                SelectedUuids = UuidsFor(result);
                DialogResult = DialogResult.OK;
                Close();
            };

            if (selected == null || selected.Count == 0)
            {
                SelectAutomatic();
            }
            else
            {
                RestoreRoles(selected);
            }
            NormalizeSelection();
            RefreshRoles();
            AcceptButton = save;
            CancelButton = cancel;
        }

        private string SubtitleText()
        {
            if (gpus.Count == 0)
            {
                return UiLanguage.T("未检测到 NVIDIA 显卡", "No NVIDIA GPU detected");
            }
            if (view.NoDevices)
            {
                return UiLanguage.T("当前 CUDA 环境看不到任何显卡，请检查 CUDA_VISIBLE_DEVICES",
                    "No GPU visible in this CUDA environment; check CUDA_VISIBLE_DEVICES");
            }
            if (gpus.Count == 1 && view.Visible.Count == 1)
            {
                return "";
            }
            if (!multiAllowed)
            {
                if (BasaltModelInspector.HasMxfp8Experts(info))
                {
                    return UiLanguage.T("MXFP8 模型仅支持单卡", "MXFP8 models support single GPU only");
                }
                return UiLanguage.T("当前模型仅支持单卡", "Current model supports single GPU only");
            }
            if (view.Restricted && view.Visible.Count < 2)
            {
                return UiLanguage.T("当前 CUDA 环境仅可见 1 张显卡",
                    "Only one GPU is visible in this CUDA environment");
            }
            if (selectionLimit > 2)
                return GpuInfo.MultiCardMode(info) + UiLanguage.T(" 模式 · 最多 ", " mode · up to ") +
                    selectionLimit + UiLanguage.T(" 张显卡", " GPUs");
            return "";
        }

        private int VisibleMainCount()
        {
            int count = 0;
            foreach (GpuReading gpu in gpus)
            {
                if (view.Contains(gpu) && GpuInfo.CanBeMain(gpu, channel)) count++;
            }
            return count;
        }

        private int VisiblePeerCount()
        {
            int count = 0;
            foreach (GpuReading gpu in gpus)
            {
                if (view.Contains(gpu) && GpuInfo.CanBePeer(gpu, info, channel)) count++;
            }
            return count;
        }

        private bool UsableMain(int rowIndex)
        {
            return rowIndex >= 0 && rowIndex < gpus.Count && view.Contains(gpus[rowIndex]) &&
                GpuInfo.CanBeMain(gpus[rowIndex], channel);
        }

        private bool UsablePeer(int rowIndex)
        {
            return multiAllowed && rowIndex >= 0 && rowIndex < gpus.Count &&
                view.Contains(gpus[rowIndex]) && GpuInfo.CanBePeer(gpus[rowIndex], info, channel);
        }

        private int FirstUsableMain()
        {
            for (int i = 0; i < gpus.Count; i++)
            {
                if (UsableMain(i)) return i;
            }
            return -1;
        }

        private void SelectAutomatic()
        {
            List<GpuReading> visible = new List<GpuReading>();
            foreach (GpuReading gpu in gpus)
            {
                if (view.Contains(gpu)) visible.Add(gpu);
            }
            List<int> autoCards = GpuInfo.AutomaticCards(info, visible, channel);
            RestoreRoles(autoCards);
            NormalizeSelection();
            RefreshRoles();
        }

        private void RestoreRoles(IList<int> cards)
        {
            mainIndex = cards != null && cards.Count > 0 ? IndexOfGpu(cards[0]) : -1;
            peers.Clear();
            if (cards == null) return;
            for (int i = 1; i < cards.Count && peers.Count + 1 < selectionLimit; i++)
            {
                int row = IndexOfGpu(cards[i]);
                if (row != mainIndex && UsablePeer(row) && !peers.Contains(row)) peers.Add(row);
            }
        }

        private int IndexOfGpu(int index)
        {
            for (int i = 0; i < gpus.Count; i++)
            {
                if (gpus[i].Index == index) return i;
            }
            return -1;
        }

        private void NormalizeSelection()
        {
            if (!UsableMain(mainIndex))
            {
                mainIndex = FirstUsableMain();
            }
            if (!multiAllowed || mainIndex < 0) peers.Clear();
            peers.RemoveAll(delegate(int row) { return row == mainIndex || !UsablePeer(row); });
        }

        private void ChooseMain(int rowIndex)
        {
            if (!UsableMain(rowIndex) || rowIndex == mainIndex) return;
            int slot = peers.IndexOf(rowIndex);
            if (multiAllowed && UsablePeer(mainIndex))
            {
                if (slot >= 0) peers[slot] = mainIndex;
                else
                {
                    if (peers.Count + 1 >= selectionLimit)
                    {
                        int last = peers[peers.Count - 1];
                        if (!ConfirmReplace(UiLanguage.T("切换主卡将停用副卡 GPU ",
                            "Changing main will disable GPU ") + GpuInfo.DisplayNumber(gpus[last]) + "?")) return;
                        peers.RemoveAt(peers.Count - 1);
                    }
                    peers.Insert(0, mainIndex);
                }
            }
            else peers.Remove(rowIndex);
            mainIndex = rowIndex;
            RefreshRoles();
        }

        private void ChoosePeer(int rowIndex)
        {
            if (!multiAllowed || !UsablePeer(rowIndex) || peers.Contains(rowIndex)) return;
            if (rowIndex == mainIndex)
            {
                int next = peers.FindIndex(UsableMain);
                if (next >= 0) ChooseMain(peers[next]);
                return;
            }
            if (mainIndex < 0) return;
            if (peers.Count + 1 >= selectionLimit)
            {
                if (selectionLimit > 2)
                {
                    SetStatus(UiLanguage.T("已达显卡上限，请先停用一张副卡。",
                        "GPU limit reached. Disable a peer first."));
                    return;
                }
                if (!ConfirmReplace(UiLanguage.T("替换当前副卡 GPU ", "Replace peer GPU ") +
                    GpuInfo.DisplayNumber(gpus[peerIndex]) + "?")) return;
                peers.Clear();
            }
            peers.Add(rowIndex);
            RefreshRoles();
        }

        private void ChooseOff(int rowIndex)
        {
            if (rowIndex == mainIndex)
            {
                int replacement = ReplacementMain(rowIndex);
                if (replacement < 0)
                {
                    SetStatus(UiLanguage.T("至少保留一张参与推理的主卡。", "Keep at least one main GPU."));
                    return;
                }
                mainIndex = replacement;
                peers.Remove(replacement);
            }
            else peers.Remove(rowIndex);
            RefreshRoles();
        }

        private int ReplacementMain(int exceptRow)
        {
            foreach (int peer in peers)
                if (peer != exceptRow && UsableMain(peer)) return peer;
            for (int i = 0; i < gpus.Count; i++)
                if (i != exceptRow && UsableMain(i)) return i;
            return -1;
        }

        private bool ConfirmReplace(string text)
        {
            if (SuppressRoleConfirmation) return true;
            return UiPrompt.Show(this, text, UiLanguage.T("确认角色变化", "Confirm role change"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        }

        private void SetStatus(string text)
        {
            if (status == null) return;
            status.ForeColor = DashboardPalette.Warning;
            status.Text = text;
        }

        internal List<int> BuildSelection()
        {
            var result = new List<int>();
            if (UsableMain(mainIndex))
            {
                result.Add(gpus[mainIndex].Index);
            }
            foreach (int peer in peers)
            {
                if (result.Count > 0 && UsablePeer(peer) && peer != mainIndex) result.Add(gpus[peer].Index);
            }
            SelectedCards = result;
            SelectedUuids = UuidsFor(result);
            return result;
        }

        internal List<string> UuidsFor(IList<int> cards)
        {
            var result = new List<string>();
            if (cards == null)
            {
                return result;
            }
            foreach (int index in cards)
            {
                for (int i = 0; i < gpus.Count; i++)
                {
                    if (gpus[i].Index == index && !string.IsNullOrWhiteSpace(gpus[i].Uuid))
                    {
                        result.Add(gpus[i].Uuid);
                        break;
                    }
                }
            }
            return result;
        }

        internal void ActivateRole(int gpuIndex, string role)
        {
            int rowIndex = IndexOfGpu(gpuIndex);
            if (rowIndex < 0) return;
            if (string.Equals(role, "main", StringComparison.OrdinalIgnoreCase))
            {
                ChooseMain(rowIndex);
            }
            else if (string.Equals(role, "peer", StringComparison.OrdinalIgnoreCase))
            {
                ChoosePeer(rowIndex);
            }
            else if (string.Equals(role, "off", StringComparison.OrdinalIgnoreCase))
            {
                ChooseOff(rowIndex);
            }
        }

        internal bool RoleEnabled(int gpuIndex, string role)
        {
            int rowIndex = IndexOfGpu(gpuIndex);
            if (rowIndex < 0) return false;
            GpuRow row = rows[rowIndex];
            if (string.Equals(role, "main", StringComparison.OrdinalIgnoreCase)) return row.Main.Enabled;
            if (string.Equals(role, "peer", StringComparison.OrdinalIgnoreCase)) return row.Peer.Enabled;
            return row.Off.Enabled;
        }

        internal bool RoleSelected(int gpuIndex, string role)
        {
            int rowIndex = IndexOfGpu(gpuIndex);
            if (rowIndex < 0) return false;
            GpuRow row = rows[rowIndex];
            if (string.Equals(role, "main", StringComparison.OrdinalIgnoreCase)) return row.Main.Selected;
            if (string.Equals(role, "peer", StringComparison.OrdinalIgnoreCase)) return row.Peer.Selected;
            return row.Off.Selected;
        }

        private void RefreshRoles()
        {
            NormalizeSelection();
            for (int i = 0; i < rows.Count; i++)
            {
                GpuRow row = rows[i];
                bool isMain = i == mainIndex;
                bool isPeer = peers.Contains(i);
                bool canMain = UsableMain(i);
                bool canPeer = multiAllowed && UsablePeer(i);
                bool canOff = isMain ? ReplacementMain(i) >= 0 : true;

                row.Main.Selected = isMain;
                row.Peer.Selected = isPeer;
                row.Off.Selected = !isMain && !isPeer;
                row.Main.Enabled = canMain;
                row.Peer.Enabled = isMain
                    ? canPeer && peers.Exists(UsableMain)
                    : canPeer && mainIndex >= 0;
                row.Off.Enabled = canOff;

                row.Name.ForeColor = isMain
                    ? DashboardPalette.Accent
                    : isPeer
                        ? DashboardPalette.Second
                        : DashboardPalette.Muted;
                row.Detail.Text = DetailText(row.Gpu);
                row.Detail.ForeColor = !view.Contains(row.Gpu)
                    ? Color.FromArgb(228, 147, 147)
                    : Color.FromArgb(139, 152, 166);
                row.Main.AccessibleDescription = isMain
                    ? UiLanguage.T("当前主卡", "Current main")
                    : canMain
                        ? UiLanguage.T("设为主卡", "Set as main")
                        : MainReason(i);
                row.Peer.AccessibleDescription = isMain
                    ? UiLanguage.T("与副卡交换主副角色", "Swap main and peer")
                    : canPeer
                        ? UiLanguage.T("设为副卡", "Set as peer")
                        : PeerReason(i);
                row.Off.AccessibleDescription = isMain
                    ? canOff
                        ? UiLanguage.T("停用主卡，由另一张卡接任", "Stop this main and promote another card")
                        : UiLanguage.T("至少保留一张主卡", "Keep at least one main")
                    : UiLanguage.T("停用此卡", "Stop this card");
            }

            if (status != null)
            {
                status.Text = StatusText();
                status.ForeColor = mainIndex < 0
                    ? Color.FromArgb(240, 151, 151)
                    : Color.FromArgb(139, 152, 166);
            }
            if (save != null)
            {
                save.Enabled = gpus.Count > 0 && UsableMain(mainIndex);
            }
            if (auto != null)
            {
                auto.Enabled = showMulti && VisibleMainCount() > 0;
            }
            UpdateScrollRange();
        }

        private string MainReason(int rowIndex)
        {
            if (!view.Contains(gpus[rowIndex]))
            {
                return view.Reason(gpus[rowIndex]);
            }
            if (GpuInfo.TierOf(gpus[rowIndex], channel) == GpuInfo.GpuTier.Unsupported)
            {
                return channel != null && channel.IsCommunity
                    ? UiLanguage.T("架构不兼容：当前社区渠道仅确认 " + channel.RequiredSm + " 主卡",
                        "Incompatible: this community channel only confirms " + channel.RequiredSm + " main cards")
                    : UiLanguage.T("架构不兼容：需要 Blackwell", "Incompatible: Blackwell required");
            }
            if (channel != null && channel.IsCommunity &&
                GpuInfo.TierOf(gpus[rowIndex], channel) == GpuInfo.GpuTier.Unverified)
            {
                return UiLanguage.T("算力待验证：社区渠道不自动选为主卡",
                    "Capability unverified: community channel will not select it automatically");
            }
            return UiLanguage.T("不可作为主卡", "Cannot be main");
        }

        private string PeerReason(int rowIndex)
        {
            if (!multiAllowed)
            {
                return UiLanguage.T("当前模型仅支持单卡", "This model is single-card");
            }
            if (!view.Contains(gpus[rowIndex]))
            {
                return view.Reason(gpus[rowIndex]);
            }
            if (!GpuInfo.CanBePeer(gpus[rowIndex], info, channel))
            {
                return channel != null && channel.IsCommunity
                    ? UiLanguage.T("当前社区渠道未确认副卡支持", "Peer mode is not confirmed for this community channel")
                    : UiLanguage.T("架构不兼容或缺少副卡支持", "Not supported as a peer");
            }
            return UiLanguage.T("副卡不可用", "Peer unavailable");
        }

        private string DetailText(GpuReading gpu)
        {
            string text = GpuInfo.FormatGiB(gpu.MemoryTotalMib) +
                (gpu.ComputeCapability > 0
                    ? " · sm_" + gpu.ComputeCapability.ToString("0.0")
                    : " · 算力未知");
            if (!view.Contains(gpu))
            {
                text += UiLanguage.T(" · 环境不可见", " · not visible");
            }
            else if (GpuInfo.TierOf(gpu, channel) == GpuInfo.GpuTier.Unsupported)
            {
                text += UiLanguage.T(" · 不可用", " · unavailable");
            }
            else if (GpuInfo.TierOf(gpu, channel) == GpuInfo.GpuTier.Unverified)
            {
                text += UiLanguage.T(" · 待验证", " · unverified");
            }
            else if (!GpuInfo.CanBeMain(gpu, channel) && GpuInfo.CanBePeer(gpu, info, channel))
            {
                text += UiLanguage.T(" · 仅副卡", " · peer only");
            }
            return text;
        }

        private string StatusText()
        {
            if (gpus.Count == 0)
            {
                return UiLanguage.T("检查 NVIDIA 驱动，或打开配置向导安装运行时。",
                    "Check the NVIDIA driver or run the setup wizard.");
            }
            if (view.NoDevices)
            {
                if (view.Restricted)
                {
                    return UiLanguage.T("当前 CUDA 环境看不到任何显卡；服务无法启动。",
                        "This CUDA environment exposes no GPU; the service cannot start.");
                }
                return UiLanguage.T("没有可见的 NVIDIA 显卡；服务无法启动。",
                    "No NVIDIA GPU is visible; the service cannot start.");
            }
            if (mainIndex < 0)
            {
                if (!multiAllowed && selectionLimit <= 0)
                {
                    return UiLanguage.T("当前模型没有可用的推理显卡。",
                        "This model has no usable inference GPU.");
                }
                return UiLanguage.T("没有可用的主卡：需要 Blackwell (sm_120)。",
                    "No usable main GPU: Blackwell (sm_120) is required.");
            }

            string plan = UiLanguage.T("主卡 GPU ", "Main GPU ") +
                GpuInfo.DisplayNumber(gpus[mainIndex]) + " " +
                GpuInfo.ShortName(gpus[mainIndex].Name);
            if (peers.Count > 1)
            {
                plan += " · " + GpuInfo.MultiCardMode(info) + " × " + (peers.Count + 1);
            }
            else if (peerIndex >= 0)
            {
                plan += UiLanguage.T(" · 副卡 GPU ", " · Peer GPU ") +
                    GpuInfo.DisplayNumber(gpus[peerIndex]) + " " +
                    GpuInfo.ShortName(gpus[peerIndex].Name);
            }
            else if (!multiAllowed)
            {
                plan += UiLanguage.T(" · 单卡模型", " · single-card model");
            }
            else
            {
                plan += UiLanguage.T(" · 副卡未启用", " · peer off");
            }
            if (view.Restricted && view.Visible.Count < 2 && gpus.Count > 1)
            {
                plan += UiLanguage.T(" · 环境仅 1 卡", " · one card visible");
            }
            if (view.Invalid)
            {
                plan += UiLanguage.T(" · 环境值有未知项", " · unknown CUDA entry");
            }
            return plan;
        }

        private void UpdateScrollRange()
        {
            if (scroll == null || rowHost == null || rowCanvas == null) return;
            int max = Math.Max(0, rowCanvas.Height - rowHost.Height);
            double ratio = scroll.Maximum > 0 ? scroll.Value / (double)scroll.Maximum : 0d;
            int next = (int)Math.Round(ratio * max);
            scroll.Configure(max, rowHost.Height, next);
            rowCanvas.Top = -scroll.Value;
        }

        private void EnsureRowVisible(int rowIndex)
        {
            if (scroll == null || rowHost == null || rowCanvas == null ||
                rowIndex < 0 || rowIndex >= rows.Count)
            {
                return;
            }
            // Use the scaled bounds, not the design constants: at 200% the
            // 8th row is at twice the design Y and must still scroll into view.
            int top = rows[rowIndex].Name.Top;
            int bottom = rows[rowIndex].Off.Bottom;
            int viewTop = scroll.Value;
            int viewBottom = viewTop + rowHost.Height;
            if (top < viewTop)
            {
                scroll.Value = top;
            }
            else if (bottom > viewBottom)
            {
                scroll.Value = bottom - rowHost.Height;
            }
            rowCanvas.Top = -scroll.Value;
        }

        private static void PlaceGpuControl(Control control, int x, int y,
            int width, int height, float scale)
        {
            control.Bounds = new Rectangle(
                (int)Math.Round(x * scale),
                (int)Math.Round(y * scale),
                (int)Math.Round(width * scale),
                (int)Math.Round(height * scale));
        }

        private void ApplyResponsiveGpuLayout()
        {
            if (titleLabel == null || subtitleLabel == null || cardPanel == null ||
                status == null || save == null || cancel == null || auto == null ||
                rowHost == null || rowCanvas == null || scroll == null)
            {
                return;
            }
            float scale = EffectiveScale;
            if (scale <= 0.01f) scale = 1f;
            int logicalWidth = Math.Max(280,
                (int)Math.Floor(ClientSize.Width / scale));
            int logicalHeight = Math.Max(200,
                (int)Math.Floor(ClientSize.Height / scale));

            bool hosted = IsHostedInWindow;
            int pad = hosted ? 1 : 20;
            int cardWidth = Math.Max(240, (hosted ? logicalWidth : 520) - pad * 2);
            if (!hosted) cardWidth = Math.Max(320, Math.Min(cardWidth, 480));

            int buttonH = hosted ? 32 : 30;
            int bottomMargin = hosted ? 4 : 12;
            int buttonY = hosted ? (logicalHeight - bottomMargin - buttonH) : (66 + 38 + maxReservedRows * RowHeight + 8 + 40);
            int statusY = buttonY - 26;

            int autoW = cardWidth < 360 ? 84 : 96;
            int autoH = 28;
            bool hasSubtitle = !string.IsNullOrWhiteSpace(subtitleLabel.Text);
            bool showTopBar = hasSubtitle || (auto != null && auto.Enabled);
            int subtitleTop = hosted ? 4 : 41;
            int top = hosted ? (showTopBar ? 40 : 4) : (hasSubtitle ? 66 : 48);
            titleLabel.Visible = !hosted;
            subtitleLabel.Visible = hasSubtitle;
            auto.Visible = !hosted || auto.Enabled;
            PlaceGpuControl(titleLabel, 20, 10, Math.Max(120, cardWidth - 40), 32, scale);
            PlaceGpuControl(subtitleLabel, pad, subtitleTop,
                Math.Max(80, cardWidth - (auto.Visible ? autoW + 10 : 0)), hosted ? autoH : 26, scale);
            subtitleLabel.TextAlign = ContentAlignment.MiddleLeft;
            subtitleLabel.AutoEllipsis = true;
            PlaceGpuControl(auto, pad + cardWidth - autoW, hosted ? subtitleTop : 16,
                autoW, hosted ? autoH : Math.Max(20, (int)Math.Round(auto.Height / scale)), scale);

            int statusGapBelowCard = 8;
            int maxCardHeight = hosted
                ? Math.Max(46 + RowHeight, statusY - statusGapBelowCard - top)
                : (38 + maxReservedRows * RowHeight + 8);
            int rowsAreaHeight = Math.Max(RowHeight, maxCardHeight - 46);
            if (!hosted) rowsAreaHeight = maxReservedRows * RowHeight;
            int cardHeight = 38 + rowsAreaHeight + 8;
            PlaceGpuControl(cardPanel, pad, top, cardWidth, cardHeight, scale);
            PlaceGpuControl(status, pad, top + cardHeight + statusGapBelowCard, cardWidth, 20, scale);
            status.AutoEllipsis = true;
            if (hosted)
            {
                PlaceGpuControl(status, pad, statusY, cardWidth, 20, scale);
            }
            PlaceGpuControl(cancel, pad + cardWidth - 164, buttonY, 76, buttonH, scale);
            PlaceGpuControl(save, pad + cardWidth - 80, buttonY, 80, buttonH, scale);

            // Role button group sits on the right, anchored to inner card edge;
            // the device text column takes whatever width remains.
            int roleBtnW = cardWidth >= 430 ? 72 : (cardWidth >= 360 ? 64 : 58);
            int roleBtnH = 28;
            int roleGap = 6;
            int groupW = roleBtnW * 3 + roleGap * 2;
            int innerRight = cardWidth - 20; // stays clear of the 8px scrollbar + 4px card padding
            int roleGroupX = Math.Max(120, innerRight - groupW);
            int nameW = Math.Max(72, roleGroupX - 28);

            int visibleCount = Math.Max(1, Math.Min(rows.Count, maxReservedRows));
            int pitch = RowHeight;
            if (hosted && rows.Count > 0 && rowsAreaHeight > visibleCount * RowHeight)
            {
                pitch = Math.Min(88, rowsAreaHeight / visibleCount);
            }
            int canvasHeightLogical = Math.Max(rowsAreaHeight,
                Math.Max(rows.Count * pitch, visibleCount * RowHeight));
            // With several cards and free rows below, center the group
            // vertically. A single card stays on the top row instead.
            int rowBaseY = 0;
            if (hosted && rows.Count > 1 && rows.Count <= visibleCount &&
                rowsAreaHeight > rows.Count * pitch)
            {
                rowBaseY = (rowsAreaHeight - rows.Count * pitch) / 2;
            }

            PlaceGpuControl(rowHost, 0, 38, cardWidth - 8, rowsAreaHeight, scale);
            PlaceGpuControl(scroll, cardWidth - 8, 38, 8, rowsAreaHeight, scale);
            PlaceGpuControl(rowCanvas, 0, 0, cardWidth - 8, canvasHeightLogical, scale);

            int nameOffsetY = pitch >= 72 ? (pitch - 39) / 2 : 8;
            int btnOffsetY = (pitch - roleBtnH) / 2;
            for (int i = 0; i < rows.Count; i++)
            {
                GpuRow row = rows[i];
                int rowTop = rowBaseY + i * pitch;
                PlaceGpuControl(row.Name, 16, rowTop + nameOffsetY, nameW, 18, scale);
                PlaceGpuControl(row.Detail, 16, rowTop + nameOffsetY + 19, nameW, 17, scale);
                int by = rowTop + btnOffsetY;
                PlaceGpuControl(row.Main, roleGroupX, by, roleBtnW, roleBtnH, scale);
                PlaceGpuControl(row.Peer, roleGroupX + roleBtnW + roleGap, by, roleBtnW, roleBtnH, scale);
                PlaceGpuControl(row.Off, roleGroupX + (roleBtnW + roleGap) * 2, by, roleBtnW, roleBtnH, scale);
            }
            if (emptyLabel != null)
                PlaceGpuControl(emptyLabel, 16, 14, nameW + groupW, 40, scale);

            foreach (Control item in cardPanel.Controls)
            {
                if (item.Name == "roleColumn")
                {
                    if (item is Label) ((Label)item).TextAlign = ContentAlignment.MiddleCenter;
                    PlaceGpuControl(item, roleGroupX, 6, groupW, 26, scale);
                }
                else if (item.Name == "deviceColumn")
                {
                    PlaceGpuControl(item, 16, 6, nameW, 26, scale);
                }
            }
            UpdateScrollRange();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyResponsiveGpuLayout();
            UpdateScrollRange();
        }

        protected override void OnUiScaleApplied()
        {
            base.OnUiScaleApplied();
            ApplyResponsiveGpuLayout();
            UpdateScrollRange();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ApplyResponsiveGpuLayout();
            UpdateScrollRange();
            if (save != null && save.Enabled) ActiveControl = save;
            // Position relative to the owner before the window is shown so it
            // never appears at one location and then jumps a frame later.
            Form ownerForm = OwnerForm;
            if (ownerForm != null && !IsHostedInWindow)
            {
                int x = ownerForm.Left + (ownerForm.Width - Width) / 2;
                int y = ownerForm.Top + (ownerForm.Height - Height) / 2;
                Rectangle screen = Screen.FromControl(ownerForm).WorkingArea;
                x = Math.Max(screen.Left + 12, Math.Min(x, screen.Right - Width - 12));
                y = Math.Max(screen.Top + 12, Math.Min(y, screen.Bottom - Height - 12));
                Location = new Point(x, y);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (save != null && save.Enabled && save.CanFocus)
            {
                save.Focus();
            }
        }

        internal List<string> LayoutProblems()
        {
            var problems = new List<string>();
            AuditContainer(this, problems);
            return problems;
        }

        internal bool KeyboardNavigationReady()
        {
            if (save == null || cancel == null || auto == null ||
                !save.TabStop || !cancel.TabStop || !auto.TabStop)
            {
                return false;
            }
            foreach (FlatButton button in roleButtons)
            {
                if (!button.TabStop) return false;
            }
            return true;
        }

        private static void AuditContainer(Control parent, List<string> problems)
        {
            var interactive = new List<Control>();
            foreach (Control child in parent.Controls)
            {
                if (!child.Visible)
                {
                    continue;
                }
                if (child is FlatButton)
                {
                    interactive.Add(child);
                    if (child.Left < 8 || child.Top < 8 ||
                        child.Right > parent.ClientSize.Width - 8 ||
                        child.Bottom > parent.ClientSize.Height - 8)
                    {
                        problems.Add(parent.GetType().Name + "." + child.Text +
                            " 超出容器边界: " + child.Bounds);
                    }
                }
                if (child.HasChildren)
                {
                    AuditContainer(child, problems);
                }
            }

            for (int i = 0; i < interactive.Count; i++)
            {
                for (int j = i + 1; j < interactive.Count; j++)
                {
                    Control a = interactive[i];
                    Control b = interactive[j];
                    if (Rectangle.Intersect(a.Bounds, b.Bounds).Width > 0 &&
                        Rectangle.Intersect(a.Bounds, b.Bounds).Height > 0)
                    {
                        problems.Add(parent.GetType().Name + "." + a.Text + " 与 " +
                            b.Text + " 重叠");
                        continue;
                    }
                    bool horizontalOverlap = a.Left < b.Right && b.Left < a.Right;
                    if (horizontalOverlap)
                    {
                        int gap = a.Bottom <= b.Top ? b.Top - a.Bottom : a.Top - b.Bottom;
                        if (gap >= 0 && gap < 6)
                        {
                            problems.Add(parent.GetType().Name + "." + a.Text + " 与 " +
                                b.Text + " 间距过小: " + gap + "px");
                        }
                    }
                }
            }
        }

        private FlatButton AddRoleButton(Control parent, string text, int x, int y,
            int rowIndex, string role, Color selectedBack, Color selectedFore)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(56, 24);
            button.NormalBack = DashboardPalette.ButtonBack;
            button.HoverBack = DashboardPalette.ButtonHoverBack;
            button.PressedBack = DashboardPalette.ButtonPressedBack;
            button.ForeColor = DashboardPalette.Text;
            button.BorderColor = DashboardPalette.Stroke;
            button.SelectedBack = selectedBack;
            button.SelectedFore = selectedFore;
            button.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Bold, GraphicsUnit.Point);
            button.TabStop = true;
            button.AccessibleName = "GPU " + GpuInfo.DisplayNumber(gpus[rowIndex]) + " " +
                (role == "main" ? UiLanguage.T("主卡", "Main")
                    : role == "peer" ? UiLanguage.T("副卡", "Peer")
                        : UiLanguage.T("停用", "Off"));
            button.GotFocus += delegate { EnsureRowVisible(rowIndex); };
            button.MouseWheel += delegate(object sender, MouseEventArgs e)
            {
                scroll.Value = scroll.Value - Math.Sign(e.Delta) * 48;
                var handled = e as HandledMouseEventArgs;
                if (handled != null) handled.Handled = true;
            };
            parent.Controls.Add(button);
            roleButtons.Add(button);
            return button;
        }

        private void HookWheel(Control control)
        {
            control.MouseWheel += delegate(object sender, MouseEventArgs e)
            {
                scroll.Value = scroll.Value - Math.Sign(e.Delta) * 48;
                var handled = e as HandledMouseEventArgs;
                if (handled != null) handled.Handled = true;
            };
        }

        private FlatButton AddSmallButton(Control parent, string text, int x, int y, int width)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, 22);
            button.B3Variant = B3ButtonVariant.Secondary;
            button.Font = new Font("Microsoft YaHei UI", 7.2F, FontStyle.Regular, GraphicsUnit.Point);
            parent.Controls.Add(button);
            return button;
        }

        private FlatButton AddDialogButton(string text, int x, int y, int width, bool primary)
        {
            var button = new FlatButton();
            button.Text = text;
            button.Location = new Point(x, y);
            button.Size = new Size(width, 30);
            button.B3Variant = primary ? B3ButtonVariant.Primary : B3ButtonVariant.Secondary;
            button.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Bold, GraphicsUnit.Point);
            Controls.Add(button);
            return button;
        }
    }
}
