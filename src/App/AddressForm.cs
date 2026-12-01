// UABlackoutPreWarning - warns before scheduled power outages (ZTOE schedule).
// Copyright (C) 2026 Igor Zakharov
// Licensed under the GNU General Public License v3.0 or later. See LICENSE.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using UABlackoutPreWarning.Core;

namespace UABlackoutPreWarning
{
    /// <summary>
    /// "Нова адреса" / "Змінити адресу": the address is chosen as on the ztoe search page (REM, settlement, street,
    /// building), and the queue comes from the site; or a queue is chosen without an address. Lists are read through
    /// <see cref="AddressDirectory"/> (cache file first) in the background. Laid out in real pixels by <see cref="Arrange"/>.
    /// </summary>
    internal sealed class AddressForm : Form
    {
        private const int Width96 = 600;

        private readonly Strings S;
        private Theme T;
        private readonly SavedAddress existing;
        private readonly Func<SavedAddress, bool> isDuplicate;

        private readonly TabButton tabAddress = new TabButton(), tabQueue = new TabButton();
        private readonly Label lblRem, lblSettlement, lblStreet, lblHouse, lblResult, lblVariant, lblStatus, lblQueue, lblName, lblNameHint, lblError;
        private readonly FluentCombo cmbRem = new FluentCombo(Ui.S(200)), cmbVariant = new FluentCombo(Ui.S(200)), cmbQueue = new FluentCombo(Ui.S(120));
        private readonly SearchList settlements, streets, houses;
        private readonly TextBox txtName = new TextBox();
        private readonly FieldHost nameField;
        private readonly FluentButton btnRetry = new FluentButton(ButtonKind.Standard);
        private readonly FluentButton btnCancel = new FluentButton(ButtonKind.Standard), btnDone = new FluentButton(ButtonKind.Accent);
        private readonly TaskScheduler ui;

        private int version;            // increases with every new request; older answers are ignored
        private Action retry;
        private bool queueMode, statusShown, errorShown;

        // What to select once the lists arrive (editing a saved address).
        private int wantSettlement;
        private List<int> wantStreet;
        private string wantHouse;

        /// <summary>The chosen address (a copy of the edited one with the same id), after OK.</summary>
        public SavedAddress Result { get; private set; }

