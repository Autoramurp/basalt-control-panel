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
    internal sealed class GpuConfigForm : ScaledForm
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
            int rowsHeight = reservedRows * RowHeight;
            int cardHeight = 38 + rowsHeight + 8;
            ClientSize = new Size(520, 66 + cardHeight + 82);
            StartPosition = FormStartPosition.Manual;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(12, 16, 22);
            ForeColor = Color.FromArgb(235, 239, 244);
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            if (UiScale.AppIcon != null) Icon = UiScale.AppIcon;

            var title = new Label();
            title.AutoSize = false;
            title.Location = new Point(20, 10);
            title.Size = new Size(360, 32);
            title.Font = new Font("Microsoft YaHei UI", 15.5F, FontStyle.Bold, GraphicsUnit.Point);
            title.ForeColor = Color.FromArgb(246, 248, 251);
            title.BackColor = Color.Transparent;
            title.Text = UiLanguage.T("多显卡配置", "Multi-GPU");
            Controls.Add(title);

            var subtitle = new Label();
            subtitle.AutoSize = false;
            subtitle.Location = new Point(22, 41);
            subtitle.Size = new Size(476, 18);
            subtitle.Font = new Font("Microsoft YaHei UI", 7.6F, FontStyle.Regular, GraphicsUnit.Point);
            subtitle.ForeColor = Color.FromArgb(136, 148, 162);
            subtitle.BackColor = Color.Transparent;
            subtitle.Text = SubtitleText();
            Controls.Add(subtitle);

            var card = new CardPanel();
            card.Location = new Point(20, 66);
            card.Size = new Size(480, cardHeight);
            card.BackColor = Color.FromArgb(19, 25, 33);
            card.FillColor = Color.FromArgb(19, 25, 33);
            card.BorderColor = Color.FromArgb(40, 51, 63);
            card.Radius = 14;
            Controls.Add(card);

            auto = AddSmallButton(this, UiLanguage.T("自动选择", "Auto"), 396, 16, 104);
            auto.TabStop = true;
            auto.Enabled = showMulti && VisibleMainCount() > 0;
            auto.Click += delegate { SelectAutomatic(); };

            rowHost = new UiBufferedPanel();
            rowHost.Location = new Point(0, 38);
            rowHost.Size = new Size(472, rowsHeight);
            rowHost.BackColor = card.BackColor;
            card.Controls.Add(rowHost);

            rowCanvas = new UiBufferedPanel();
            rowCanvas.Location = new Point(0, 0);
            rowCanvas.Size = new Size(472, Math.Max(rowsHeight, gpus.Count * RowHeight));
            rowCanvas.BackColor = card.BackColor;
            rowHost.Controls.Add(rowCanvas);

            scroll = new DarkScrollBar();
            scroll.Location = new Point(472, 38);
            scroll.Size = new Size(8, rowsHeight);
            scroll.BackColor = card.BackColor;
            scroll.ValueChanged += delegate
            {
                rowCanvas.Top = -scroll.Value;
            };
            card.Controls.Add(scroll);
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
                detail.Text = DetailText(gpu);
                rowCanvas.Controls.Add(detail);
                row.Detail = detail;

                int captured = i;
                row.Main = AddRoleButton(rowCanvas, UiLanguage.T("主卡", "Main"),
                    280, top + 10, captured, "main",
                    Color.FromArgb(240, 166, 58), Color.FromArgb(27, 20, 9));
                row.Main.Click += delegate { ChooseMain(captured); };
                row.Peer = AddRoleButton(rowCanvas, UiLanguage.T("副卡", "Peer"),
                    340, top + 10, captured, "peer",
                    Color.FromArgb(44, 94, 146), Color.FromArgb(244, 249, 255));
                row.Peer.Click += delegate { ChoosePeer(captured); };
                row.Off = AddRoleButton(rowCanvas, UiLanguage.T("停用", "Off"),
                    400, top + 10, captured, "off",
                    Color.FromArgb(74, 85, 97), Color.FromArgb(244, 247, 250));
                row.Off.Click += delegate { ChooseOff(captured); };
                rows.Add(row);
            }

            if (gpus.Count == 0)
            {
                var empty = new Label();
                empty.AutoSize = false;
                empty.Location = new Point(16, 42);
                empty.Size = new Size(448, 50);
                empty.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Regular, GraphicsUnit.Point);
                empty.ForeColor = Color.FromArgb(150, 162, 175);
                empty.BackColor = Color.Transparent;
                empty.Text = UiLanguage.T("未检测到 NVIDIA 显卡。", "No NVIDIA GPU detected.");
                rowCanvas.Controls.Add(empty);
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
                    status.ForeColor = Color.FromArgb(240, 151, 151);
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
                return UiLanguage.T("未检测到 NVIDIA 显卡；可取消后检查驱动。",
                    "No NVIDIA GPU detected; check the driver or cancel.");
            }
            if (view.NoDevices)
            {
                return UiLanguage.T("当前 CUDA 环境看不到任何显卡；请修正 CUDA_VISIBLE_DEVICES。",
                    "This CUDA environment exposes no GPU; fix CUDA_VISIBLE_DEVICES.");
            }
            if (gpus.Count == 1 && view.Visible.Count == 1)
            {
                return UiLanguage.T(
                    "单卡模式：本卡固定主卡；第二槽位预留，保存前会验证",
                    "Single GPU: this card is main; the peer slot is reserved and checked before saving.");
            }
            if (!multiAllowed)
            {
                if (BasaltModelInspector.HasMxfp8Experts(info))
                {
                    return UiLanguage.T("MXFP8 模型仅支持单卡；第二槽位保留",
                        "MXFP8 models run on one card; the peer slot is reserved.");
                }
                return UiLanguage.T("当前模型仅支持单卡；请选择唯一主卡",
                    "This model is single-card: choose one main GPU.");
            }
            if (view.Restricted && view.Visible.Count < 2)
            {
                return UiLanguage.T("当前 CUDA 环境只露出 1 张卡；副卡不可用",
                    "This CUDA environment exposes one card; peer mode is unavailable.");
            }
            if (selectionLimit > 2)
                return GpuInfo.MultiCardMode(info) + UiLanguage.T(" 模式 · 最多 ", " mode · up to ") +
                    selectionLimit + UiLanguage.T(" 张显卡（含主卡）", " GPUs including main");
            return UiLanguage.T("主卡调度，副卡参与 peer 推理；保存前验证角色",
                "Main schedules, peer assists; roles are checked before saving.");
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
            status.ForeColor = Color.FromArgb(240, 180, 120);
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
                    ? Color.FromArgb(240, 166, 58)
                    : isPeer
                        ? Color.FromArgb(118, 184, 255)
                        : Color.FromArgb(150, 162, 175);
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
                    ? UiLanguage.T("架构不兼容：当前社区渠道仅确认 sm_89 主卡",
                        "Incompatible: this community channel only confirms sm_89 main cards")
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

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateScrollRange();
        }

        protected override void OnUiScaleApplied()
        {
            base.OnUiScaleApplied();
            UpdateScrollRange();
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            UpdateScrollRange();
            if (save != null && save.Enabled) ActiveControl = save;
            // Position relative to the owner before the window is shown so it
            // never appears at one location and then jumps a frame later.
            if (Owner != null)
            {
                int x = Owner.Left + (Owner.Width - Width) / 2;
                int y = Owner.Top + (Owner.Height - Height) / 2;
                Rectangle screen = Screen.FromControl(Owner).WorkingArea;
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
            button.NormalBack = Color.FromArgb(29, 37, 46);
            button.HoverBack = Color.FromArgb(42, 53, 65);
            button.PressedBack = Color.FromArgb(23, 30, 38);
            button.ForeColor = Color.FromArgb(214, 224, 234);
            button.BorderColor = Color.FromArgb(44, 55, 68);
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
            button.NormalBack = Color.FromArgb(29, 37, 46);
            button.HoverBack = Color.FromArgb(42, 53, 65);
            button.PressedBack = Color.FromArgb(23, 30, 38);
            button.ForeColor = Color.FromArgb(214, 224, 234);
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
            button.NormalBack = primary
                ? Color.FromArgb(240, 166, 58)
                : Color.FromArgb(27, 34, 43);
            button.HoverBack = primary
                ? Color.FromArgb(247, 183, 89)
                : Color.FromArgb(40, 49, 61);
            button.PressedBack = primary
                ? Color.FromArgb(219, 148, 46)
                : Color.FromArgb(22, 28, 36);
            button.ForeColor = primary
                ? Color.FromArgb(27, 20, 9)
                : Color.FromArgb(229, 235, 241);
            button.BorderColor = primary
                ? Color.Transparent
                : Color.FromArgb(46, 58, 72);
            button.Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Bold, GraphicsUnit.Point);
            Controls.Add(button);
            return button;
        }
    }
}
