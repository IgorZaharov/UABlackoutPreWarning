// UABlackoutPreWarning - warns before scheduled power outages (ZTOE schedule).
// Copyright (C) 2026 Igor Zakharov
// Licensed under the GNU General Public License v3.0 or later. See LICENSE.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using UABlackoutPreWarning.Core;

namespace UABlackoutPreWarning
{
    /// <summary>
    /// The Preferences window (opened with the gear button), laid out like Windows 11 Settings: sections of
    /// cards, each with a title, a short hint and its control on the right. Nothing is applied until Save.
    /// Built in code (no designer files); laid out in real pixels by <see cref="Arrange"/>.
    /// </summary>
    internal sealed class SettingsForm : Form, IGlassWindow
    {
        /// <summary>Two columns (addresses on the left, the other sections on the right), so the window fits a laptop screen.</summary>
        private const int Width96 = 960;
        private Label rightColumnStart;     // the first section of the right column ("Графік")
        private static readonly string[] LanguageValues =
            { AppSettings.LanguageAuto, AppSettings.LanguageUkrainian, AppSettings.LanguageEnglish };

        private readonly Strings S;
        private readonly TrayContext app;
        private Theme T;

        private readonly TextBox txtUrl = new TextBox();
        private readonly FieldHost urlField;
        private readonly Label lblUrlTitle, lblUrlError;
        private readonly Card urlCard = new Card();
        private readonly LinkLabel lnkQueueHelp;
        private readonly ToolTip tips = new ToolTip();

        // Addresses: a working copy, applied with Save; one card per address plus the "Add" card.
        private AddressBook book = new AddressBook();
        private List<string> knownQueues = new List<string>(AppSettings.DefaultQueues);
        private readonly object addressesMarker = new object();
        private readonly List<AddressCard> addressCards = new List<AddressCard>();
        private readonly Card addCard = new Card();
        private readonly Label lblAddTitle, lblAddHint;
        private readonly FluentButton btnAdd = new FluentButton(ButtonKind.Standard);

        private sealed class AddressCard
        {
            public Card Card;
            public Label Title, Hint, PlannedLabel, EmergencyLabel;
            public ToggleSwitch Planned, Emergency;
            public FluentButton Edit, Up, Delete;
        }
        private readonly NumericUpDown numLead = new NumericUpDown();
        private readonly NumericUpDown numRefresh = new NumericUpDown();
        private readonly FluentButton btnTest = new FluentButton(ButtonKind.Standard);
        private readonly FluentCombo cmbLanguage = new FluentCombo(Ui.S(180));
        private readonly ToggleSwitch chkAutostart = new ToggleSwitch();
        private readonly FluentButton btnDefaults = new FluentButton(ButtonKind.Standard);
        private readonly LinkLabel lnkAbout;
        private readonly StatusLabel lblSaved = new StatusLabel();
        private readonly FluentButton btnCheck = new FluentButton(ButtonKind.Standard);
        private readonly FluentButton btnSave = new FluentButton(ButtonKind.Accent);
        private readonly Timer savedTimer = new Timer();
        private bool urlErrorShown;     // Control.Visible reads false until the window is shown, so keep our own flag

        /// <summary>The window's blocks top-down: a section title (Label) or a row (Row).</summary>
        private readonly List<object> blocks = new List<object>();

        private sealed class Row
        {
            public Card Card;
            public Label Title, Hint;
            public LinkLabel Link;
            public Control Control;
        }