        public AddressForm(Strings strings, Theme theme, SavedAddress existing, IList<string> queues, Func<SavedAddress, bool> isDuplicate)
        {
            S = strings;
            T = theme;
            this.existing = existing;
            this.isDuplicate = isDuplicate;
            ui = TaskScheduler.FromCurrentSynchronizationContext();

            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            Font = Ui.Body;
            Text = existing == null ? S.AddressTitleNew : S.AddressTitleEdit;
            Icon = AppInfo.LoadIcon(new Size(32, 32));
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            KeyPreview = true;

            tabAddress.Text = S.ModeAddress;
            tabQueue.Text = S.ModeQueue;
            tabAddress.FitWidth();
            tabQueue.FitWidth();
            tabAddress.CheckedChanged += delegate { SetMode(!tabAddress.Checked); };
            Controls.AddRange(new Control[] { tabAddress, tabQueue });

            lblRem = Ui.Label(S.LabelRem, Ui.Body, null);
            cmbRem.AccessibleName = S.LabelRem;
            foreach (var r in Rems.All) cmbRem.Items.Add(new Item(S.IsUkrainian ? r.NameUk : r.NameEn, r));
            cmbRem.SelectedIndexChanged += delegate { OnRem(); };

            lblSettlement = Ui.Label(S.LabelSettlement, Ui.Body, null);
            lblStreet = Ui.Label(S.LabelStreet, Ui.Body, null);
            lblHouse = Ui.Label(S.LabelHouse, Ui.Body, null);
            settlements = new SearchList(S.LabelSettlement, S.SearchHint);
            streets = new SearchList(S.LabelStreet, S.SearchHint);
            houses = new SearchList(S.LabelHouse, S.SearchHint);
            settlements.SelectionChanged += delegate { OnSettlement(); };
            streets.SelectionChanged += delegate { OnStreet(); };
            houses.SelectionChanged += delegate { OnHouse(); };

            lblResult = Ui.Label("", Ui.Subtitle, null);
            lblVariant = Ui.Label(S.LabelVariant, Ui.Caption, Theme.RoleSub);
            cmbVariant.AccessibleName = S.LabelVariant;
            cmbVariant.SelectedIndexChanged += delegate { ShowResult(); };
            lblStatus = Ui.Label("", Ui.Caption, Theme.RoleSub);
            btnRetry.Text = S.ButtonRetry;
            btnRetry.FitWidth(96);
            btnRetry.Click += delegate { if (retry != null) retry(); };

            lblQueue = Ui.Label(S.LabelQueue, Ui.Body, null);
            cmbQueue.AccessibleName = S.LabelQueue;
            foreach (var q in queues) cmbQueue.Items.Add(q);
            cmbQueue.SelectedIndexChanged += delegate { UpdateDone(); };

            lblName = Ui.Label(S.LabelName, Ui.Body, null);
            lblNameHint = Ui.Label(S.NameHint, Ui.Caption, Theme.RoleSub);
            txtName.AccessibleName = S.LabelName;
            txtName.MaxLength = SavedAddress.MaxLabelLength;
            nameField = new FieldHost(txtName, Ui.S(100));
            lblError = Ui.Label("", Ui.Body, Theme.RoleWarn);

            btnCancel.Text = S.ButtonCancel;
            btnCancel.FitWidth(96);
            btnCancel.DialogResult = DialogResult.Cancel;
            btnDone.Text = S.ButtonDone;
            btnDone.FitWidth(96);
            btnDone.Click += delegate { Done(); };
            CancelButton = btnCancel;

            Controls.AddRange(new Control[]
            {
                lblRem, cmbRem, lblSettlement, settlements, lblStreet, streets, lblHouse, houses, lblResult, lblVariant, cmbVariant,
                lblStatus, btnRetry, lblQueue, cmbQueue, lblName, nameField, lblNameHint, lblError, btnCancel, btnDone
            });

            ClientSize = new Size(Ui.S(Width96), Ui.S(600));
            T.Apply(this);
            ResumeLayout(false);

            // Fill in the edited entry.
            if (existing != null)
            {
                txtName.Text = existing.Label ?? "";
                if (existing.Queue != null && !cmbQueue.Items.Contains(existing.Queue)) cmbQueue.Items.Add(existing.Queue);
                cmbQueue.SelectedItem = existing.Queue;
            }
            bool byAddress = existing == null || existing.HasAddress;
            tabAddress.Checked = byAddress;
            tabQueue.Checked = !byAddress;
            SetMode(!byAddress);
            if (existing != null && existing.HasAddress)
            {
                wantSettlement = existing.SettlementId;
                wantStreet = new List<int>(existing.StreetIds);
                wantHouse = existing.House;
                SelectRem(existing.RemId);
            }
            else
            {
                SelectRem(7);       // Житомирський
            }
        }

        /// <summary>Picks an address as editing a saved one would (used by the screenshot tool).</summary>
        internal void PickForTest(int settlementId, int streetId, string house)
        {
            wantSettlement = settlementId;
            wantStreet = new List<int> { streetId };
            wantHouse = house;
            OnRem();
        }

        /// <summary>A list or combo entry: the shown text and the value behind it.</summary>
        private sealed class Item
        {
            public Item(string text, object value)
            {
                Text = text;
                Value = value;
            }

            public string Text;
            public object Value;

            public override string ToString()
            {
                return Text;
            }
        }

        // ---- window ------------------------------------------------------------------

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            T.ApplyFrame(this);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Arrange();
            if (queueMode) cmbQueue.Focus();
            else settlements.FocusSearch();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            BringToFront();     // above Preferences, also when Preferences was brought up as the top window
            Activate();
        }

