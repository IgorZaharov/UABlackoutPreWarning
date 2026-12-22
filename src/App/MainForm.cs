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
    /// The main window: a toolbar row (queue, settings, about, dark-theme switch), the status card with
    /// today's strip, the site notice and links to the schedules and ZTOE's Facebook page.
    /// Built in code (no designer files); laid out in real pixels by <see cref="Arrange"/>.
    /// </summary>
    internal sealed class MainForm : Form, IGlassWindow
    {
        internal const int Width96 = 560;

        private readonly Strings S;
        private readonly TrayContext app;
        private Theme T;
        private readonly ToolTip tips = new ToolTip();

        private readonly Label lblBadge;
        private readonly FluentButton btnSettings, btnAbout;
        private readonly Panel toolbarDivider = new Panel();
        private readonly Label themeIcon;       // sun in the light theme, moon in the dark one
        private readonly ToggleSwitch themeSwitch = new ToggleSwitch();

        private readonly Card statusCard = new Card();
        private readonly Label lblCaption, lblRange, lblCountdown, lblLegendOff, lblLegendOn;
        private readonly StateBadge stateBadge = new StateBadge();
        private readonly ProgressLine progress = new ProgressLine();
        private readonly TabButton tabToday = new TabButton(), tabTomorrow = new TabButton();
        private bool showTomorrow;      // which day the strip shows (the tabs); kept when the status refreshes
        private readonly Panel swatchOff = new Panel(), swatchOn = new Panel(), swatchEmergency = new Panel();
        private readonly Label lblLegendEmergency, lblEmergency;
        private bool hasEmergencyLine, hasEmergencyLegend;

        // Address tabs (two or more saved addresses) and the address of the shown one.
        private readonly Card addressCard = new Card();
        private readonly List<TabButton> addressTabs = new List<TabButton>();
        private readonly Label lblAddress;
        private bool hasAddressCard, hasAddressTabs, updatingTabs;
        private readonly DayStrip strip = new DayStrip();
        private readonly Label lblStatus;

        private readonly Card noticeCard = new Card();
        private readonly Label noticeIcon, lblNoticeTitle, lblNotice;

        private readonly Label iconSchedules, iconFacebook;
        private readonly LinkLabel lnkSchedules, lnkFacebook;

        private StatusView lastView;
        private bool hasNotice;         // Control.Visible reads false until the window is shown, so keep our own flag

        public MainForm(Strings strings, TrayContext context, Theme theme)
        {
            S = strings;
            app = context;
            T = theme;

            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
            Font = Ui.Body;
            Text = S.AppName;
            Icon = AppInfo.LoadIcon(new Size(32, 32));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;

            // Toolbar row.
            lblBadge = Ui.Inline("", Ui.BodyStrong, null);
            btnSettings = FluentButton.Icon(Ui.GlyphSettings, "⚙", S.SettingsTitle);
            btnSettings.Click += delegate { app.ShowSettings(); };
            btnAbout = FluentButton.Icon(Ui.GlyphHelp, "?", S.MenuAbout);
            btnAbout.Click += delegate { app.ShowAbout(); };
            tips.SetToolTip(btnSettings, S.SettingsTitle);
            tips.SetToolTip(btnAbout, S.MenuAbout);
            toolbarDivider.Tag = Theme.RoleDivider;
            themeIcon = Ui.Glyph(Ui.GlyphSun, null);
            themeSwitch.Text = S.DarkTheme;                 // read by screen readers; the switch draws only its track
            themeSwitch.FitWidth();
            themeSwitch.Checked = T.Dark;
            themeSwitch.CheckedChanged += delegate { app.SetDarkTheme(themeSwitch.Checked); };
            tips.SetToolTip(themeSwitch, S.DarkTheme);
            Controls.AddRange(new Control[] { lblBadge, btnSettings, btnAbout, toolbarDivider, themeIcon, themeSwitch });

            // Status card.
            lblCaption = Ui.Label("", Ui.Body, Theme.RoleSub);
            lblRange = Ui.Inline("", Ui.Title, null);
            lblCountdown = Ui.Inline("", Ui.Body, Theme.RoleWarn);
            tabToday.Checked = true;
            tabToday.CheckedChanged += delegate
            {
                showTomorrow = !tabToday.Checked;
                ShowDay();
            };
            swatchOff.Tag = Theme.RoleStripOff;
            swatchOn.Tag = Theme.RoleStripOn;
            lblLegendOff = Ui.Inline(S.LegendOff, Ui.Caption, Theme.RoleSub);
            lblLegendOn = Ui.Inline(S.LegendOn, Ui.Caption, Theme.RoleSub);
            swatchEmergency.Tag = Theme.RoleStripEmergency;
            lblLegendEmergency = Ui.Inline(S.LegendEmergency, Ui.Caption, Theme.RoleSub);
            // Shown (and placed) by ShowDay only when the day has emergencies or repair works.
            swatchEmergency.Visible = false;
            lblLegendEmergency.Visible = false;
            lblEmergency = Ui.Label("", Ui.Body, Theme.RoleWarn);
            lblEmergency.Visible = false;
            strip.Font = Ui.Caption;
            strip.SetLegend(S.LegendOff, S.LegendOn, S.StripEmergencyTip, S.StripRepairTip);
            statusCard.Controls.AddRange(new Control[]
            {
                stateBadge, lblCaption, lblRange, lblCountdown, progress, lblEmergency, tabToday, tabTomorrow,
                swatchOff, lblLegendOff, swatchOn, lblLegendOn, swatchEmergency, lblLegendEmergency, strip
            });
            Controls.Add(statusCard);

            lblAddress = Ui.Label("", Ui.Caption, Theme.RoleSub);
            addressCard.Controls.Add(lblAddress);
            addressCard.AccessibleName = S.AddressTabs;
            addressCard.Visible = false;
            Controls.Add(addressCard);

            lblStatus = Ui.Label("", Ui.Caption, Theme.RoleSub);
            Controls.Add(lblStatus);

            // Site notice card.
            noticeIcon = Ui.Glyph(Ui.GlyphInfo, null);
            lblNoticeTitle = Ui.Label(S.NoticeTitle, Ui.BodyStrong, null);
            lblNotice = Ui.Label("", Ui.Body, null);
            noticeCard.Controls.AddRange(new Control[] { noticeIcon, lblNoticeTitle, lblNotice });
            Controls.Add(noticeCard);

            // Links.
            iconSchedules = Ui.Glyph(Ui.GlyphCalendar, null);
            lnkSchedules = Ui.Link(S.LinkSchedules, Ui.Body, AppInfo.SchedulesUrl);
            iconFacebook = Ui.Glyph(Ui.GlyphOpen, null);
            lnkFacebook = Ui.Link(S.LinkFacebook, Ui.Body, AppInfo.FacebookUrl);
            Controls.AddRange(new Control[] { iconSchedules, lnkSchedules, iconFacebook, lnkFacebook });

            ClientSize = new Size(Ui.S(Width96), Ui.S(400));
            ApplyTheme(T);
            ResumeLayout(false);
        }

        /// <summary>Recolours the window in place.</summary>
        public void ApplyTheme(Theme theme)
        {
            T = theme;
            SuspendLayout();
            T.Apply(this);
            themeSwitch.Checked = T.Dark;
            if (Ui.Icons != null) themeIcon.Text = T.Dark ? Ui.GlyphMoon : Ui.GlyphSun;
            T.ApplyFrame(this);
            if (lastView != null) ShowStatus(lastView);   // keeps the warning colours of the status labels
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

        // ---- status ------------------------------------------------------------

        public void ShowStatus(StatusView v)
        {
            lastView = v;
            lblBadge.Text = v.QueueBadge;
            lblBadge.ForeColor = v.QueueMissing ? T.Warn : T.Text;
            lblCaption.Text = v.Caption;
            lblRange.Text = v.Range;
            lblCountdown.Text = v.Countdown;
            lblCountdown.ForeColor = v.CountdownIsNote ? T.Sub : T.Warn;
            stateBadge.PowerOff = v.PowerOff;
            progress.AccessibleName = v.Caption;
            progress.SetValue(v.Progress, v.ProgressIsOutage);
            tabToday.Text = S.TabToday + ", " + v.Today.ToString("dd.MM", System.Globalization.CultureInfo.InvariantCulture);
            tabTomorrow.Text = S.TabTomorrow + ", " + v.Today.AddDays(1).ToString("dd.MM", System.Globalization.CultureInfo.InvariantCulture);
            tabToday.FitWidth();
            tabTomorrow.FitWidth();
            ShowDay();
            lblEmergency.Text = v.EmergencyLine ?? "";
            hasEmergencyLine = !string.IsNullOrEmpty(v.EmergencyLine);
            lblEmergency.Visible = hasEmergencyLine;
            ShowAddressTabs(v);
            lblStatus.Text = v.StatusLine;
            lblStatus.ForeColor = v.StatusIsError ? T.Warn : T.Sub;
            lblNotice.Text = v.Notice ?? "";
            hasNotice = !string.IsNullOrEmpty(v.Notice);
            noticeCard.Visible = hasNotice;
            tips.SetToolTip(lblNotice, v.Notice ?? "");
            Arrange();
        }

        /// <summary>Window and taskbar icon: the lit bulb, or the crossed-out one during an outage.</summary>
        public void SetPowerIcon(Icon icon)
        {
            if (Icon != icon) Icon = icon;
        }

        /// <summary>
        /// One tab per saved address (only with two or more), rebuilt when the list or a name changes; the selected
        /// tab follows the shown address. The card also shows the shown address in full.
        /// </summary>
        private void ShowAddressTabs(StatusView v)
        {
            bool same = addressTabs.Count == v.Tabs.Count;
            for (int i = 0; same && i < v.Tabs.Count; i++)
            {
                same = (string)addressTabs[i].Tag == v.Tabs[i].Key && addressTabs[i].Text == v.Tabs[i].Value;
            }
            if (!same)
            {
                foreach (var old in addressTabs)
                {
                    addressCard.Controls.Remove(old);
                    old.Dispose();
                }
                addressTabs.Clear();
                foreach (var pair in v.Tabs)
                {
                    var tab = new TabButton();
                    tab.Text = pair.Value;
                    tab.Tag = pair.Key;
                    tab.AccessibleDescription = S.AddressTabs;
                    tab.FitWidth();
                    tab.Width = Math.Min(tab.Width, Ui.S(Width96 - 64));
                    var id = pair.Key;
                    tab.CheckedChanged += delegate(object sender, EventArgs e)
                    {
                        if (((TabButton)sender).Checked && !updatingTabs) app.SelectAddress(id);
                    };
                    addressTabs.Add(tab);
                    addressCard.Controls.Add(tab);
                }
                T.Apply(addressCard);
            }
            updatingTabs = true;
            foreach (var tab in addressTabs) tab.Checked = (string)tab.Tag == v.SelectedId;
            updatingTabs = false;
            hasAddressTabs = addressTabs.Count > 0;
            lblAddress.Text = v.AddressLine ?? "";
            hasAddressCard = hasAddressTabs || lblAddress.Text.Length > 0;
            addressCard.Visible = hasAddressCard;
        }

        /// <summary>The strip shows the day of the selected tab; "now" is marked on today only.</summary>
        private void ShowDay()
        {
            if (lastView == null) return;
            var slots = showTomorrow ? lastView.TomorrowSlots : lastView.TodaySlots;
            var extra = showTomorrow ? lastView.TomorrowExtra : lastView.TodayExtra;
            strip.SetData(slots, showTomorrow ? -1 : lastView.NowFraction);
            strip.SetExtra(extra);
            bool legend = extra != null;
            if (legend != hasEmergencyLegend)
            {
                hasEmergencyLegend = legend;
                swatchEmergency.Visible = legend;
                lblLegendEmergency.Visible = legend;
                Arrange();
            }
            strip.Message = slots != null ? null : (lastView.NoAddress ? S.AddAddressPrompt : (showTomorrow ? S.StripTomorrowNotPublished : S.NoGridForToday));
            strip.AccessibleName = S.StripDescription(slots, showTomorrow) +
                                   (lastView.EmergencyLine != null ? ". " + lastView.EmergencyLine : "");
        }

        /// <summary>Places every control top-down in real pixels and fits the window height to the content.</summary>
        private void Arrange()
        {
            SuspendLayout();
            int margin = Ui.S(16), width = Ui.S(Width96) - 2 * margin;

            // Toolbar: queue on the left; gear, "?", divider, sun or moon, and switch on the right.
            int top = Ui.S(8), row = Ui.S(36);
            themeSwitch.Location = new Point(margin + width - themeSwitch.Width + Ui.S(3), top + (row - themeSwitch.Height) / 2);
            themeIcon.Location = new Point(themeSwitch.Left - themeIcon.Width, top + (row - themeIcon.Height) / 2);
            toolbarDivider.SetBounds(themeIcon.Left - Ui.S(12), top + Ui.S(8), 1, row - Ui.S(16));
            btnAbout.Location = new Point(toolbarDivider.Left - Ui.S(8) - btnAbout.Width, top);
            btnSettings.Location = new Point(btnAbout.Left - Ui.S(4) - btnSettings.Width, top);
            lblBadge.Location = new Point(margin, top + (row - lblBadge.Height) / 2);

            // Address tabs and the full address of the shown one.
            int pad = Ui.S(16), inner = width - 2 * pad;
            int cardTop = top + row + Ui.S(8);
            if (hasAddressCard)
            {
                int ay = Ui.S(6), ax = pad - Ui.S(8);
                foreach (var tab in addressTabs)
                {
                    if (ax > pad - Ui.S(8) && ax + tab.Width > pad + inner + Ui.S(8))
                    {
                        ax = pad - Ui.S(8);
                        ay += tab.Height;
                    }
                    tab.Location = new Point(ax, ay);
                    ax += tab.Width + Ui.S(4);
                }
                ay = hasAddressTabs ? addressTabs[addressTabs.Count - 1].Bottom + Ui.S(2) : Ui.S(10);
                if (lblAddress.Text.Length > 0) ay = Ui.Fit(lblAddress, pad, ay, inner);
                addressCard.SetBounds(margin, cardTop, width, ay + Ui.S(10));
                cardTop = addressCard.Bottom + Ui.S(8);
            }

            // Status card.
            // Caption with the power-state badge before it.
            stateBadge.Location = new Point(pad, pad);
            int captionLeft = stateBadge.Right + Ui.S(8);
            int captionHeight = Ui.TextHeight(lblCaption.Text, lblCaption.Font, inner - captionLeft + pad);
            Ui.Fit(lblCaption, captionLeft, pad + Math.Max(0, (stateBadge.Height - captionHeight) / 2), inner - captionLeft + pad);
            int y = Math.Max(stateBadge.Bottom, lblCaption.Bottom) + Ui.S(2);
            lblRange.Location = new Point(pad - Ui.S(1), y);
            int gap = Ui.S(12);
            if (lblRange.Right + gap + lblCountdown.Width <= pad + inner)
            {
                // Same baseline as the large time: both bottoms minus their descent (about a fifth of the height).
                lblCountdown.Location = new Point(lblRange.Right + gap,
                    lblRange.Bottom - lblRange.Height / 5 - (lblCountdown.Height - lblCountdown.Height / 5));
                y = lblRange.Bottom;
            }
            else
            {
                lblCountdown.Location = new Point(pad, lblRange.Bottom);
                y = lblCountdown.Bottom;
            }
            // Progress line under the time.
            progress.SetBounds(pad, y + Ui.S(6), inner, progress.Height);
            y = progress.Bottom;
            if (hasEmergencyLine) y = Ui.Fit(lblEmergency, pad, y + Ui.S(8), inner);

            // Day tabs (text aligned with the card's content edge) and the legend on the right.
            y += Ui.S(8);
            tabToday.Location = new Point(pad - Ui.S(8), y);
            tabTomorrow.Location = new Point(tabToday.Right + Ui.S(4), y);
            int sw = Ui.S(10), legendTop = y + (tabToday.Height - lblLegendOn.Height) / 2;
            int legendRight = pad + inner;
            if (hasEmergencyLegend)
            {
                lblLegendEmergency.Location = new Point(legendRight - lblLegendEmergency.Width, legendTop);
                swatchEmergency.SetBounds(lblLegendEmergency.Left - Ui.S(6) - sw, legendTop + (lblLegendEmergency.Height - sw) / 2, sw, sw);
                legendRight = swatchEmergency.Left - Ui.S(12);
            }
            lblLegendOn.Location = new Point(legendRight - lblLegendOn.Width, legendTop);
            swatchOn.SetBounds(lblLegendOn.Left - Ui.S(6) - sw, legendTop + (lblLegendOn.Height - sw) / 2, sw, sw);
            lblLegendOff.Location = new Point(swatchOn.Left - Ui.S(12) - lblLegendOff.Width, legendTop);
            swatchOff.SetBounds(lblLegendOff.Left - Ui.S(6) - sw, swatchOn.Top, sw, sw);
            y = tabToday.Bottom + Ui.S(8);
            strip.SetBounds(pad, y, inner, Ui.S(46));
            statusCard.SetBounds(margin, cardTop, width, strip.Bottom + pad);

            y = Ui.Fit(lblStatus, margin + Ui.S(2), statusCard.Bottom + Ui.S(8), width - Ui.S(4));

            // Site notice.
            if (hasNotice)
            {
                int left = pad + noticeIcon.Width + Ui.S(12);
                noticeIcon.Location = new Point(pad, Ui.S(14));
                int ny = Ui.Fit(lblNoticeTitle, left, Ui.S(12), width - left - pad);
                ny = Ui.Fit(lblNotice, left, ny + Ui.S(2), width - left - pad);
                noticeCard.SetBounds(margin, y + Ui.S(8), width, ny + Ui.S(12));
                y = noticeCard.Bottom;
            }

            // Links on one line when they fit, otherwise one per line.
            y += Ui.S(12);
            int x = margin + Ui.S(2);
            PlaceLink(iconSchedules, lnkSchedules, x, y);
            x = lnkSchedules.Right + Ui.S(24);
            if (x + iconFacebook.Width + Ui.S(6) + lnkFacebook.Width > margin + width)
            {
                x = margin + Ui.S(2);
                y = lnkSchedules.Bottom + Ui.S(4);
            }
            PlaceLink(iconFacebook, lnkFacebook, x, y);

            ClientSize = new Size(Ui.S(Width96), lnkFacebook.Bottom + margin);
            ResumeLayout(false);
        }

        private static void PlaceLink(Label icon, LinkLabel link, int x, int y)
        {
            icon.Location = new Point(x, y + (link.Height - icon.Height) / 2);
            link.Location = new Point(icon.Right + Ui.S(6), y);
        }

        // ---- window behaviour --------------------------------------------------

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                Close();    // the app keeps running in the tray; the window is rebuilt when opened again
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Today's 48 half-hour slots: red = no power, with a marker at the current time.</summary>
    internal sealed class DayStrip : Control
    {
        private Color Off = Color.FromArgb(0xC4, 0x2B, 0x1C);
        private Color On = Color.FromArgb(0xE3, 0xE3, 0xE3);
        private Color Unknown = Color.FromArgb(0xEC, 0xEC, 0xEC);
        private static readonly Color Needle = Color.FromArgb(0xFF, 0xE6, 0x00);
        private Color TickColour = SystemColors.GrayText;

        private bool[] slots;
        private double now = -1;

        /// <summary>Drawn over the empty strip when the day has no grid ("Графіка на завтра ще немає").</summary>
        public string Message
        {
            get { return message; }
            set
            {
                message = value;
                Invalidate();
            }
        }

        private string message;

        private readonly ToolTip tip = new ToolTip();
        private string offText = "", onText = "", emergencyText = "", repairText = "";
        private byte[] extra;           // lower half: 1 = emergency, 2 = possible planned works
        private Color Emergency = Color.FromArgb(0xF0, 0xA3, 0x0A);
        private int tipSlot = -1;

        public DayStrip()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            SetStyle(ControlStyles.Selectable, false);
            AccessibleRole = AccessibleRole.Graphic;
        }

        /// <summary>Words for the hover tooltip ("12:00–12:30 · без світла").</summary>
        public void SetLegend(string off, string on, string emergency, string repair)
        {
            offText = off;
            onText = on;
            emergencyText = emergency;
            repairText = repair;
        }

        /// <summary>Emergencies and possible planned works of the day, drawn in the lower half of the blocks.</summary>
        public void SetExtra(byte[] cells)
        {
            extra = cells;
            Invalidate();
        }

        /// <summary>Hovering a block names its half-hour and whether there is power then.</summary>
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            float hourGap = Ui.S(3), hourWidth = (ClientSize.Width - 23 * hourGap) / 24;
            int hour = (int)(e.X / (hourWidth + hourGap));
            float inHour = e.X - hour * (hourWidth + hourGap);
            int slot = hour < 0 || hour > 23 || inHour > hourWidth || (slots == null && extra == null) ? -1 : 2 * hour + (inHour < hourWidth / 2 ? 0 : 1);
            if (slot == tipSlot) return;
            tipSlot = slot;
            if (slot < 0)
            {
                tip.Hide(this);
                return;
            }
            var text = string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0:00}:{1:00}–{2:00}:{3:00} · {4}",
                slot / 2, slot % 2 * 30, (slot + 1) / 2, (slot + 1) % 2 * 30, slots == null ? "--" : (slots[slot] ? offText : onText));
            if (extra != null && extra[slot] != 0) text += " · " + (extra[slot] == 1 ? emergencyText : repairText);
            tip.Show(text, this, e.X + Ui.S(12), -Ui.S(28), 4000);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            tipSlot = -1;
            tip.Hide(this);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tip.Dispose();
            base.Dispose(disposing);
        }

        public void SetTheme(Theme t)
        {
            Off = t.StripOff;
            On = t.StripOn;
            Unknown = t.StripUnknown;
            Emergency = t.StripEmergency;
            TickColour = t.Sub;
            ForeColor = t.Sub;
            Invalidate();
        }

        public void SetData(bool[] offSlots, double nowFraction)
        {
            slots = offSlots;
            now = nowFraction;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            float barTop = Ui.S(3);
            float barHeight = Ui.S(20);
            float width = ClientSize.Width;

            // 24 hour blocks with a gap between hours; the two half-hours of an hour sit together.
            float hourGap = Ui.S(3);
            float halfGap = Math.Max(1, Ui.S(1));
            float hourWidth = (width - 23 * hourGap) / 24;
            float halfWidth = (hourWidth - halfGap) / 2;

            if (slots == null && extra == null && !string.IsNullOrEmpty(message))
            {
                // No grid for this day: one plain bar carrying the message instead of 48 empty blocks.
                using (var brush = new SolidBrush(Unknown)) g.FillRectangle(brush, 0, barTop, width, barHeight);
                TextRenderer.DrawText(g, message, Font, new Rectangle(0, (int)barTop, (int)width, (int)barHeight), ForeColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            for (int h = 0; h < 24 && !(slots == null && extra == null && !string.IsNullOrEmpty(message)); h++)
            {
                float x = HourLeft(h, hourWidth, hourGap);
                for (int k = 0; k < 2; k++)
                {
                    int i = 2 * h + k;
                    var colour = slots == null ? Unknown : (slots[i] ? Off : On);
                    var cell = new RectangleF(x + k * (halfWidth + halfGap), barTop, halfWidth, barHeight);
                    using (var path = Ui.Round(cell, Ui.S(2)))
                    using (var brush = new SolidBrush(colour))
                    {
                        g.FillPath(brush, path);
                        if (extra != null && extra[i] != 0) PaintLowerHalf(g, path, cell, extra[i] == 2);
                    }
                }
            }
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;

            if (now >= 0 && now <= 1)
            {
                double hours = now * 24;
                int h = Math.Min(23, (int)Math.Floor(hours));
                float x = HourLeft(h, hourWidth, hourGap) + (float)(hours - h) * hourWidth;
                // Yellow with a 1 px black outline, on whole pixels and kept inside the strip at both ends of the day.
                int needleWidth = Ui.S(2) + 2, needleHeight = (int)(barTop + barHeight) + Ui.S(3) + 1;
                int left = Math.Max(0, Math.Min((int)width - needleWidth, (int)Math.Round(x - needleWidth / 2F)));
                g.FillRectangle(Brushes.Black, left, 0, needleWidth, needleHeight);
                using (var brush = new SolidBrush(Needle)) g.FillRectangle(brush, left + 1, 1, needleWidth - 2, needleHeight - 2);
            }

            // Tick and label every 2 hours, centred on the gap between hour blocks.
            float tickTop = barTop + barHeight + Ui.S(2);
            int textTop = (int)(tickTop + Ui.S(5));
            using (var tick = new Pen(TickColour, 1))
            {
                for (int t = 0; t <= 24; t += 2)
                {
                    float x = t == 0 ? 0 : (t == 24 ? width - 1 : HourLeft(t, hourWidth, hourGap) - hourGap / 2);
                    g.DrawLine(tick, x, tickTop, x, tickTop + Ui.S(4));

                    var text = t.ToString("00", System.Globalization.CultureInfo.InvariantCulture);
                    var size = TextRenderer.MeasureText(g, text, Font, Size.Empty, TextFormatFlags.NoPadding);
                    int left = t == 0 ? 0 : (t == 24 ? (int)width - size.Width : (int)(x - size.Width / 2F));
                    TextRenderer.DrawText(g, text, Font, new Point(left, textTop), ForeColor, TextFormatFlags.NoPadding);
                }
            }
        }

        /// <summary>
        /// The lower half of a block in amber with dark diagonal stripes (so the state is not told by colour alone);
        /// possible planned works use wider gaps. The stripes are anchored to the strip, so neighbours join up.
        /// </summary>
        private void PaintLowerHalf(Graphics g, System.Drawing.Drawing2D.GraphicsPath block, RectangleF cell, bool repair)
        {
            var half = new RectangleF(cell.X, cell.Y + cell.Height / 2, cell.Width, cell.Height / 2);
            var oldClip = g.Clip;
            g.SetClip(block, System.Drawing.Drawing2D.CombineMode.Intersect);
            g.SetClip(half, System.Drawing.Drawing2D.CombineMode.Intersect);
            using (var brush = new SolidBrush(Emergency)) g.FillRectangle(brush, half);
            float step = Ui.S(repair ? 8 : 6), width = Ui.S(2);
            using (var pen = new Pen(Color.FromArgb(140, 0x1A, 0x12, 0x08), width))
            {
                for (float s = (float)Math.Floor((half.Left - half.Height) / step) * step; s < half.Right; s += step)
                {
                    g.DrawLine(pen, s, half.Bottom, s + half.Height, half.Top);
                }
            }
            g.Clip = oldClip;
            oldClip.Dispose();
        }

        private static float HourLeft(int hour, float hourWidth, float hourGap)
        {
            return hour * (hourWidth + hourGap);
        }
    }
}