        public SettingsForm(Strings strings, TrayContext context, Theme theme)
        {
            S = strings;
            app = context;
            T = theme;

            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            Font = Ui.Body;
            Text = S.SettingsTitle;
            Icon = AppInfo.LoadIcon(new Size(32, 32));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;

            // Addresses.
            Section(S.SectionAddresses);
            blocks.Add(addressesMarker);
            lblAddTitle = Ui.Label(S.AddAddressTitle, Ui.Body, null);
            lblAddHint = Ui.Label(S.AddAddressHint, Ui.Caption, Theme.RoleSub);
            lnkQueueHelp = Ui.Link(S.QueueHelpLink, Ui.Caption, null);
            lnkQueueHelp.LinkClicked += delegate { ShowQueueHelp(); };
            btnAdd.Text = S.ButtonAdd;
            btnAdd.FitWidth(96);
            btnAdd.Click += delegate { AddAddress(); };
            addCard.Controls.AddRange(new Control[] { lblAddTitle, lblAddHint, lnkQueueHelp, btnAdd });
            Controls.Add(addCard);

            // Schedule.
            rightColumnStart = Section(S.SectionSchedule);
            lblUrlTitle = Ui.Label(S.LabelUrl, Ui.Body, null);
            txtUrl.AccessibleName = S.LabelUrl;
            urlField = new FieldHost(txtUrl, Ui.S(100));
            lblUrlError = Ui.Label("", Ui.Caption, Theme.RoleWarn);   // shown after a failed Save (SetUrlError)
            lblUrlError.Visible = false;
            urlCard.Controls.AddRange(new Control[] { lblUrlTitle, urlField, lblUrlError });
            Controls.Add(urlCard);
            blocks.Add(urlCard);


            // Notifications.
            Section(S.SectionNotifications);
            AddRow(S.LabelLead, S.LeadHint, MinutesBox(numLead, AppSettings.MinLead, AppSettings.MaxLead, S.LabelLead), null);
            AddRow(S.LabelRefresh, S.RefreshHint, MinutesBox(numRefresh, AppSettings.MinRefresh, AppSettings.MaxRefresh, S.LabelRefresh), null);
            btnTest.Text = S.ButtonTest;
            btnTest.FitWidth(96);
            btnTest.Click += delegate { app.SendTestNotification(); };
            AddRow(S.TestTitle, S.TestHint, btnTest, null);

            // System.
            Section(S.SectionSystem);
            cmbLanguage.AccessibleName = S.LabelLanguage;
            cmbLanguage.Items.AddRange(new object[] { S.LanguageAuto, Strings.UkrainianName, Strings.EnglishName });
            AddRow(S.LabelLanguage, S.LanguageHint, cmbLanguage, null);
            chkAutostart.Text = S.StartWithWindows;
            chkAutostart.OnText = S.SwitchOn;
            chkAutostart.OffText = S.SwitchOff;
            chkAutostart.FitWidth();
            var autostartRow = AddRow(S.StartWithWindows, null, chkAutostart, null);
            autostartRow.Title.Click += delegate { chkAutostart.Checked = !chkAutostart.Checked; };
            btnDefaults.Text = S.ButtonDefaults;
            btnDefaults.FitWidth(96);
            btnDefaults.Click += delegate { RestoreDefaults(); };
            AddRow(S.DefaultsTitle, S.DefaultsHint, btnDefaults, null);

            // Footer: About link and "Saved" on the left, Check now and Save on the right.
            lnkAbout = Ui.Link(S.MenuAbout, Ui.Body, null);
            lnkAbout.LinkClicked += delegate { app.ShowAbout(); };
            lblSaved.Font = Ui.Body;
            lblSaved.Tag = Theme.RoleSub;
            lblSaved.UseMnemonic = false;
            lblSaved.TextAlign = ContentAlignment.MiddleRight;
            lblSaved.AutoEllipsis = true;
            btnCheck.Text = S.ButtonCheckNow;
            btnCheck.FitWidth(96);
            btnCheck.Click += delegate { app.RefreshNow(); };
            btnSave.Text = S.ButtonSave;
            btnSave.FitWidth(96);
            btnSave.Click += delegate { Save(); };
            Controls.AddRange(new Control[] { lnkAbout, lblSaved, btnCheck, btnSave });
            AcceptButton = btnSave;

            savedTimer.Interval = 3000;
            savedTimer.Tick += delegate
            {
                savedTimer.Stop();
                lblSaved.Text = "";
            };

            ClientSize = new Size(Ui.S(Width96), Ui.S(600));
            ApplyTheme(T);
            Arrange();
            ResumeLayout(false);
        }

        private Label Section(string title)
        {
            var l = Ui.Label(title, Ui.BodyStrong, null);
            Controls.Add(l);
            blocks.Add(l);
            return l;
        }