        private void SetMode(bool queueOnly)
        {
            queueMode = queueOnly;
            SuspendLayout();
            foreach (Control c in new Control[] { lblRem, cmbRem, lblSettlement, settlements, lblStreet, streets, lblHouse, houses, lblResult, lblStatus })
            {
                c.Visible = !queueOnly;
            }
            lblQueue.Visible = queueOnly;
            cmbQueue.Visible = queueOnly;
            ShowResult();
            ResumeLayout(false);
            if (IsHandleCreated) Arrange();
        }

        private void Arrange()
        {
            SuspendLayout();
            int margin = Ui.S(20), width = ClientSize.Width - 2 * margin, gap = Ui.S(16);
            int col = (width - gap) / 2;
            int y = Ui.S(8);
            tabAddress.Location = new Point(margin - Ui.S(8), y);
            tabQueue.Location = new Point(tabAddress.Right + Ui.S(4), y);
            y = tabAddress.Bottom + Ui.S(12);

            if (!queueMode)
            {
                y = Ui.Fit(lblRem, margin, y, width) + Ui.S(4);
                cmbRem.SetBounds(margin, y, col, cmbRem.Height);
                y = cmbRem.Bottom + Ui.S(12);

                int top = y;
                y = Ui.Fit(lblSettlement, margin, top, col) + Ui.S(4);
                settlements.SetBounds(margin, y, col, Ui.S(200));
                Ui.Fit(lblStreet, margin + col + gap, top, col);
                streets.SetBounds(margin + col + gap, y, col, Ui.S(200));
                y = settlements.Bottom + Ui.S(12);

                top = y;
                y = Ui.Fit(lblHouse, margin, top, col) + Ui.S(4);
                houses.SetBounds(margin, y, col, Ui.S(160));
                int ry = y + Ui.S(4);
                int rx = margin + col + gap;
                if (lblResult.Text.Length > 0) ry = Ui.Fit(lblResult, rx, ry, col) + Ui.S(8);
                lblResult.Visible = lblResult.Text.Length > 0;
                bool variants = cmbVariant.Items.Count > 1;
                lblVariant.Visible = variants;
                cmbVariant.Visible = variants;
                if (variants)
                {
                    ry = Ui.Fit(lblVariant, rx, ry, col) + Ui.S(4);
                    cmbVariant.SetBounds(rx, ry, col, cmbVariant.Height);
                    ry = cmbVariant.Bottom + Ui.S(8);
                }
                lblStatus.Visible = statusShown;
                btnRetry.Visible = retry != null;
                if (statusShown) ry = Ui.Fit(lblStatus, rx, ry, col) + Ui.S(8);
                if (retry != null) btnRetry.Location = new Point(rx, ry);
                y = houses.Bottom + Ui.S(16);
            }
            else
            {
                lblVariant.Visible = cmbVariant.Visible = btnRetry.Visible = false;
                y = Ui.Fit(lblQueue, margin, y, width) + Ui.S(4);
                cmbQueue.Location = new Point(margin, y);
                y = cmbQueue.Bottom + Ui.S(16);
            }

            y = Ui.Fit(lblName, margin, y, width) + Ui.S(4);
            nameField.SetBounds(margin, y, col, nameField.Height);
            y = Ui.Fit(lblNameHint, margin, nameField.Bottom + Ui.S(4), width);
            lblError.Visible = errorShown;
            if (errorShown) y = Ui.Fit(lblError, margin, y + Ui.S(8), width);

            y += Ui.S(20);
            btnDone.Location = new Point(margin + width - btnDone.Width, y);
            btnCancel.Location = new Point(btnDone.Left - Ui.S(8) - btnCancel.Width, y);
            ClientSize = new Size(Ui.S(Width96), btnDone.Bottom + margin);
            ResumeLayout(false);
            Invalidate(true);
        }

        // ---- loading -----------------------------------------------------------------

