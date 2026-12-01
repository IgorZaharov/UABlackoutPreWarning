// UABlackoutPreWarning - warns before scheduled power outages (ZTOE schedule).
// Copyright (C) 2026 Igor Zakharov
// Licensed under the GNU General Public License v3.0 or later. See LICENSE.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using UABlackoutPreWarning.Core;

namespace UABlackoutPreWarning
{
    /// <summary>What the window's status area shows.</summary>
    internal sealed class StatusView
    {
        public string QueueBadge;
        public bool QueueMissing;
        public string Caption;          // "Next blackout" / "Power is off now"
        public string Range;            // "14:00–16:00", "tomorrow 09:00–12:00" or "--:--"
        public string Countdown;        // "in 2 h 15 min" / "until 16:00" / a note
        public bool CountdownIsNote;    // the countdown is a note ("no schedule for tomorrow yet"), not a warning
        public DateTime Today;
        public bool[] TodaySlots;       // null when the site has no grid for today
        public bool[] TomorrowSlots;    // null until the site publishes tomorrow's grid (in the evening)
        public bool PowerOff;           // an outage is in progress
        public double Progress = -1;    // 0..1 for the line under the time; negative hides it
        public bool ProgressIsOutage;
        public double NowFraction;      // 0..1 position of "now" on the strip
        public string StatusLine;
        public bool StatusIsError;
        public string Notice;

        /// <summary>Address tabs (id, label) when two or more addresses are saved; otherwise empty.</summary>
        public List<KeyValuePair<string, string>> Tabs = new List<KeyValuePair<string, string>>();
        public string SelectedId;
        public string AddressLine;      // "м. Житомир, вул. Київська, 77", or empty
        public string EmergencyLine;    // "Аварійне відключення 09:00–17:00", or null
        public byte[] TodayExtra;       // lower half of the strip: 1 = emergency, 2 = possible planned works
        public byte[] TomorrowExtra;
        public bool NoAddress;          // nothing saved yet
    }

    /// <summary>The application: tray icon, timers, downloads and warnings.</summary>
    internal sealed class TrayContext : ApplicationContext
    {
        private static readonly int[] RetryMinutes = { 1, 2, 5 };
        private const int StaleAfterFailures = 3;

        private Strings S;
        private Theme theme = Theme.LightTheme;
        private readonly RegistrySettingsStore store = new RegistrySettingsStore();
        private readonly WarningPlanner planner = new WarningPlanner();
        private readonly NotifyIcon tray;
        private readonly ContextMenuStrip menu;
        private readonly System.Windows.Forms.Timer warnTimer = new System.Windows.Forms.Timer();
        private readonly System.Windows.Forms.Timer refreshTimer = new System.Windows.Forms.Timer();
        private readonly System.Windows.Forms.Timer retryTimer = new System.Windows.Forms.Timer();
        private readonly System.Windows.Forms.Timer trimTimer = new System.Windows.Forms.Timer();
        private readonly Control invoker = new Control();
        private readonly StateIcons icons = new StateIcons();
        private bool iconOff, iconShown;
        private readonly TaskScheduler uiScheduler;
        private readonly RegisteredWaitHandle showWait;

        private AppSettings settings;
        private MainForm form;
        private AboutForm about;
        private SettingsForm settingsForm;
        private ParsedPage page;
        private DateTime? lastCheck;
        private DateTime? nextCheck;
        private string error;
        private bool fetching;
        private int failures;
        private bool staleNotified;
        private bool disposed;
        private List<DonationEntry> donations;      // null until donations.json has been read
        private readonly EmergencyStore emergencies;
        private string viewId;                      // the address shown in the main window (session only)
        private bool checking, checkAgain;          // a PowerOn / ztoe check of the addresses is running

        public TrayContext(EventWaitHandle showEvent)
        {
            // A hidden control gives us a UI-thread synchronisation context before Application.Run.
            invoker.CreateControl();
            GC.KeepAlive(invoker.Handle);
            if (!(SynchronizationContext.Current is WindowsFormsSynchronizationContext))
            {
                SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            }
            uiScheduler = TaskScheduler.FromCurrentSynchronizationContext();

            bool firstRun;
            settings = store.Load(out firstRun);
            S = Strings.ForLanguage(settings.Language);
            planner.Load(settings.NotifiedSeries);
            theme = Theme.For(settings.DarkTheme);
            emergencies = new EmergencyStore(store);
            emergencies.Keep(settings.Addresses.Items);
            if (!firstRun) TrySave();       // writes the address list migrated from the queue of an older version

            menu = new ContextMenuStrip();
            BuildMenu();

            tray = new NotifyIcon();
            tray.Icon = icons.Small(false);
            tray.Text = S.AppName;
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowWindow(); };
            tray.BalloonTipClicked += delegate { ShowWindow(); };
            tray.Visible = true;