        private Row AddRow(string title, string hint, Control control, LinkLabel link)
        {
            var row = new Row();
            row.Card = new Card();
            row.Title = Ui.Label(title, Ui.Body, null);
            row.Card.Controls.Add(row.Title);
            if (hint != null)
            {
                row.Hint = Ui.Label(hint, Ui.Caption, Theme.RoleSub);
                row.Card.Controls.Add(row.Hint);
            }
            if (link != null)
            {
                row.Link = link;
                row.Card.Controls.Add(link);
            }
            row.Control = control;
            row.Card.Controls.Add(control);
            Controls.Add(row.Card);
            blocks.Add(row);
            return row;
        }

        /// <summary>A number field (no spin buttons; arrow keys and the wheel change it) followed by "хв".</summary>
        private Panel MinutesBox(NumericUpDown n, int min, int max, string name)
        {
            n.Minimum = min;
            n.Maximum = max;
            n.TextAlign = HorizontalAlignment.Right;
            n.AccessibleName = name;
            n.AccessibleDescription = S.Minutes;
            var field = new FieldHost(n, Ui.S(72));
            var unit = Ui.Inline(S.Minutes, Ui.Body, Theme.RoleSub);
            var box = new Panel();
            box.Controls.Add(field);
            box.Controls.Add(unit);
            unit.Location = new Point(field.Right + Ui.S(8), (field.Height - unit.Height) / 2);
            box.Size = new Size(field.Width + Ui.S(8) + Math.Max(unit.Width, Ui.S(24)), field.Height);
            return box;
        }

        /// <summary>Places the sections and cards top-down in real pixels and fits the window height.</summary>
        private void Arrange()
        {
            SuspendLayout();
            int outer = Ui.S(16), gap = Ui.S(16), pad = Ui.S(16);
            int full = Ui.S(Width96) - 2 * outer;
            int width = (full - gap) / 2, inner = width - 2 * pad;
            int margin = outer;                                       // left edge of the current column
            int scroll = AutoScroll ? AutoScrollPosition.Y : 0;      // controls sit in scrolled client coordinates
            int top0 = Ui.S(4) + scroll;
            int y = top0, leftBottom = top0;
            object previous = null;
            foreach (var block in blocks)
            {
                if (block == rightColumnStart)
                {
                    leftBottom = y;
                    margin = outer + width + gap;
                    y = top0;
                    previous = null;
                }
                var title = block as Label;
                if (title != null)
                {
                    y = Ui.Fit(title, margin + Ui.S(2), y + (previous == null ? Ui.S(4) : Ui.S(16)), width - Ui.S(4)) + Ui.S(6);
                }
                else if (block == addressesMarker)
                {
                    y = ArrangeAddresses(margin, y, width, pad, inner);
                }
                else if (block == urlCard)
                {
                    int cy = Ui.Fit(lblUrlTitle, pad, Ui.S(12), inner);
                    urlField.SetBounds(pad, cy + Ui.S(8), inner, urlField.Height);
                    cy = urlField.Bottom;
                    if (urlErrorShown) cy = Ui.Fit(lblUrlError, pad, cy + Ui.S(6), inner);
                    urlCard.SetBounds(margin, y, width, cy + Ui.S(12));
                    y = urlCard.Bottom + Ui.S(4);
                }
                else
                {
                    var row = (Row)block;
                    int textWidth = inner - row.Control.Width - Ui.S(16);
                    var titleHeight = Ui.TextHeight(row.Title.Text, row.Title.Font, textWidth);
                    int textHeight = titleHeight;
                    if (row.Hint != null) textHeight += Ui.TextHeight(row.Hint.Text, row.Hint.Font, textWidth);
                    if (row.Link != null) textHeight += Ui.S(2) + row.Link.Height;
                    int content = Math.Max(textHeight, row.Control.Height);
                    int height = Math.Max(Ui.S(60), content + Ui.S(24));
                    int ty = (height - textHeight) / 2;
                    ty = Ui.Fit(row.Title, pad, ty, textWidth);
                    if (row.Hint != null) ty = Ui.Fit(row.Hint, pad, ty, textWidth);
                    if (row.Link != null) row.Link.Location = new Point(pad, ty + Ui.S(2));
                    row.Control.Location = new Point(pad + inner - row.Control.Width, (height - row.Control.Height) / 2);
                    row.Card.SetBounds(margin, y, width, height);
                    y = row.Card.Bottom + Ui.S(4);
                }
                previous = block;
            }

            // Footer, across both columns.
            margin = outer;
            int top = Math.Max(y, leftBottom) + Ui.S(16);
            btnSave.Location = new Point(outer + full - btnSave.Width, top);
            btnCheck.Location = new Point(btnSave.Left - Ui.S(8) - btnCheck.Width, top);
            lnkAbout.Location = new Point(margin + Ui.S(2), top + (btnSave.Height - lnkAbout.Height) / 2);
            int savedLeft = lnkAbout.Right + Ui.S(16);
            lblSaved.SetBounds(savedLeft, top, Math.Max(0, btnCheck.Left - Ui.S(12) - savedLeft), btnSave.Height);
            FitToScreen(btnSave.Bottom - scroll + margin);
            ResumeLayout(false);
        }