        /// <summary>Runs <paramref name="work"/> in the background and hands its result to <paramref name="done"/>, unless a newer request started.</summary>
        private void Fetch<TResult>(Func<TResult> work, Action<TResult> done, Action again)
        {
            int mine = ++version;
            ShowStatus(S.LoadingList, null);
            Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.None, TaskScheduler.Default)
                .ContinueWith(delegate(Task<TResult> t)
                {
                    if (IsDisposed || mine != version) return;
                    if (t.IsFaulted)
                    {
                        ShowStatus(string.Format(S.LoadFailed, ScheduleFetcher.Describe(t.Exception.GetBaseException())), again);
                        return;
                    }
                    ShowStatus(null, null);
                    done(t.Result);
                }, CancellationToken.None, TaskContinuationOptions.None, ui);
        }

        private void ShowStatus(string text, Action again)
        {
            lblStatus.Text = text ?? "";
            statusShown = !string.IsNullOrEmpty(text);
            retry = again;
            if (IsHandleCreated) Arrange();
        }

        private RemInfo Rem
        {
            get
            {
                var item = cmbRem.SelectedItem as Item;
                return item != null ? (RemInfo)item.Value : null;
            }
        }

        private void SelectRem(int ztoeId)
        {
            for (int i = 0; i < cmbRem.Items.Count; i++)
            {
                if (((RemInfo)((Item)cmbRem.Items[i]).Value).ZtoeId == ztoeId) cmbRem.SelectedIndex = i;
            }
        }

        private void OnRem()
        {
            settlements.SetItems(null);
            streets.SetItems(null);
            houses.SetItems(null);
            ClearResult();
            var rem = Rem;
            if (rem == null) return;
            Fetch(delegate { return AddressDirectory.Settlements(rem.ZtoeId, false); }, delegate(List<ZtoeOption> list)
            {
                var items = new List<object>();
                object pick = null;
                foreach (var o in list)
                {
                    var item = new Item(ZtoeAddressParser.FormatSettlement(o.Label), o);
                    items.Add(item);
                    if (o.Id == wantSettlement) pick = item;
                }
                wantSettlement = 0;
                settlements.SetItems(items);
                if (pick != null) settlements.Select(pick);
            }, OnRem);
        }

        private ZtoeOption Settlement
        {
            get
            {
                var item = settlements.Selected as Item;
                return item != null ? (ZtoeOption)item.Value : null;
            }
        }

        private ZtoeStreet Street
        {
            get
            {
                var item = streets.Selected as Item;
                return item != null ? (ZtoeStreet)item.Value : null;
            }
        }

        private ZtoeHouse House
        {
            get
            {
                var item = houses.Selected as Item;
                return item != null ? (ZtoeHouse)item.Value : null;
            }
        }

        private void OnSettlement()
        {
            streets.SetItems(null);
            houses.SetItems(null);
            ClearResult();
            var rem = Rem;
            var settlement = Settlement;
            if (rem == null || settlement == null) return;
            Fetch(delegate { return AddressDirectory.Streets(rem.ZtoeId, settlement.Id, false); }, delegate(List<ZtoeStreet> list)
            {
                var items = new List<object>();
                object pick = null;
                foreach (var st in list)
                {
                    var item = new Item(st.Name, st);
                    items.Add(item);
                    if (wantStreet != null && wantStreet.Exists(delegate(int id) { return st.Ids.Contains(id); })) pick = item;
                }
                wantStreet = null;
                streets.SetItems(items);
                if (pick != null) streets.Select(pick);
                else streets.FocusSearch();
            }, OnSettlement);
        }

        private void OnStreet()
        {
            houses.SetItems(null);
            ClearResult();
            var rem = Rem;
            var settlement = Settlement;
            var street = Street;
            if (rem == null || settlement == null || street == null) return;
            Fetch(delegate { return AddressDirectory.Houses(rem.ZtoeId, settlement.Id, street.Name, street.Ids, AddressDirectory.HouseAge); },
                delegate(List<ZtoeHouse> list)
                {
                    var items = new List<object>();
                    object pick = null;
                    var key = wantHouse != null ? HouseKey.Of(wantHouse) : null;
                    foreach (var h in list)
                    {
                        var item = new Item(h.Name, h);
                        items.Add(item);
                        if (key != null && HouseKey.Of(h.Name) == key) pick = item;
                    }
                    wantHouse = null;
                    houses.SetItems(items);
                    if (pick != null) houses.Select(pick);
                    else houses.FocusSearch();
                }, OnStreet);
        }

        private void OnHouse()
        {
            cmbVariant.Items.Clear();
            var house = House;
            if (house != null)
            {
                foreach (var v in house.Variants) cmbVariant.Items.Add(new Item(S.VariantText(v), v));
                // An edited address keeps the variant chosen before; otherwise the households' one.
                HouseVariant pick = existing != null && existing.HasAddress && HouseKey.Of(existing.House) == HouseKey.Of(house.Name)
                    ? HouseVariants.Pick(house.Variants, existing.Queue ?? "", existing.Consumers)
                    : HouseVariants.Pick(house.Variants, null, null);
                for (int i = 0; i < cmbVariant.Items.Count; i++)
                {
                    if (((Item)cmbVariant.Items[i]).Value == pick) cmbVariant.SelectedIndex = i;
                }
            }
            ShowResult();
        }

        private HouseVariant Variant
        {
            get
            {
                var item = cmbVariant.SelectedItem as Item;
                return item != null ? (HouseVariant)item.Value : null;
            }
        }

        private void ClearResult()
        {
            cmbVariant.Items.Clear();
            ShowResult();
        }

        private void ShowResult()
        {
            var v = Variant;
            lblResult.Text = queueMode || v == null ? "" : (v.Queue.Length > 0 ? string.Format(S.QueueBadge, v.Queue) : (v.StatusText ?? S.NoQueueBadge));
            lblResult.Font = v != null && v.Queue.Length == 0 ? Ui.Body : Ui.Subtitle;
            SetError(null);
            UpdateDone();
            if (IsHandleCreated) Arrange();
        }

        private void UpdateDone()
        {
            btnDone.Enabled = queueMode ? cmbQueue.SelectedItem != null : Variant != null;
        }

        private void SetError(string text)
        {
            lblError.Text = text ?? "";
            errorShown = !string.IsNullOrEmpty(text);
        }

        // ---- result ------------------------------------------------------------------

        private void Done()
        {
            var a = existing != null ? existing.Clone() : new SavedAddress();
            var oldKey = existing != null ? existing.Key : null;
            a.Label = SavedAddress.CleanLabel(txtName.Text);
            a.Consumers.Clear();
            a.StreetIds.Clear();
            if (queueMode)
            {
                a.RemId = 0;
                a.SettlementId = 0;
                a.SettlementName = null;
                a.StreetName = null;
                a.House = null;
                a.Queue = cmbQueue.SelectedItem as string;
                a.StatusText = null;
            }
            else
            {
                var v = Variant;
                var house = House;
                if (v == null || house == null) return;
                a.RemId = Rem.ZtoeId;
                a.SettlementId = Settlement.Id;
                a.SettlementName = ZtoeAddressParser.FormatSettlement(Settlement.Label);
                a.StreetIds.AddRange(Street.Ids);
                a.StreetName = Street.Name;
                a.House = house.Name;
                a.Queue = v.Queue.Length > 0 ? v.Queue : null;
                a.StatusText = v.Queue.Length > 0 ? null : v.StatusText;
                a.Consumers.AddRange(v.Consumers);
                a.CheckedUtc = DateTime.UtcNow;
            }
            if (a.Key != oldKey)
            {
                a.PowerOnCityIds.Clear();
                a.PowerOnStreetIds.Clear();
                a.PowerOnResolvedUtc = null;
            }
            if (isDuplicate != null && isDuplicate(a))
            {
                SetError(S.DuplicateAddress);
                Arrange();
                return;
            }
            a.Edited = true;
            Result = a;
            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && btnDone.Enabled && !btnCancel.Focused)
            {
                Done();
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }
    }

    /// <summary>A search field above a list: typing keeps the entries that contain the text (case and apostrophes ignored).</summary>
    internal sealed class SearchList : Panel
    {
        private readonly TextBox search = new TextBox();
        private readonly FieldHost field;
        private readonly FluentList list = new FluentList();
        private List<object> all = new List<object>();
        private bool filling;

        public event EventHandler SelectionChanged;

        public SearchList(string name, string searchHint)
        {
            search.AccessibleName = name + ": " + searchHint;
            field = new FieldHost(search, Ui.S(100));
            list.AccessibleName = name;
            Controls.Add(field);
            Controls.Add(list);
            search.TextChanged += delegate { Refill(); };
            search.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                // Arrows move through the list while typing.
                if ((e.KeyCode == Keys.Down || e.KeyCode == Keys.Up) && list.Items.Count > 0)
                {
                    int i = list.SelectedIndex + (e.KeyCode == Keys.Down ? 1 : -1);
                    list.SelectedIndex = Math.Max(0, Math.Min(list.Items.Count - 1, i));
                    e.Handled = true;
                }
            };
            search.HandleCreated += delegate { SetCue(search, searchHint); };
            list.SelectedIndexChanged += delegate
            {
                if (!filling && SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
            };
        }

        public object Selected
        {
            get { return list.SelectedItem; }
        }

        public void FocusSearch()
        {
            if (Visible && Enabled) search.Focus();
        }

        public void SetItems(List<object> items)
        {
            all = items ?? new List<object>();
            filling = true;
            search.Text = "";
            filling = false;
            Refill();
            Enabled = all.Count > 0;
        }

        public void Select(object item)
        {
            if (!list.Items.Contains(item))
            {
                search.Text = "";
            }
            list.SelectedItem = item;
            list.TopIndex = Math.Max(0, list.SelectedIndex - 2);
        }

        private void Refill()
        {
            var previous = list.SelectedItem;
            var text = Fold(search.Text);
            filling = true;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var item in all)
            {
                if (text.Length == 0 || Fold(item.ToString()).Contains(text)) list.Items.Add(item);
            }
            list.EndUpdate();
            if (previous != null && list.Items.Contains(previous)) list.SelectedItem = previous;
            filling = false;
            if (previous != null && list.SelectedItem != previous && SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        private static string Fold(string s)
        {
            return TextNorm.RemoveApostrophes(s ?? "").ToLowerInvariant().Trim();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            field.SetBounds(0, 0, Width, field.Height);
            list.SetBounds(0, field.Bottom + Ui.S(4), Width, Math.Max(Ui.S(40), Height - field.Height - Ui.S(4)));
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, string lParam);

        /// <summary>The grey hint inside an empty search field ("Пошук").</summary>
        private static void SetCue(TextBox box, string text)
        {
            try
            {
                SendMessage(box.Handle, 0x1501 /* EM_SETCUEBANNER */, new IntPtr(1), text);
            }
            catch (EntryPointNotFoundException)
            {
            }
        }
    }

    /// <summary>A list drawn like the Windows 11 lists in both themes (accent fill for the selected row).</summary>
    internal sealed class FluentList : ListBox, IThemed
    {
        private Theme theme = Theme.LightTheme;

        public FluentList()
        {
            DrawMode = DrawMode.OwnerDrawFixed;
            BorderStyle = BorderStyle.FixedSingle;
            IntegralHeight = false;
            Font = Ui.Body;
            ItemHeight = Ui.S(26);
        }

        public void SetTheme(Theme t)
        {
            theme = t;
            BackColor = t.Control;
            ForeColor = t.Text;
            Invalidate();
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(selected ? theme.Accent : theme.Control)) e.Graphics.FillRectangle(b, e.Bounds);
            var r = e.Bounds;
            r.X += Ui.S(8);
            r.Width -= Ui.S(8);
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, r, selected ? theme.OnAccent : (Enabled ? theme.Text : theme.Sub),
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            if ((e.State & DrawItemState.Focus) != 0 && Focused) Ui.FocusRing(e.Graphics, e.Bounds, selected ? theme.OnAccent : theme.Text);
        }
    }
}