            warnTimer.Interval = 30 * 1000;
            warnTimer.Tick += delegate { Evaluate(); };
            warnTimer.Start();

            trimTimer.Interval = 5000;
            trimTimer.Tick += delegate { trimTimer.Stop(); TrimIfIdle(); };

            refreshTimer.Tick += delegate { RefreshNow(); };
            retryTimer.Tick += delegate { retryTimer.Stop(); RefreshNow(); };
            RestartRefreshTimer();

            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.TimeChanged += OnTimeChanged;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

            showWait = ThreadPool.RegisterWaitForSingleObject(showEvent, delegate
            {
                RunOnUi(ShowWindow);
            }, null, Timeout.Infinite, false);

            TryApplyAutostart(settings.StartWithWindows);

            if (firstRun)
            {
                TrySave();
                ShowWindow();
                ShowSettings();
                RunOnUi(delegate { if (IsOpen(settingsForm)) settingsForm.AddAddress(); });
            }

            RefreshNow();
            Evaluate();
            LoadDonations();
        }

        /// <summary>Tray menu items in the current language and theme.</summary>
        private void BuildMenu()
        {
            var old = new ToolStripItem[menu.Items.Count];
            menu.Items.CopyTo(old, 0);
            menu.Items.Clear();
            foreach (var item in old) item.Dispose();
            var open = new ToolStripMenuItem(S.MenuOpen, null, delegate { ShowWindow(); });
            menu.Items.Add(open);
            menu.Items.Add(new ToolStripMenuItem(S.MenuCheckNow, null, delegate { RefreshNow(); }));
            menu.Items.Add(new ToolStripMenuItem(S.MenuAbout, null, delegate { ShowAbout(); }));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem(S.MenuClose, null, delegate { ExitApplication(); }));
            theme.ApplyMenu(menu);
            open.Font = Ui.BodyStrong;
        }

        // ---- donations ---------------------------------------------------------

        /// <summary>Reads donations.json from GitHub (and the sites' favicons) in the background, once per start.</summary>
        private void LoadDonations()
        {
            if (!LoadDonationsAtStart) return;
            int iconSize = Ui.S(16);
            Task.Factory.StartNew(delegate { return DonationFetcher.Load(iconSize); },
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                .ContinueWith(delegate(Task<List<DonationEntry>> t)
                {
                    if (!t.IsFaulted) UseDonations(t.Result);      // offline or no file: About shows no Donations section
                }, CancellationToken.None, TaskContinuationOptions.None, uiScheduler);
        }

        /// <summary>Keeps the donation links for the About window (also used by the screenshot tool).</summary>
        internal void UseDonations(List<DonationEntry> list)
        {
            if (disposed)
            {
                DisposeIcons(list);
                return;
            }
            var previous = donations;
            donations = list;
            if (about != null && !about.IsDisposed) about.ShowDonations(donations);   // stops showing the old icons
            DisposeIcons(previous);
            RequestTrim();
        }

        /// <summary>The screenshot tool turns this off and supplies the working copy's donations.json instead.</summary>
        internal static bool LoadDonationsAtStart = true;

        private static void DisposeIcons(List<DonationEntry> list)
        {
            if (list == null) return;
            foreach (var d in list) if (d.Icon != null) d.Icon.Dispose();
        }

        // ---- window ------------------------------------------------------------

        public void ShowWindow()
        {
            if (disposed) return;
            if (form == null || form.IsDisposed)
            {
                form = new MainForm(S, this, theme);
                form.FormClosed += delegate { RequestTrim(); };
                RestoreWindowPosition(form);
                var closing = form;
                closing.FormClosing += delegate
                {
                    var bounds = closing.WindowState == FormWindowState.Normal ? closing.Bounds : closing.RestoreBounds;
                    store.SaveWindowPosition(bounds.Location);
                };
            }
            form.SetPowerIcon(icons.Large(iconOff));
            form.ShowStatus(BuildStatus(KyivClock.Now));
            if (!form.Visible) form.Show();
            if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
            form.Activate();
        }

        /// <summary>
        /// Opens the main window where it was last closed, if that place is still on a screen
        /// (a monitor may have been disconnected); otherwise it opens centred.
        /// </summary>
        private void RestoreWindowPosition(Form f)
        {
            var saved = store.LoadWindowPosition();
            if (!saved.HasValue) return;
            // The title bar must be reachable: its top-left 120 x 30 px has to be inside a screen's working area.
            var grip = new Rectangle(saved.Value.X + 20, saved.Value.Y, 120, 30);
            foreach (var screen in Screen.AllScreens)
            {
                if (screen.WorkingArea.Contains(grip))
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = saved.Value;
                    return;
                }
            }
        }

        /// <summary>
        /// Shows the settings window (one at a time). An already open window keeps its unsaved edits;
        /// a new one is filled from the saved settings and placed over the main window.
        /// </summary>
        public void ShowSettings()
        {
            if (disposed) return;
            if (settingsForm == null || settingsForm.IsDisposed)
            {
                settingsForm = new SettingsForm(S, this, theme);
                settingsForm.FormClosed += delegate { RequestTrim(); };
                settingsForm.LoadSettings(settings);
            }
            if (!settingsForm.Visible)
            {
                var anchor = form != null && !form.IsDisposed && form.Visible ? form : null;
                settingsForm.Owner = anchor;            // stays above the main window
                settingsForm.PlaceOver(anchor);
                settingsForm.Show();
            }
            if (settingsForm.WindowState == FormWindowState.Minimized) settingsForm.WindowState = FormWindowState.Normal;
            settingsForm.Activate();
        }

        /// <summary>Shows the About window (one at a time).</summary>
        public void ShowAbout()
        {
            if (disposed) return;
            if (about == null || about.IsDisposed)
            {
                about = new AboutForm(S, theme, donations);
                about.FormClosed += delegate { RequestTrim(); };
            }
            if (!about.Visible) about.Show();
            about.Activate();
        }

        /// <summary>Day/Night switch: applies at once and saves only this setting.</summary>
        public void SetDarkTheme(bool dark)
        {
            if (settings.DarkTheme == dark) return;
            settings.DarkTheme = dark;
            TrySave();
            ApplyThemeEverywhere();
        }

        /// <summary>Windows colour settings changed (e.g. High Contrast turned on or off): recolour everything.</summary>
        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category == UserPreferenceCategory.Color || e.Category == UserPreferenceCategory.Accessibility ||
                e.Category == UserPreferenceCategory.General || e.Category == UserPreferenceCategory.Desktop)
            {
                RunOnUi(delegate
                {
                    // Wallpaper, transparency or contrast may have changed: rebuild the backdrop and recolour.
                    Backdrop.Reset();
                    ApplyThemeEverywhere();
                });
            }
        }

        private void ApplyThemeEverywhere()
        {
            if (disposed) return;
            theme = Theme.For(settings.DarkTheme);
            theme.ApplyMenu(menu);
            if (form != null && !form.IsDisposed) form.ApplyTheme(theme);
            if (settingsForm != null && !settingsForm.IsDisposed) settingsForm.ApplyTheme(theme);
            if (about != null && !about.IsDisposed) about.ApplyTheme(theme);
        }

        /// <summary>Called by the settings window's Save button.</summary>
        public void ApplySettings(AppSettings updated)
        {
            if (updated.Addresses == null) updated.Addresses = settings.Addresses.Clone();
            updated.Normalize();
            bool urlChanged = !string.Equals(updated.ScheduleUrl, settings.ScheduleUrl, StringComparison.Ordinal);
            bool refreshChanged = updated.RefreshMinutes != settings.RefreshMinutes;
            bool autostartChanged = updated.StartWithWindows != settings.StartWithWindows;
            bool languageChanged = updated.Language != settings.Language;

            updated.KnownQueues = settings.KnownQueues;
            updated.DarkTheme = settings.DarkTheme;     // the Day/Night switch saves itself
            updated.NotifiedSeries = planner.Serialize();
            bool addressesChanged = MergeChecks(updated.Addresses);
            updated.Normalize();
            settings = updated;
            emergencies.Keep(settings.Addresses.Items);
            emergencies.Save(KyivClock.Now);
            TrySave();
            if (addressesChanged) CheckAddresses();

            if (autostartChanged) TryApplyAutostart(settings.StartWithWindows);

            if (urlChanged)
            {
                page = null;
                error = null;
                RefreshNow();
            }
            else if (refreshChanged)
            {
                RestartRefreshTimer();
            }
            Evaluate();
            if (languageChanged) RunOnUi(ChangeLanguage);   // after the Save click handler has returned
        }

        /// <summary>
        /// Switches the UI language: the tray menu is rebuilt and the open windows are closed and opened again
        /// in the new language at the same place (the settings are saved, so nothing is lost).
        /// </summary>
        private void ChangeLanguage()
        {
            if (disposed) return;
            S = Strings.ForLanguage(settings.Language);
            BuildMenu();

            bool mainOpen = IsOpen(form), settingsOpen = IsOpen(settingsForm), aboutOpen = IsOpen(about);
            var settingsAt = settingsOpen ? settingsForm.Location : Point.Empty;
            var aboutAt = aboutOpen ? about.Location : Point.Empty;
            if (settingsForm != null && !settingsForm.IsDisposed) settingsForm.Close();
            if (about != null && !about.IsDisposed) about.Close();
            if (form != null && !form.IsDisposed) form.Close();

            // Reopen in this order so Preferences, where Save was pressed, ends up in front with focus on Save.
            if (mainOpen) ShowWindow();
            if (aboutOpen)
            {
                ShowAbout();
                about.Location = aboutAt;
            }
            if (settingsOpen)
            {
                ShowSettings();
                settingsForm.Location = settingsAt;
                settingsForm.ShowSaved();
                settingsForm.FocusSave();
            }
            UpdateViews(KyivClock.Now, null);
        }

        public void RefreshNow()
        {
            if (disposed || fetching) return;
            fetching = true;
            retryTimer.Stop();
            var url = settings.ScheduleUrl;
            UpdateViews(KyivClock.Now, null);

            Task.Factory.StartNew(delegate { return ScheduleFetcher.Fetch(url); },
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                .ContinueWith(delegate(Task<ParsedPage> t) { OnFetched(t, url); },
                    CancellationToken.None, TaskContinuationOptions.None, uiScheduler);
        }

        public void ExitApplication()
        {
            ExitThread();
        }

        // ---- downloads ---------------------------------------------------------

        private void OnFetched(Task<ParsedPage> task, string url)
        {
            fetching = false;
            if (disposed) return;
            if (!string.Equals(url, settings.ScheduleUrl, StringComparison.Ordinal))
            {
                RefreshNow(); // the address changed while downloading
                return;
            }

            var now = KyivClock.Now;
            lastCheck = now;

            if (task.IsFaulted)
            {
                var ex = task.Exception.GetBaseException();
                failures++;
                error = ex is ScheduleFormatException
                    ? string.Format(S.FormatFailed, ScheduleFetcher.Describe(ex))
                    : ScheduleFetcher.Describe(ex);

                int delay = Math.Min(RetryMinutes[Math.Min(failures, RetryMinutes.Length) - 1], settings.RefreshMinutes);
                retryTimer.Interval = delay * 60 * 1000;
                retryTimer.Start();
                nextCheck = now.AddMinutes(delay);

                if (failures >= StaleAfterFailures && !staleNotified)
                {
                    staleNotified = true;
                    var last = page != null && page.UpdatedAt.HasValue
                        ? Strings.Time(page.UpdatedAt.Value) + " " + Strings.Date(page.UpdatedAt.Value)
                        : "-";
                    Notify(S.StaleTitle, string.Format(S.StaleText, last), ToolTipIcon.Info, false);
                }
            }
            else
            {
                page = task.Result;
                error = null;
                failures = 0;
                staleNotified = false;
                RememberQueues(page.QueueLabels());
                RestartRefreshTimer();
            }

            Evaluate();
            CheckAddresses();       // emergencies on PowerOn, with every schedule check (also after a failed one)
            RequestTrim();
        }

        // ---- addresses: PowerOn emergencies and the ztoe queue re-check ------------------

        /// <summary>A copy of the saved addresses (for Preferences).</summary>
        public AddressBook Addresses
        {
            get { return settings.Addresses.Clone(); }
        }

        /// <summary>The main window's address tabs.</summary>
        public void SelectAddress(string id)
        {
            viewId = id;
            UpdateViews(KyivClock.Now, null);
        }

        /// <summary>
        /// For addresses Preferences did not pick again, keeps what a background check found meanwhile (PowerOn ids,
        /// the queue on ztoe). Returns true when the set of places changed (a check should run now).
        /// </summary>
        private bool MergeChecks(AddressBook updated)
        {
            bool changed = updated.Count != settings.Addresses.Count;
            foreach (var a in updated.Items)
            {
                var live = settings.Addresses.Find(a.Id);
                if (live == null || live.Key != a.Key)
                {
                    changed = true;
                    continue;
                }
                if (a.Edited) continue;
                a.Queue = live.Queue;
                a.StatusText = live.StatusText;
                a.Consumers.Clear();
                a.Consumers.AddRange(live.Consumers);
                a.PowerOnCityIds.Clear();
                a.PowerOnCityIds.AddRange(live.PowerOnCityIds);
                a.PowerOnStreetIds.Clear();
                a.PowerOnStreetIds.AddRange(live.PowerOnStreetIds);
                a.PowerOnResolvedUtc = live.PowerOnResolvedUtc;
                a.CheckedUtc = live.CheckedUtc;
            }
            foreach (var a in updated.Items) a.Edited = false;
            return changed;
        }

        /// <summary>Asks PowerOn (and every 6 hours ztoe) about the saved addresses in the background.</summary>
        private void CheckAddresses()
        {
            if (disposed) return;
            if (checking)
            {
                checkAgain = true;
                return;
            }
            var copies = new List<SavedAddress>();
            foreach (var a in settings.Addresses.Items)
            {
                if (a.HasAddress) copies.Add(a.Clone());
            }
            if (copies.Count == 0) return;
            checking = true;
            var today = KyivClock.Now.Date;
            Task.Factory.StartNew(delegate { return AddressChecker.Run(copies, today); },
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                .ContinueWith(delegate(Task<List<PowerOnResult>> t)
                {
                    checking = false;
                    if (!t.IsFaulted) OnAddressesChecked(t.Result);
                    if (checkAgain)
                    {
                        checkAgain = false;
                        CheckAddresses();
                    }
                }, CancellationToken.None, TaskContinuationOptions.None, uiScheduler);
        }

        private void OnAddressesChecked(List<PowerOnResult> results)
        {
            if (disposed) return;
            var now = KyivClock.Now;
            bool settingsChanged = false;
            foreach (var r in results)
            {
                var a = settings.Addresses.Find(r.AddressId);
                if (a == null || a.Key != r.AddressKey) continue;      // removed or changed meanwhile

                if (r.Resolved)
                {
                    a.PowerOnCityIds.Clear();
                    a.PowerOnCityIds.AddRange(r.CityIds);
                    a.PowerOnStreetIds.Clear();
                    a.PowerOnStreetIds.AddRange(r.StreetIds);
                    a.PowerOnResolvedUtc = DateTime.UtcNow;
                    settingsChanged = true;
                }
                // The user picked the address again while the check ran: keep the new choice.
                if (r.Checked && a.CheckedUtc == r.CheckedBefore)
                {
                    a.CheckedUtc = DateTime.UtcNow;
                    if (r.Variant != null)
                    {
                        a.Queue = r.Variant.Queue.Length > 0 ? r.Variant.Queue : null;
                        a.StatusText = r.Variant.Queue.Length > 0 ? null : r.Variant.StatusText;
                    }
                    settingsChanged = true;
                }

                var state = emergencies.For(a.Key);
                state.Unresolved = r.Unresolved;
                state.Error = r.Unresolved ? null : r.Error;
                if (r.Records != null) state.CheckedAt = now;
                if (r.Repairs != null) state.Repairs = r.Repairs;
                List<EmergencyEvent> events;
                state.Ledger = EmergencyLedger.Reconcile(state.Ledger, r.Records, now, out events);
                foreach (var ev in events) Deliver(a, ev, now);
            }
            emergencies.Save(now);
            if (settingsChanged)
            {
                settings.Normalize();
                TrySave();
            }
            Evaluate();
            RequestTrim();
        }

        /// <summary>One emergency event of one address: shown once, if its switch is on and it is news.</summary>
        private void Deliver(SavedAddress a, EmergencyEvent ev, DateTime now)
        {
            var key = ev.Key(a.Key);
            if (emergencies.WasNotified(key)) return;
            emergencies.MarkNotified(key, now);
            if (!a.Emergency) return;
            var planned = a.Queue != null && page != null ? SeriesBuilder.Build(page.Days, a.Queue) : new List<BlackoutSeries>();
            var delivery = EmergencyLedger.Delivery(ev, now, planned, a.Planned && a.Queue != null);
            if (delivery == EmergencyDelivery.Drop) return;
            string text;
            var title = S.EmergencyToast(ev, delivery == EmergencyDelivery.Prolong, now, out text);
            var where = settings.Addresses.Count >= 2 ? a.DisplayLabel(S) : a.AddressLine(S);
            if (!string.IsNullOrEmpty(where)) text += "\n" + where;
            Notify(title, text, ToolTipIcon.Warning, ev.Kind == EmergencyEventKind.Start && delivery == EmergencyDelivery.Send);
        }

        /// <summary>The emergencies of an address as the screen shows them.</summary>
        private List<EmergencyOutage> OutagesOf(SavedAddress a, DateTime now)
        {
            if (a == null || !a.HasAddress) return new List<EmergencyOutage>();
            return EmergencyLedger.Outages(emergencies.For(a.Key).Ledger, now);
        }

        /// <summary>"Київська 77 · Соборна 3 +1" for a warning that covers several addresses.</summary>
        private string Labels(List<SavedAddress> members)
        {
            if (members.Count == 0) return "";
            var text = members[0].DisplayLabel(S);
            if (members.Count >= 2) text += " · " + members[1].DisplayLabel(S);
            if (members.Count >= 3) text += " +" + (members.Count - 2).ToString(CultureInfo.InvariantCulture);
            return text;
        }

        private void RestartRefreshTimer()
        {
            refreshTimer.Stop();
            refreshTimer.Interval = settings.RefreshMinutes * 60 * 1000;
            refreshTimer.Start();
            nextCheck = KyivClock.Now.AddMinutes(settings.RefreshMinutes);
        }

        private void RememberQueues(List<string> labels)
        {
            if (labels.Count == 0) return;
            var joined = string.Join(";", labels.ToArray());
            if (joined == settings.KnownQueues) return;
            settings.KnownQueues = joined;
            TrySave();
            if (settingsForm != null && !settingsForm.IsDisposed)
            {
                settingsForm.UpdateQueueList(settings.KnownQueueList(), settings.Queue);
            }
        }

        // ---- warnings ----------------------------------------------------------

        private void Evaluate()
        {
            if (disposed) return;
            var now = KyivClock.Now;
            var series = CurrentSeries();

            planner.Prune(now);
            bool warned = false;
            if (page != null)
            {
                // One warning per queue and outage, naming every address on that queue that wants it.
                foreach (var queue in settings.Addresses.Queues())
                {
                    var members = new List<SavedAddress>();
                    foreach (var a in settings.Addresses.Items)
                    {
                        if (a.Queue == queue && a.Planned) members.Add(a);
                    }
                    if (members.Count == 0) continue;
                    var due = planner.Due(SeriesBuilder.Build(page.Days, queue), now, settings.LeadMinutes, "q" + queue);
                    if (due.Count == 0) continue;
                    string text;
                    var title = S.Toast(due[0], queue, out text);
                    if (settings.Addresses.Count >= 2) text = Labels(members) + "\n" + text;
                    Notify(title, text, ToolTipIcon.Warning, true);
                    warned = true;
                }
            }
            if (warned)
            {
                settings.NotifiedSeries = planner.Serialize();
                TrySave();
            }

            UpdateViews(now, series);
        }

        /// <summary>
        /// Windows toast (kept in the Notifications panel; a blackout warning stays on screen until dismissed).
        /// The tray balloon is shown only if the toast cannot be shown.
        /// </summary>
        private void Notify(string title, string text, ToolTipIcon icon, bool sticky)
        {
            if (!Toasts.Show(title, text, sticky)) tray.ShowBalloonTip(15000, title, text, icon);
            RequestTrim();
        }

        // ---- memory ------------------------------------------------------------

        /// <summary>Returns memory to Windows a few seconds after a download, a notification or a closed window.</summary>
        private void RequestTrim()
        {
            if (disposed) return;
            trimTimer.Stop();
            trimTimer.Start();
        }

        /// <summary>Only while nothing is on screen; closing the last window asks again.</summary>
        private void TrimIfIdle()
        {
            if (disposed || IsOpen(form) || IsOpen(settingsForm) || IsOpen(about)) return;
            AddressDirectory.Forget();      // the street lists are read from the cache file again when needed
            MemoryTrim.Run();
        }

        private static bool IsOpen(Form f)
        {
            return f != null && !f.IsDisposed && f.Visible;
        }

        /// <summary>
        /// Settings window's "Test notification": the warning for the nearest blackout in the saved queue.
        /// Nothing is remembered, so real warnings (NotifiedSeries) are not affected.
        /// </summary>
        public void SendTestNotification()
        {
            if (disposed) return;
            var now = KyivClock.Now;
            var series = CurrentSeries();
            var current = SeriesBuilder.Current(series, now);
            var next = SeriesBuilder.Next(series, now);
            var main = settings.Addresses.Main;
            var queue = main == null ? S.NoAddress : (main.Queue ?? S.NoQueueBadge);

            string title, text;
            if (page == null)
            {
                title = S.TestNoSchedule;
                text = error ?? S.Loading;
            }
            else if (next != null)
            {
                title = string.Format(S.TestNext, S.RangeFrom(next, now), S.Duration(next.Start - now));
                text = string.Format(CultureInfo.InvariantCulture, S.ToastText, Strings.EndTime(next), queue);
            }
            else if (current != null)
            {
                title = string.Format(S.TestNow, Strings.EndTime(current));
                text = string.Format(CultureInfo.InvariantCulture, S.ToastText, Strings.EndTime(current), queue);
            }
            else
            {
                title = S.TestNone;
                text = main == null ? S.NoAddress : (main.Queue != null ? string.Format(S.QueueBadge, main.Queue) : main.StatusText ?? S.NoQueueBadge);
            }
            Notify(title, text, ToolTipIcon.Warning, true);
        }

        /// <summary>The scheduled outages of the main (first) address.</summary>
        private List<BlackoutSeries> CurrentSeries()
        {
            var main = settings.Addresses.Main;
            if (page == null || main == null || main.Queue == null) return new List<BlackoutSeries>();
            return SeriesBuilder.Build(page.Days, main.Queue);
        }

        /// <summary>The emergency in progress at the main address, or null.</summary>
        private EmergencyOutage MainEmergency(DateTime now)
        {
            foreach (var e in OutagesOf(settings.Addresses.Main, now))
            {
                if (e.ActiveAt(now)) return e;
            }
            return null;
        }

        private void UpdateViews(DateTime now, List<BlackoutSeries> series)
        {
            if (series == null) series = CurrentSeries();
            tray.Text = Tooltip(now, series);

            // Tray, taskbar and window icon: lit bulb with power, crossed-out bulb during an outage.
            bool off = SeriesBuilder.Current(series, now) != null || MainEmergency(now) != null;
            if (!iconShown || off != iconOff)
            {
                tray.Icon = icons.Small(off);
                iconOff = off;
                iconShown = true;
            }
            if (form != null && !form.IsDisposed)
            {
                form.SetPowerIcon(icons.Large(off));
                if (form.Visible) form.ShowStatus(BuildStatus(now, series));
            }
        }

        private string Tooltip(DateTime now, List<BlackoutSeries> series)
        {
            string text;
            var current = SeriesBuilder.Current(series, now);
            var next = SeriesBuilder.Next(series, now);
            var emergency = current == null ? MainEmergency(now) : null;
            if (settings.Addresses.Main == null) text = S.NoAddress;
            else if (settings.Addresses.Main.Queue == null && emergency == null) text = settings.Addresses.Main.StatusText ?? S.NoQueueBadge;
            else if (emergency != null) text = S.EmergencyNow;
            else if (page == null && error != null) text = S.TooltipError;
            else if (current != null) text = string.Format(S.TooltipNow, Strings.EndTime(current));
            else if (next != null) text = string.Format(S.TooltipNext, S.RangeFrom(next, now));
            else if (page == null) text = S.AppName;
            else text = S.TooltipNone;
            text = S.AppName + "\n" + text;
            return text.Length > 63 ? text.Substring(0, 63) : text; // NotifyIcon limit
        }

        private StatusView BuildStatus(DateTime now)
        {
            return BuildStatus(now, null);
        }

        /// <summary>What the main window shows for the selected address (the first one by default).</summary>
        private StatusView BuildStatus(DateTime now, List<BlackoutSeries> unused)
        {
            var v = new StatusView();
            var book = settings.Addresses;
            var a = book.Find(viewId) ?? book.Main;
            v.Today = now.Date;
            v.NowFraction = now.TimeOfDay.TotalMinutes / (24 * 60.0);
            if (book.Count >= 2)
            {
                foreach (var item in book.Items) v.Tabs.Add(new KeyValuePair<string, string>(item.Id, item.DisplayLabel(S)));
            }
            v.SelectedId = a != null ? a.Id : null;
            v.AddressLine = a != null ? a.AddressLine(S) : "";

            if (a == null)
            {
                v.NoAddress = true;
                v.QueueBadge = S.NoAddress;
                v.Caption = S.NextBlackout;
                v.Range = NextBlackout.UnknownTime;
                v.Countdown = S.AddAddressPrompt;
                v.CountdownIsNote = true;
                if (page != null) v.Notice = page.NoticeLines.Count > 0 ? string.Join(" · ", page.NoticeLines.ToArray()) : null;
                v.StatusLine = Capital(StatusParts(now, null, null));
                return v;
            }

            var outages = OutagesOf(a, now);
            var state = a.HasAddress ? emergencies.For(a.Key) : null;
            var repairs = state != null ? state.Repairs : null;
            v.QueueBadge = a.Queue != null ? string.Format(S.QueueBadge, a.Queue) : S.NoQueueBadge;
            v.TodayExtra = NextBlackout.ExtraCells(now.Date, outages, repairs);
            v.TomorrowExtra = NextBlackout.ExtraCells(now.Date.AddDays(1), outages, repairs);

            if (page == null)
            {
                v.Caption = S.NextBlackout;
                v.Range = fetching || error == null ? S.Loading : "—";
                v.Countdown = "";
            }
            else
            {
                // A house without a queue: no schedule applies, only emergencies and repair works.
                var queue = a.Queue ?? "";
                v.QueueMissing = a.Queue != null && !page.QueueLabels().Contains(a.Queue);
                var next = NextBlackout.Describe(S, page, queue, now, outages);
                v.Caption = next.Caption;
                v.Range = next.Range;
                v.Countdown = next.Countdown;
                v.CountdownIsNote = next.CountdownIsNote;
                v.PowerOff = next.PowerOff;
                v.Progress = next.Progress;
                v.ProgressIsOutage = next.ProgressIsOutage;
                if (a.Queue == null && !next.PowerOff)
                {
                    v.Countdown = a.StatusText ?? S.NoQueueBadge;
                    v.CountdownIsNote = true;
                }

                var today = page.FindDay(now);
                var tomorrow = page.FindDay(now.AddDays(1));
                if (a.Queue == null)
                {
                    v.TodaySlots = new bool[Slots.PerDay];
                    v.TomorrowSlots = new bool[Slots.PerDay];
                }
                else
                {
                    if (today != null) v.TodaySlots = today.GetRow(a.Queue);
                    if (tomorrow != null) v.TomorrowSlots = tomorrow.GetRow(a.Queue);
                }
                if (page.NoticeLines.Count > 0) v.Notice = string.Join(" · ", page.NoticeLines.ToArray());
            }

            // The emergency (or else the repair works) still ahead or in progress.
            foreach (var e in outages)
            {
                if (e.Finished || (!e.Overdue && e.End <= now)) continue;
                v.EmergencyLine = string.Format(S.EmergencyLine,
                    RangeFrom(e.Start, e.EstimatedEnd.HasValue && !e.Overdue ? (DateTime?)e.EstimatedEnd.Value : null, now));
                break;
            }
            if (v.EmergencyLine == null && repairs != null)
            {
                foreach (var r in repairs)
                {
                    if (r.End <= now) continue;
                    v.EmergencyLine = string.Format(S.RepairLine, RangeFrom(r.Start, r.End, now));
                    break;
                }
            }

            v.StatusIsError = error != null;
            v.StatusLine = Capital(StatusParts(now, a, state));
            if (v.QueueMissing && error == null) v.StatusLine = Capital(string.Format(S.QueueMissing, a.Queue) + " · " + v.StatusLine);
            else if (page != null && a.Queue != null && v.TodaySlots == null && error == null) v.StatusLine = Capital(S.NoGridForToday + " · " + v.StatusLine);
            return v;
        }

        /// <summary>"09:00–17:00", "завтра 08:00–17:00" or "03.12 08:00–17:00".</summary>
        private string RangeFrom(DateTime start, DateTime? end, DateTime now)
        {
            var range = Strings.Range(start, end);
            if (start.Date == now.Date) return range;
            if (start.Date == now.Date.AddDays(1)) return S.Tomorrow + " " + range;
            return start.ToString("dd.MM", CultureInfo.InvariantCulture) + " " + range;
        }

        /// <summary>The line under the card: site update, checks, and the PowerOn state of the address.</summary>
        private string StatusParts(DateTime now, SavedAddress a, AddressState state)
        {
            var parts = new List<string>();
            if (error != null)
            {
                parts.Add(string.Format(S.FetchFailed, error, nextCheck.HasValue ? Strings.Time(nextCheck.Value) : "—"));
            }
            else
            {
                if (page != null && page.UpdatedAt.HasValue)
                {
                    var u = page.UpdatedAt.Value;
                    parts.Add(string.Format(S.SiteUpdated, u.Date == now.Date ? Strings.Time(u) : Strings.Time(u) + " " + Strings.Date(u)));
                }
                if (lastCheck.HasValue) parts.Add(string.Format(S.Checked, Strings.Time(lastCheck.Value)));
                else parts.Add(S.NotChecked);
                if (nextCheck.HasValue) parts.Add(string.Format(S.NextCheck, Strings.Time(nextCheck.Value)));
            }
            if (state != null)
            {
                if (state.Unresolved) parts.Add(S.PowerOnUnresolved);
                else if (state.Error != null) parts.Add(string.Format(S.PowerOnFailed, state.Error));
                else if (state.CheckedAt.HasValue) parts.Add(string.Format(S.PowerOnChecked, Strings.Time(state.CheckedAt.Value)));
            }
            return string.Join(" · ", parts.ToArray());
        }

        private static string Capital(string line)
        {
            return line.Length > 0 ? char.ToUpper(line[0], CultureInfo.CurrentCulture) + line.Substring(1) : line;
        }

        // ---- system events and helpers -----------------------------------------

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume) return;
            RunOnUi(delegate
            {
                RefreshNow();
                Evaluate();
            });
        }

        private void OnTimeChanged(object sender, EventArgs e)
        {
            RunOnUi(Evaluate);
        }

        private void RunOnUi(MethodInvoker action)
        {
            if (disposed || invoker.IsDisposed) return;
            try
            {
                invoker.BeginInvoke(action);
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void TrySave()
        {
            try
            {
                store.Save(settings);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
        }

        private void TryApplyAutostart(bool enabled)
        {
            try
            {
                Autostart.Apply(enabled);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, S.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override void ExitThreadCore()
        {
            TrySave();
            if (settingsForm != null && !settingsForm.IsDisposed) settingsForm.Close();
            if (about != null && !about.IsDisposed) about.Close();
            if (form != null && !form.IsDisposed)
            {
                form.Close();
            }
            tray.Visible = false;
            base.ExitThreadCore();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                disposed = true;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                SystemEvents.TimeChanged -= OnTimeChanged;
                SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
                showWait.Unregister(null);
                warnTimer.Dispose();
                refreshTimer.Dispose();
                retryTimer.Dispose();
                trimTimer.Dispose();
                tray.Visible = false;
                tray.Dispose();
                menu.Dispose();
                if (form != null) form.Dispose();
                icons.Dispose();
                if (about != null) about.Dispose();
                DisposeIcons(donations);
                if (settingsForm != null) settingsForm.Dispose();
                invoker.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