        /// <summary>
        /// The window is as tall as its content, but never taller than the screen's working area (five address cards
        /// at 125 % would push Save off a 1080p screen): then it scrolls, and it is moved up to stay on the screen.
        /// </summary>
        private void FitToScreen(int contentHeight)
        {
            var area = Screen.FromControl(this).WorkingArea;
            int frame = Height - ClientSize.Height;
            int max = area.Height - frame;
            if (contentHeight <= max)
            {
                AutoScroll = false;
                ClientSize = new Size(Ui.S(Width96), contentHeight);
            }
            else
            {
                AutoScroll = true;
                AutoScrollMinSize = new Size(0, contentHeight);
                ClientSize = new Size(Ui.S(Width96) + SystemInformation.VerticalScrollBarWidth, max);
            }
            if (Bottom > area.Bottom) Top = Math.Max(area.Top, area.Bottom - Height);
        }

        // ---- addresses ------------------------------------------------------------

        /// <summary>Places the address cards and the Add card from <paramref name="y"/>; returns the next free y.</summary>
        private int ArrangeAddresses(int margin, int y, int width, int pad, int inner)
        {
            foreach (var c in addressCards)
            {
                int buttons = c.Edit.Width + c.Up.Width + c.Delete.Width + Ui.S(8);
                int textWidth = inner - buttons - Ui.S(8);
                int cy = Ui.Fit(c.Title, pad, Ui.S(12), textWidth);
                cy = Ui.Fit(c.Hint, pad, cy + Ui.S(2), textWidth);
                c.Delete.Location = new Point(pad + inner - c.Delete.Width + Ui.S(6), Ui.S(8));
                c.Up.Location = new Point(c.Delete.Left - Ui.S(4) - c.Up.Width, Ui.S(8));
                c.Edit.Location = new Point(c.Up.Left - Ui.S(4) - c.Edit.Width, Ui.S(8));
                cy = Math.Max(cy, c.Edit.Bottom) + Ui.S(6);
                c.PlannedLabel.Location = new Point(pad, cy + (c.Planned.Height - c.PlannedLabel.Height) / 2);
                c.Planned.Location = new Point(c.PlannedLabel.Right + Ui.S(4), cy);
                c.EmergencyLabel.Location = new Point(c.Planned.Right + Ui.S(24), c.PlannedLabel.Top);
                c.Emergency.Location = new Point(c.EmergencyLabel.Right + Ui.S(4), cy);
                c.Card.SetBounds(margin, y, width, c.Planned.Bottom + Ui.S(10));
                y = c.Card.Bottom + Ui.S(4);
            }
            int textW = inner - btnAdd.Width - Ui.S(16);
            int th = Ui.TextHeight(lblAddTitle.Text, lblAddTitle.Font, textW) + Ui.TextHeight(lblAddHint.Text, lblAddHint.Font, textW) +
                     Ui.S(2) + lnkQueueHelp.Height;
            int height = Math.Max(Ui.S(60), th + Ui.S(24));
            int ty = Ui.Fit(lblAddTitle, pad, (height - th) / 2, textW);
            ty = Ui.Fit(lblAddHint, pad, ty, textW);
            lnkQueueHelp.Location = new Point(pad, ty + Ui.S(2));
            btnAdd.Location = new Point(pad + inner - btnAdd.Width, (height - btnAdd.Height) / 2);
            addCard.SetBounds(margin, y, width, height);
            return addCard.Bottom + Ui.S(4);
        }

