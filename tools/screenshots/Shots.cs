// UABlackoutPreWarning - warns before scheduled power outages (ZTOE schedule).
// Copyright (C) 2026 Igor Zakharov
// Licensed under the GNU General Public License v3.0 or later. See LICENSE.
//
// Screenshot helper for the README (not part of the application).
// Compiled together with the application sources by tools\screenshots\shots.cmd. It runs the app
// with the UI language given on the command line (default uk-UA), opens the main, settings and
// About windows in the dark and light themes and saves each window as a PNG in the output folder.
// Used by .github/workflows/screenshots.yml on a GitHub-hosted Windows runner.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace UABlackoutPreWarning
{
    internal static class Shots
    {
        private static string outDir;
        private static TrayContext app;

        [STAThread]
        private static int Main(string[] args)
        {
            var culture = new CultureInfo(args.Length > 0 ? args[0] : "uk-UA");
            outDir = Path.GetFullPath(args.Length > 1 ? args[1] : "screenshots");
            Directory.CreateDirectory(outDir);
            var log = new StreamWriter(Path.Combine(outDir, "log.txt"), false, System.Text.Encoding.UTF8);
            log.AutoFlush = true;
            Console.SetOut(log);
            Console.SetError(log);

            Thread.CurrentThread.CurrentCulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;

            SetProcessDPIAware();
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
            {
                Console.Error.WriteLine("Unhandled: {0}", e.Exception);
            };

            TrayContext.LoadDonationsAtStart = !File.Exists("donations.json");   // the local file is used below
            app = new TrayContext(new EventWaitHandle(false, EventResetMode.AutoReset));

            // (seconds to wait before the step, step)
            var steps = new List<KeyValuePair<int, MethodInvoker>>();
            string mode = args.Length > 2 ? args[2] : "";
            if (mode == "memory")
            {
                MemorySteps(steps);
                return Run(steps);
            }
            // donations.json from the working copy, so the section shows before the file is on GitHub.
            if (File.Exists("donations.json"))
            {
                var json = File.ReadAllText("donations.json", System.Text.Encoding.UTF8);
                steps.Add(Step(1, delegate { app.UseDonations(DonationFetcher.FromJson(json, Ui.S(16))); }));
            }
            foreach (var dark in new[] { true, false })
            {
                bool d = dark;
                string suffix = d ? "-dark" : "-light";
                steps.Add(Step(1, delegate { CloseOthers(); app.SetDarkTheme(d); app.ShowWindow(); }));
                steps.Add(Step(d ? 25 : 3, delegate { Save(Find<MainForm>(), "main-window" + suffix); }));   // time for the download
                steps.Add(Step(1, delegate { PickTab(Find<MainForm>(), "tabTomorrow"); }));
                steps.Add(Step(1, delegate { Save(Find<MainForm>(), "main-window-tomorrow" + suffix); }));
                steps.Add(Step(1, delegate { PickTab(Find<MainForm>(), "tabToday"); }));
                steps.Add(Step(1, delegate { app.ShowSettings(); }));
                steps.Add(Step(3, delegate { Save(Find<SettingsForm>(), "settings-window" + suffix); }));
                steps.Add(Step(1, delegate { Find<SettingsForm>().AcceptButton.PerformClick(); }));     // Save
                steps.Add(Step(1, delegate { Save(Find<SettingsForm>(), "settings-saved" + suffix); }));
                steps.Add(Step(1, delegate
                {
                    // The help dialog is modal: open it from a posted call so this step (and the timer) can return.
                    var settings = Find<SettingsForm>();
                    settings.BeginInvoke((MethodInvoker)delegate { ClickLink(settings, "lnkQueueHelp"); });
                }));
                steps.Add(Step(2, delegate { var help = Find<QueueHelpForm>(); Save(help, "queue-help" + suffix); help.Close(); }));
                steps.Add(Step(1, delegate
                {
                    // The address picker is modal too; its lists come from the cache file or the site.
                    var settings = Find<SettingsForm>();
                    settings.BeginInvoke((MethodInvoker)delegate { settings.AddAddress(); });
                }));
                steps.Add(Step(4, delegate { Find<AddressForm>().PickForTest(18730, 199313, "23-А"); }));
                steps.Add(Step(8, delegate { var picker = Find<AddressForm>(); Save(picker, "address-picker" + suffix); picker.Close(); }));
                steps.Add(Step(1, delegate { CloseOthers(); app.ShowAbout(); }));
                steps.Add(Step(3, delegate { Save(Find<AboutForm>(), "about-window" + suffix); }));
            }
            if (mode == "windows")
            {
                // Language switch in Preferences: English, Save, then back to "Same as Windows".
                steps.Add(Step(1, delegate { CloseOthers(); app.ShowSettings(); }));
                steps.Add(Step(1, delegate { SetLanguage(Find<SettingsForm>(), 2); }));
                steps.Add(Step(2, delegate { Save(Find<SettingsForm>(), "language-switched-settings"); }));
                steps.Add(Step(1, delegate { Save(Find<MainForm>(), "language-switched-main"); }));
                steps.Add(Step(1, delegate { SetLanguage(Find<SettingsForm>(), 0); }));
                steps.Add(Step(2, delegate { CloseOthers(); app.ExitApplication(); }));
                return Run(steps);
            }
            // Blackout warning as a toast: on screen, then in the Notifications panel (Win+N).
            steps.Add(Step(1, delegate { CloseOthers(); Find<MainForm>().Hide(); }));
            steps.Add(Step(1, delegate
            {
                app.SendTestNotification();     // toast + balloon, as the "Test notification" button does
                Console.WriteLine("Test notification sent; toast error: {0}", Toasts.LastError ?? "none");
            }));
            steps.Add(Step(4, delegate { SaveScreen("toast-on-screen"); }));
            steps.Add(Step(1, delegate { PressWinN(); }));
            steps.Add(Step(3, delegate { SaveScreen("notification-center"); }));
            steps.Add(Step(1, delegate { app.ExitApplication(); }));
            return Run(steps);
        }

        /// <summary>Memory probe: start, 20 test notifications, windows opened and closed, idle.</summary>
        private static void MemorySteps(List<KeyValuePair<int, MethodInvoker>> steps)
        {
            // Window position is remembered between close and open.
            steps.Add(Step(3, delegate { CloseOthers(); app.ShowWindow(); Find<MainForm>().Location = new Point(130, 70); }));
            steps.Add(Step(1, delegate { Find<MainForm>().Close(); }));
            steps.Add(Step(1, delegate { app.ShowWindow(); Console.WriteLine("POS reopened at {0} (expected 130,70)", Find<MainForm>().Location); }));
            steps.Add(Step(1, delegate { Find<MainForm>().Close(); }));
            steps.Add(Step(20, delegate { LogMemory("started, schedule loaded, no window"); }));
            for (int i = 0; i < 20; i++)
            {
                int n = i;
                steps.Add(Step(1, delegate { app.SendTestNotification(); if (n == 0) LogMemory("after 1st test notification"); }));
            }
            steps.Add(Step(2, delegate { LogMemory("after 20 test notifications"); }));
            for (int i = 0; i < 5; i++)
            {
                steps.Add(Step(1, delegate { app.ShowWindow(); app.ShowSettings(); app.ShowAbout(); }));
                steps.Add(Step(1, delegate { CloseOthers(); Find<MainForm>().Close(); }));
            }
            steps.Add(Step(2, delegate { LogMemory("after opening/closing windows 5 times"); }));
            steps.Add(Step(30, delegate { LogMemory("idle 30 s"); }));
            steps.Add(Step(30, delegate { LogMemory("idle 60 s"); }));
            steps.Add(Step(1, delegate { app.ExitApplication(); }));
        }

        private static void LogMemory(string label)
        {
            using (var p = System.Diagnostics.Process.GetCurrentProcess())
            {
                p.Refresh();
                Console.WriteLine("MEM {0,-45} working set {1,6:F1} MB | private {2,6:F1} MB | managed heap {3,6:F1} MB",
                    label, p.WorkingSet64 / 1048576.0, p.PrivateMemorySize64 / 1048576.0, GC.GetTotalMemory(false) / 1048576.0);
            }
        }

        private static int Run(List<KeyValuePair<int, MethodInvoker>> steps)
        {
            int index = 0;
            var timer = new System.Windows.Forms.Timer();
            timer.Interval = steps[0].Key * 1000;
            timer.Tick += delegate
            {
                timer.Stop();
                try
                {
                    steps[index].Value();
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Step {0} failed: {1}", index, ex);
                }
                index++;
                if (index < steps.Count)
                {
                    timer.Interval = steps[index].Key * 1000;
                    timer.Start();
                }
            };
            timer.Start();

            Application.Run(app);
            return 0;
        }

        private static KeyValuePair<int, MethodInvoker> Step(int seconds, MethodInvoker action)
        {
            return new KeyValuePair<int, MethodInvoker>(seconds, action);
        }

        private static T Find<T>() where T : Form
        {
            foreach (Form f in Application.OpenForms)
            {
                var t = f as T;
                if (t != null && t.Visible) return t;
            }
            throw new InvalidOperationException(typeof(T).Name + " is not open");
        }

        /// <summary>Closes the settings and About windows; the main window stays.</summary>
        private static void CloseOthers()
        {
            var open = new List<Form>();
            foreach (Form f in Application.OpenForms) open.Add(f);
            foreach (var f in open)
            {
                if (f is AddressForm) f.Close();
            }
            foreach (var f in open)
            {
                if (f is SettingsForm || f is AboutForm || f is QueueHelpForm) f.Close();
            }
        }

        /// <summary>Selects one of the main window's day tabs, as a click on it would.</summary>
        private static void PickTab(MainForm form, string field)
        {
            var tab = (RadioButton)form.GetType().GetField(field,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(form);
            tab.Checked = true;
        }

        /// <summary>Picks an entry of the language drop-down and presses Save, as a user would.</summary>
        private static void SetLanguage(SettingsForm form, int index)
        {
            var combo = (ComboBox)form.GetType().GetField("cmbLanguage",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(form);
            combo.SelectedIndex = index;
            form.AcceptButton.PerformClick();
        }

        /// <summary>Raises LinkClicked on a form's LinkLabel field, as a click on it would.</summary>
        private static void ClickLink(Form form, string field)
        {
            var link = (LinkLabel)form.GetType().GetField(field,
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(form);
            typeof(LinkLabel).GetMethod("OnLinkClicked", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(link, new object[] { new LinkLabelLinkClickedEventArgs(link.Links.Count > 0 ? link.Links[0] : null) });
        }

        /// <summary>Saves the window as it appears on screen, title bar included.</summary>
        private static void Save(Form form, string name)
        {
            form.TopMost = true;
            form.BringToFront();
            form.Activate();
            if (form is SettingsForm)
            {
                // The focused address box would show its whole text highlighted; not useful in a picture.
                ClearSelection(form);
                form.ActiveControl = null;
            }
            form.Refresh();
            Application.DoEvents();
            Thread.Sleep(500);
            Application.DoEvents();

            try
            {
                var r = FrameBounds(form);
                using (var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb))
                {
                    try
                    {
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                        }
                    }
                    catch (System.ComponentModel.Win32Exception)
                    {
                        // No visible desktop (a minimised or disconnected remote session): draw the window's client
                        // area instead; the title bar is missing and native parts may look plain.
                        using (var client = new Bitmap(form.ClientSize.Width, form.ClientSize.Height, PixelFormat.Format32bppArgb))
                        {
                            form.DrawToBitmap(client, new Rectangle(Point.Empty, form.ClientSize));
                            client.Save(Path.Combine(outDir, name + ".png"), ImageFormat.Png);
                        }
                        Console.WriteLine("Saved {0} (drawn, no screen)", name);
                        return;
                    }
                    var path = Path.Combine(outDir, name + ".png");
                    bmp.Save(path, ImageFormat.Png);
                    Console.WriteLine("Saved {0} ({1}x{2})", path, r.Width, r.Height);
                }
            }
            finally
            {
                form.TopMost = false;   // a failed capture must not leave the window above the next one
            }
        }

        private static void SaveScreen(string name)
        {
            var r = Screen.PrimaryScreen.Bounds;
            using (var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Location, Point.Empty, r.Size);
                var path = Path.Combine(outDir, name + ".png");
                bmp.Save(path, ImageFormat.Png);
                Console.WriteLine("Saved {0} ({1}x{2})", path, r.Width, r.Height);
            }
        }

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        private static void PressWinN()
        {
            const byte Win = 0x5B, N = 0x4E;
            const uint Up = 0x0002;
            keybd_event(Win, 0, 0, UIntPtr.Zero);
            keybd_event(N, 0, 0, UIntPtr.Zero);
            keybd_event(N, 0, Up, UIntPtr.Zero);
            keybd_event(Win, 0, Up, UIntPtr.Zero);
        }

        private static void ClearSelection(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                var box = c as TextBox;
                if (box != null) box.Select(0, 0);
                ClearSelection(c);
            }
        }

        // ---- native ---------------------------------------------------------------

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        private const int DwmExtendedFrameBounds = 9;

        /// <summary>The visible window frame (without the invisible resize borders of Windows 10/11).</summary>
        private static Rectangle FrameBounds(Form form)
        {
            RECT r;
            try
            {
                if (DwmGetWindowAttribute(form.Handle, DwmExtendedFrameBounds, out r, Marshal.SizeOf(typeof(RECT))) == 0)
                {
                    return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                }
            }
            catch (DllNotFoundException)
            {
            }
            return form.Bounds;
        }
    }
}