        /// <summary>Rebuilds the address cards from the working copy.</summary>
        private void ShowAddresses()
        {
            SuspendLayout();
            tips.RemoveAll();
            foreach (var c in addressCards)
            {
                Controls.Remove(c.Card);
                c.Card.Dispose();
            }
            addressCards.Clear();
            for (int i = 0; i < book.Count; i++)
            {
                var a = book.Items[i];
                var c = new AddressCard();
                c.Card = new Card();
                c.Title = Ui.Label(a.DisplayLabel(S), Ui.BodyStrong, null);
                c.Hint = Ui.Label(Describe(a), Ui.Caption, Theme.RoleSub);
                c.PlannedLabel = Ui.Inline(S.SwitchPlanned, Ui.Body, null);
                c.EmergencyLabel = Ui.Inline(S.SwitchEmergency, Ui.Body, a.HasAddress ? null : Theme.RoleSub);
                c.Planned = new ToggleSwitch();
                c.Planned.Text = a.DisplayLabel(S) + ": " + S.SwitchPlanned;
                c.Planned.FitWidth();
                c.Planned.Checked = a.Planned;
                c.Emergency = new ToggleSwitch();
                c.Emergency.Text = a.DisplayLabel(S) + ": " + S.SwitchEmergency;
                c.Emergency.FitWidth();
                c.Emergency.Checked = a.HasAddress && a.Emergency;
                c.Emergency.Enabled = a.HasAddress;
                if (!a.HasAddress)
                {
                    tips.SetToolTip(c.Emergency, S.EmergencyNeedsAddress);
                    tips.SetToolTip(c.EmergencyLabel, S.EmergencyNeedsAddress);
                    c.Emergency.AccessibleDescription = S.EmergencyNeedsAddress;
                }
                c.Edit = FluentButton.Icon(Ui.GlyphEdit, "✎", a.DisplayLabel(S) + ": " + S.ButtonEdit);
                c.Up = FluentButton.Icon(Ui.GlyphUp, "↑", a.DisplayLabel(S) + ": " + S.ButtonUp);
                c.Delete = FluentButton.Icon(Ui.GlyphDelete, "✕", a.DisplayLabel(S) + ": " + S.ButtonDelete);
                tips.SetToolTip(c.Edit, S.ButtonEdit);
                tips.SetToolTip(c.Up, S.ButtonUp);
                tips.SetToolTip(c.Delete, S.ButtonDelete);
                c.Up.Enabled = i > 0;
                var id = a.Id;
                c.Planned.CheckedChanged += delegate(object sender, EventArgs e)
                {
                    var item = book.Find(id);
                    if (item != null) item.Planned = ((ToggleSwitch)sender).Checked;
                    NotSaved();
                };
                c.Emergency.CheckedChanged += delegate(object sender, EventArgs e)
                {
                    var item = book.Find(id);
                    if (item != null && item.HasAddress) item.Emergency = ((ToggleSwitch)sender).Checked;
                    NotSaved();
                };
                c.PlannedLabel.Click += delegate { c.Planned.Checked = !c.Planned.Checked; };
                c.EmergencyLabel.Click += delegate { if (c.Emergency.Enabled) c.Emergency.Checked = !c.Emergency.Checked; };
                c.Edit.Click += delegate { EditAddress(id); };
                c.Up.Click += delegate { MoveUp(id); };
                c.Delete.Click += delegate { DeleteAddress(id); };
                c.Card.Controls.AddRange(new Control[] { c.Title, c.Hint, c.Edit, c.Up, c.Delete, c.PlannedLabel, c.Planned, c.EmergencyLabel, c.Emergency });
                Controls.Add(c.Card);
                addressCards.Add(c);
                T.Apply(c.Card);
            }
            btnAdd.Enabled = book.Count < AddressBook.MaxItems;
            ResumeLayout(false);
            Arrange();
        }

        /// <summary>"м. Житомир, вул. Київська, 77 · черга 5.2", or "Лише черга 5.2".</summary>
        private string Describe(SavedAddress a)
        {
            if (!a.HasAddress) return string.Format(S.QueueOnly, a.Queue);
            var queue = a.Queue != null ? string.Format(S.QueueLower, a.Queue) : (a.StatusText ?? S.NoQueueBadge);
            return a.AddressLine(S) + " · " + queue;
        }

        /// <summary>Opens the address picker for a new address (also on the first start).</summary>
        public void AddAddress()
        {
            if (book.Count >= AddressBook.MaxItems) return;
            var picked = Pick(null);
            if (picked == null || !book.Add(picked)) return;
            ShowAddresses();
            NotSaved();
        }

        private void EditAddress(string id)
        {
            var a = book.Find(id);
            if (a == null) return;
            var picked = Pick(a);
            if (picked == null || !book.Replace(picked)) return;
            ShowAddresses();
            NotSaved();
        }

        private SavedAddress Pick(SavedAddress existing)
        {
            using (var dialog = new AddressForm(S, T, existing, knownQueues, delegate(SavedAddress candidate)
            {
                return book.FindDuplicate(candidate, existing != null ? existing.Id : null) != null;
            }))
            {
                return dialog.ShowDialog(this) == DialogResult.OK ? dialog.Result : null;
            }
        }

        private void MoveUp(string id)
        {
            int i = book.IndexOf(id);
            if (i <= 0) return;
            book.Move(id, i - 1);
            ShowAddresses();
            NotSaved();
            var card = addressCards[i - 1];
            (card.Up.Enabled ? card.Up : card.Edit).Focus();
        }

        private void DeleteAddress(string id)
        {
            int i = book.IndexOf(id);
            if (!book.Remove(id)) return;
            ShowAddresses();
            NotSaved();
            if (addressCards.Count > 0) addressCards[Math.Min(i, addressCards.Count - 1)].Edit.Focus();
            else btnAdd.Focus();
        }

        private void NotSaved()
        {
            savedTimer.Stop();
            ShowSavedText(S.NotSavedYet);
        }

        // ---- theme -------------------------------------------------------------

        /// <summary>Recolours the window in place; field values and unsaved edits stay as they are.</summary>
        public void ApplyTheme(Theme theme)
        {
            T = theme;
            SuspendLayout();
            T.Apply(this);
            T.ApplyFrame(this);
            ResumeLayout(false);
            Invalidate(true);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            T.ApplyFrame(this);
        }

        // ---- Mica-like backdrop (see Backdrop) ------------------------------------

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Backdrop.Paint(e.Graphics, this, T);
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            Invalidate(true);       // Mica shows only while the window is active
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Invalidate(true);
        }

        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            if (Backdrop.Enabled(T)) Invalidate(true);    // the wallpaper behind the window has changed
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            Arrange();      // the drop-downs know their final height only once their handles exist
        }

        private void ShowQueueHelp()
        {
            using (var help = new QueueHelpForm(S, T))
            {
                help.ShowDialog(this);
            }
        }

        // ---- data in and out ---------------------------------------------------

        public void LoadSettings(AppSettings s)
        {
            txtUrl.Text = s.ScheduleUrl;
            SetUrlError(null);
            knownQueues = s.KnownQueueList();
            book = s.Addresses != null ? s.Addresses.Clone() : new AddressBook();
            ShowAddresses();
            numLead.Value = Clamp(s.LeadMinutes, numLead);
            numRefresh.Value = Clamp(s.RefreshMinutes, numRefresh);
            cmbLanguage.SelectedIndex = Math.Max(0, Array.IndexOf(LanguageValues, s.Language));
            chkAutostart.Checked = s.StartWithWindows;
            lblSaved.Text = "";
        }

        /// <summary>New row labels arrived from the site (for the "queue only" choice of the address picker).</summary>
        public void UpdateQueueList(List<string> queues, string savedQueue)
        {
            knownQueues = new List<string>(queues);
        }

        private void RestoreDefaults()
        {
            var d = new AppSettings();
            txtUrl.Text = d.ScheduleUrl;
            SetUrlError(null);
            numLead.Value = Clamp(d.LeadMinutes, numLead);
            numRefresh.Value = Clamp(d.RefreshMinutes, numRefresh);
            cmbLanguage.SelectedIndex = 0;
            chkAutostart.Checked = d.StartWithWindows;

            savedTimer.Stop();
            ShowSavedText(S.NotSavedYet);
            btnSave.Focus();
        }

        private void Save()
        {
            var url = txtUrl.Text.Trim();
            if (!AppSettings.IsValidUrl(url))
            {
                SetUrlError(S.InvalidUrl);
                txtUrl.Focus();
                return;
            }
            SetUrlError(null);

            var s = new AppSettings();
            s.ScheduleUrl = url;
            s.Addresses = book.Clone();
            s.Queue = book.Main != null && book.Main.Queue != null ? book.Main.Queue : AppSettings.DefaultQueue;
            s.LeadMinutes = (int)numLead.Value;
            s.RefreshMinutes = (int)numRefresh.Value;
            s.Language = LanguageValues[Math.Max(0, cmbLanguage.SelectedIndex)];
            s.StartWithWindows = chkAutostart.Checked;
            app.ApplySettings(s);
            book = app.Addresses;       // what was saved, with the results of checks that ran meanwhile
            ShowAddresses();
            ShowSaved();
        }

        /// <summary>"Saved" for 3 seconds, announced to screen readers.</summary>
        public void ShowSaved()
        {
            ShowSavedText(S.Saved);
            savedTimer.Stop();
            savedTimer.Start();
        }

        /// <summary>After a rebuild (language change): keyboard focus back on Save, where the user left it.</summary>
        public void FocusSave()
        {
            Activate();
            btnSave.Focus();
        }

        private void ShowSavedText(string text)
        {
            lblSaved.Text = text;
            lblSaved.Announce();
        }

        /// <summary>
        /// Shows <paramref name="text"/> under the address field (null hides it) and makes it the field's
        /// accessible description, so it is read out when focus returns to the field.
        /// </summary>
        private void SetUrlError(string text)
        {
            bool show = !string.IsNullOrEmpty(text);
            lblUrlError.Text = show ? text : "";
            txtUrl.AccessibleDescription = show ? text : null;
            if (urlErrorShown == show) return;
            urlErrorShown = show;
            lblUrlError.Visible = show;
            Arrange();
        }

        private static decimal Clamp(int value, NumericUpDown n)
        {
            return Math.Max(n.Minimum, Math.Min(n.Maximum, value));
        }

        // ---- window behaviour --------------------------------------------------

        /// <summary>Places the window over <paramref name="anchor"/> (or the screen centre) before it is shown.</summary>
        public void PlaceOver(Form anchor)
        {
            Rectangle area;
            if (anchor != null && anchor.Visible && anchor.WindowState == FormWindowState.Normal)
            {
                var b = anchor.Bounds;
                Location = new Point(b.Left + (b.Width - Width) / 2, b.Top + Math.Max(0, (b.Height - Height) / 3));
                area = Screen.FromControl(anchor).WorkingArea;
            }
            else
            {
                area = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
            }
            // Keep it fully on the screen.
            Left = Math.Max(area.Left, Math.Min(Left, area.Right - Width));
            Top = Math.Max(area.Top, Math.Min(Top, area.Bottom - Height));
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                Close();
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                savedTimer.Dispose();
                tips.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>A label whose text changes are announced by screen readers (a status message).</summary>
    internal sealed class StatusLabel : Label
    {
        public StatusLabel()
        {
            AccessibleRole = AccessibleRole.StatusBar;
        }

        public void Announce()
        {
            if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
        }
    }
}
