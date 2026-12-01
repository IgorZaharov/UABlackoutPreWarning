# UABlackoutPreWarning — Design (as built, v1.6.0)

UABlackoutPreWarning is a portable Windows tray utility. It reads the Zhytomyroblenergo (ZTOE) outage
schedule and warns the user a set number of minutes before each scheduled blackout, so work can be
saved on a PC without a UPS. User documentation (Ukrainian) is in [README.md](../README.md).

- **Deliverable:** one `UABlackoutPreWarning.exe` (~250 KB), no installer, no files beside it. At run time it
  writes only the registry, one toast icon (`%LOCALAPPDATA%\UABlackoutPreWarning\toast-icon.png`) and, in the
  same folder, the address list cache `address-index.json` (Igor's choice in 1.6.0).
  At start-up it also reads `donations.json` from this repository on GitHub (kept in memory only).
- **Runs on:** clean Windows 10 (1607+) and Windows 11, x86 and x64. Needs only the .NET Framework 4.6.2+
  that ships with Windows.
- **Licence:** GNU GPL v3.
- **Since 1.6.0** (ported from the Android app, IgorZaharov/Android-ZTBlackoutPreWarning 1.4.3): up to 5 saved
  addresses or queues, the queue found from the address on the ztoe search form, and emergency outages and
  possible planned works from the PowerOn API for every address.
- **Out of scope:** other oblenergos, mobile or web versions, push delivery (emergencies are polled).

## Source page

The schedule is read from `https://www.ztoe.com.ua/unhooking-search.php`: server-rendered HTML in
`windows-1251`, no login and no JavaScript. Verified against a saved copy from 28.10.2026, 19:30 update
(`tests/Fixtures/ztoe-2026-10-28-1930.html`).

| Aspect | Finding |
| --- | --- |
| Banner | Free text in the first `<h3>` ("УВАГА! ВАЖЛИВА ІНФОРМАЦІЯ!" and the current restriction notice) |
| Update time | `<h4>Дата оновлення інформації - 19:30 28.10.2026</h4>` |
| Grid table | One `<table … table-layout:fixed …>` per published day |
| Grid date | Header cell with `colspan="48"` holding `<b>28.10.2026</b>` |
| Columns | "Черга", "Підчерга", a spacer, then 48 half-hour headers `00:00-00:30` … `23:30-24:00` |
| Rows | 12 rows labelled `1.1` … `6.2` (a `<b>` inside a link to `?pidcherga_id=1…12`) |
| Slot cells | 48 per row; `background: #ff3333` = no power, `#ffffff` = power on |
| Legend | Its swatch is `#ff0000`, so the rule is "any non-white background = no power" |

Fixture check: queue 5.2 parses to 06:00–09:00, 14:00–16:00 and 19:00–21:00.

In the evening the site publishes two grids, today and tomorrow (`tests/Fixtures/ztoe-2026-10-28-2100.html`).
Each grid's date comes from its header cell; the day strip shows the grid dated today, warnings cover both
days, and a next outage on another day is labelled ("завтра 09:00–12:00").

## Requirements

| ID | Requirement |
| --- | --- |
| F1 | Tray icon: a lit (yellow) bulb with power, a grey bulb crossed out in red during an outage; the main window's title-bar and taskbar icon follow it. Right-click menu: Open, Check now, About, Close Application. Double-click opens the main window. |
| F2 | Main window: queue, gear (Preferences), "?" (About) and the dark-theme switch; status card with the next blackout (counted into tomorrow's grid when the site has published it; "--:--" plus a note when nothing is ahead: tomorrow not published, or no outages tomorrow), a bulb badge before the caption (crossed out during an outage), a thin progress line under the time (share of the current outage, or of the time from the previous outage's end or midnight to the next start; announced as a progress bar), and a day strip with "Сьогодні" / "Завтра" tabs (rounded half-hour blocks, hover tooltip "12:00–12:30 · без світла"); site notice; links "Графіки" (`https://www.ztoe.com.ua/unhooking-search.php`) and "Житомиробленерго на Facebook" (`https://www.facebook.com/ztoe.com.ua`). Separate Preferences window in three sections: Графік (schedule URL, queue), Сповіщення (lead time, refresh interval, test notification), Система (UI language, Start with Windows, Restore defaults); Check now and Save at the bottom. |
| F3–F4 | Download and parse on start, then every refresh interval. |
| F5 | Consecutive red slots form one blackout series. |
| F6 | One notification per series, X minutes before it starts. |
| F7 | Closing the window hides it; only Close Application exits. |
| F8 | All settings saved in the registry (HKCU) on Save and restored at start-up. |
| F9 | Queue drop-down lists the row labels found on the page. |
| F10 | Start with Windows via the per-user Run key. |
| F11 | Standard Windows notification sound. Each warning is a toast (the tray balloon only if the toast fails); the toast uses the reminder scenario (stays on screen until dismissed) and is kept in the Notifications panel. |
| F15 | "Test notification" in the settings window: the same notification for the nearest blackout in the saved queue, marked "Тест:", not remembered (NotifiedSeries unchanged). |
| F13 | Dark-theme switch in the main window, with a sun (light) or moon (dark) glyph beside it: light or dark theme for all windows and the tray menu, applied and saved at once without Save. |
| F14 | About window: description, version, links to the author, the manual (README) and GitHub Issues, and a section titled "Donations" (in both languages). |
| F12 | UI language: Preferences "Мова інтерфейсу" with Як у Windows (default: Ukrainian if the Windows display language is Ukrainian, otherwise English), Українська, English. Applied on Save: the tray menu and the open windows are rebuilt in the new language at the same place. |
| F16 | Queue row in Preferences: link "Як дізнатися свою чергу" opens a dialog with the four steps of the Android app's help. |
| F17 | Donations: `donations.json` in this repository (the Android app's format, `[{"title","url"}]`) is read from `raw.githubusercontent.com/…/main/donations.json` at every start; About lists each https link with its site's favicon (`/favicon.ico`, else the page's `<link rel="icon">`, else a letter tile). Offline or no file: no Donations section. |
| F18 | Windows 11 look (issue #1): Fluent colours and type ramp, 8 px cards with a soft shadow edge (1 px border in High Contrast), 4 px controls, borderless icon buttons, accent only on Save and links; title bar blended with the window (Mica on 22H2+, caption colour on 21H2, plain dark/light title bar on Windows 10). |
| F19 | Mica-like window background drawn by the app (`Backdrop` in `Visuals.cs`): the desktop wallpaper (`SPI_GETDESKWALLPAPER`) cropped like "Fill", shrunk to 64 px wide (stretching it back blurs it) and tinted with the theme's window colour (alpha 235 light / 217 dark), sampled at the window's screen position. Solid colour while the window is inactive, with "Transparency effects" off, in High Contrast or without a wallpaper picture. Works on Windows 10 and every Windows 11 build. System Mica was not used: it needs per-pixel alpha, which WinForms text and native controls do not paint. |
| F20 | Motion: 150 ms ease on button hover/press and the toggle switch knob, one shared 15 ms timer that runs only while something moves; off when Windows' "Animation effects" are off. |

## Architecture

**C# 5, WinForms, .NET Framework 4.6.2, AnyCPU, no third-party libraries.** One AnyCPU exe runs as a
32-bit process on x86 Windows and as 64-bit on x64.

| Choice | Reason |
| --- | --- |
| .NET Framework 4.6.2 target | Built into Windows 10 1607+ (LTSC 2016/2019 included) and all Windows 11 |
| C# 5 language level | The compiler shipped inside Windows (`v4.0.30319\csc.exe`) can build it; no SDK needed |
| WinRT toasts via a registry AppUserModelID | Toasts stay in the Notifications panel (tray balloons do not). A portable exe has no Start-menu shortcut, so the ID is registered under `HKCU\Software\Classes\AppUserModelId\IgorZaharov.UABlackoutPreWarning` (DisplayName, IconUri). The WinRT types are loaded by reflection (`ContentType=WindowsRuntime`), so no SDK metadata is needed to build. Falls back to `NotifyIcon.ShowBalloonTip` if toasts fail |
| Hand-written HTML parser | No HtmlAgilityPack, so no extra DLL |
| Registry settings | Keeps the "no auxiliary files" rule |
| In-code string tables | No `.resx` satellite assemblies (they would be extra DLLs) |
| Memory trim when idle | 5 s after a download, notification or closed window (and only with no window open): full GC and `SetProcessWorkingSetSize(-1, -1)`. Working set goes from ~65 MB to ~4–9 MB in the tray; windows are closed (not hidden) and rebuilt on open |
| Kyiv time zone | Schedule times are converted through `FLE Standard Time`, so a PC in another zone still warns correctly |
| Own controls for the Windows 11 look | WinForms has no Fluent controls and WinUI/WPF would break the single-exe rule: cards, buttons, the toggle switch, the field frame and the drop-down are owner-drawn in `Theme.cs`; native controls stay underneath where they exist (Button, CheckBox, ComboBox, TextBox, NumericUpDown), so keyboard and screen readers work as before |
| Layout in real pixels | The app is system-DPI aware, so one factor (system DPI / 96) holds for the run: windows use `AutoScaleMode.None` and place controls with `Ui.S(...)` from measured text. WinForms auto-scaling misplaced controls at 125 % twice before |
| Hand-written JSON reader for donations | `DonationList` reads only the small array the file needs; no JSON library or extra framework reference |
| Small general JSON reader/writer (`Core/Json.cs`) | PowerOn answers (both the ld+json collection and a plain array; any other shape is a failure, never "no emergency"), the saved addresses, the emergency ledger and the address cache. No JSON library |
| Port of the Android core with its golden cases | Street/house keys, house variants, PowerOn mapping and the emergency ledger follow the Android `spec/`; `tests/Fixtures/vectors/*.json` are copies of its `spec/vectors`, so both apps give the same answers |

### Components

| File | Component | Responsibility | Unit-tested |
| --- | --- | --- | --- |
| `src/Core/ScheduleParser.cs` | `ScheduleParser` | Grid(s), dates, update time, banner, row labels, red-cell detection | Yes |
| `src/Core/Schedule.cs` | `SeriesBuilder` | Red slots → series, midnight join across days, current/next series | Yes |
| `src/Core/Schedule.cs` | `WarningPlanner` | Which warnings are due, per queue (keys `q5.2_<start>`); remembers the last 40; a 1.5 key without a queue counts for every queue | Yes |
| `src/Core/Json.cs` | `Json` | JSON parse and write | Yes |
| `src/Core/AddressKeys.cs` | `TextNorm`, `StreetKey`, `HouseKey`, `ConsumerType`, `HouseVariants` | Comparison keys for street and house names (apostrophes, Latin/Cyrillic look-alikes, type words), a house listed with several queues | Yes (Android vectors) |
| `src/Core/ZtoeAddress.cs` | `Rems`, `ZtoeAddressParser` | The 19 REMs with ztoe and PowerOn ids; the selects and the house table of the ztoe search page; duplicate street spellings merged | Yes (saved page) |
| `src/Core/PowerOn.cs` | `PowerOn` | PowerOn rows, timestamps (Kyiv wall clock, the `+00:00` label dropped), rows → emergencies (merged when they overlap) and repair works, query URLs | Yes (Android vectors, saved answer) |
| `src/Core/Emergency.cs` | `EmergencyLedger` | Per-address record of seen emergencies: start / new estimate (≥ 10 min) / end events, 60 min grace, 48 h history, one continuous outage announced once | Yes (Android vectors) |
| `src/Core/Addresses.cs` | `SavedAddress`, `AddressBook`, `AddressIndex` | Saved addresses (≤ 5, duplicates refused, migration from the 1.5 queue, labels, JSON with repair); the cache of settlement/street/house lists | Yes |
| `src/Core/NextBlackout.cs` | `NextBlackout` | Main window's next-blackout caption, time (or "--:--"), countdown or note, power state and progress share; an emergency in progress; the strip's lower-half cells | Yes |
| `src/Core/Schedule.cs` | `KyivClock`, `PageDecoder` | Kyiv wall-clock time; charset detection (header, meta, cp1251) | Yes |
| `src/Core/Settings.cs` | `AppSettings` | Defaults, ranges, normalisation, queue list, UI language | Yes |
| `src/Core/Strings.cs` | `Strings` | Ukrainian and English text, language choice, time/duration formatting, the day strip's spoken text | Yes |
| `src/Core/Donations.cs` | `DonationList`, `DonationLink` | Reads donations.json; keeps only titled https links | Yes |
| `src/App/TrayContext.cs` | `TrayContext` | Tray icon, menu, timers, downloads, warnings per queue, emergency notifications, address checks after each download, the shown address, tooltip, sleep/resume, language change, donations download | No |
| `src/App/AddressData.cs` | `AddressDirectory`, `AddressChecker` | ztoe address lists (form POSTs, cache file); PowerOn ids (7 days), emergencies and repair works per address; the ztoe queue re-check every 6 hours | No |
| `src/App/Emergencies.cs` | `AddressState`, `EmergencyStore` | The ledger per address and the announced keys, in the registry | No |
| `src/App/AddressForm.cs` | `AddressForm`, `SearchList`, `FluentList` | The address picker (REM, settlement, street, building with search fields; queue variant; or a queue only) | No |
| `src/App/MainForm.cs` | `MainForm`, `DayStrip` | Main window: toolbar (Segoe Fluent/MDL2 glyphs), address tabs, status card, emergency line, day strip (24 hour blocks, labels every 2 h, amber striped lower half for emergencies and repair works, spoken as text), site notice, links | No |
| `src/App/SettingsForm.cs` | `SettingsForm`, `StatusLabel` | Preferences in two columns (addresses left; Графік, Сповіщення, Система right; footer across), 960 px at 100 % so it fits a laptop screen: address cards (Planned / Emergency switches, edit, move up, delete, add), sections of cards, validation (error text under the URL), Restore defaults, Save ("Saved" announced); opens over the main window, one at a time | No |
| `src/App/QueueHelpForm.cs` | `QueueHelpForm` | "Як дізнатися свою чергу" dialog | No |
| `src/App/Theme.cs` | `Theme`, `Ui`, `Card`, `FluentButton`, `ToggleSwitch`, `FieldHost`, `FluentCombo` | Windows 11 colours applied in place, fonts and pixel scale, the owner-drawn controls, title bar and Mica (DWM), tray menu | No |
| `src/App/Visuals.cs` | `Backdrop`, `Motion`, `Fader`, `Bulb`, `StateIcons`, `StateBadge`, `ProgressLine` | Mica-like backdrop, animations, the bulb drawn at any size (tray/window icons, badge), the progress line | No |
| `src/App/AboutForm.cs` | `AboutForm` | Name, version, description, links to the author, the manual and Issues, Donations | No |
| `src/App/Toasts.cs` | `Toasts` | AppUserModelID registration, toast icon file, toast XML, show via WinRT | No |
| `src/App/Platform.cs` | `RegistrySettingsStore`, `Autostart`, `Http`, `ScheduleFetcher`, `DonationFetcher`, `AppInfo` | Registry, Run key, HTTP download, donations and favicons, links | No |
| `src/App/Program.cs` | `Program` | Single instance, DPI awareness, TLS 1.2, start-up | No |

Two timers drive the app: the refresh timer downloads and parses the page; a separate 30-second timer
evaluates warnings against the last good schedule. A failed download never stops a warning that is
already known.

## Notification logic

1. Build series for the selected queue from every published day; a series ending at 24:00 joins one
   starting at 00:00 on the next published day.
2. Key each series by its start, e.g. `2026-10-28T14:00`.
3. Every 30 s: a series with `start − lead ≤ now < start` whose key is not yet remembered → notification,
   remember the key (last 20 keys are also saved to the registry).
4. Keys older than 24 h are pruned.

| Situation | Behaviour |
| --- | --- |
| App starts 4 min before a series | Warns at once ("через 4 хв") |
| App starts during a series | No warning; status shows "Зараз світла немає" until its end |
| Start time moves (14:00 → 15:00) | New key → new warning |
| Only the end time changes | Same key → no second warning |
| Download or parse fails | Keeps the last good schedule; retries after 1, 2, 5 min; one "may be out of date" notice after 3 failures |
| PC resumes from sleep | Immediate refresh and evaluation |

With several addresses the plan above runs once per queue of the addresses whose **Planned** switch is on.
Two addresses on one queue share one warning, which names both (`Київська 77 · Соборна 3`).

### Emergencies (PowerOn)

After every schedule download (and after Save when the addresses changed) the app asks PowerOn about each
address in the background:

1. PowerOn ids: city ids by the settlement name inside the REM (`pw_cities?name=…&otg.id=…`), then street ids by
   `StreetKey` (`pw_streets?city.id[]=…`). Cached in the address for 7 days. No street → "address not found".
2. `pw_accidents?street.id[]=…&switchSubReason[]=0,1,3` → emergencies of the house (`buildingNames`, `HouseKey`),
   rows dated beyond tomorrow dropped; `pw_accident_planeds` → possible planned works (shown, never announced).
3. The ledger turns the answer into events: start (once; an outage already over when first seen is silent),
   new restoration estimate (moved ≥ 10 min), end (only after a confirmed answer; a failed request changes
   nothing). Keys `emerg_start_<address key>_<start>` etc. are kept 7 days so nothing is shown twice.
4. An event is shown when the address's **Emergency** switch is on. A start inside a scheduled outage the user
   was warned about is dropped (or shown as a new estimate when it lasts longer); an end while the schedule
   still has the power off is dropped.
5. Every 6 hours the address's queue is read from ztoe again; a house listed with several queues keeps the
   chosen variant (households first by default). A failed check keeps the saved address and queue.

The main window shows the selected address (tabs with two or more addresses): an emergency in progress
replaces the caption ("Аварійне відключення", estimate), the emergency line names the next one, and the strip
draws emergencies and repair works in the lower half of the blocks. The tray icon and tooltip follow the
first address.

## Settings (registry)

`HKCU\Software\UABlackoutPreWarning`

| Value | Type | Default | Holds |
| --- | --- | --- | --- |
| `ScheduleUrl` | REG_SZ | `https://www.ztoe.com.ua/unhooking-search.php` | Schedule page |
| `Queue` | REG_SZ | `5.2` | The first address's queue (kept for older versions; migrated into `Addresses` on the first start of 1.6) |
| `Addresses` | REG_SZ | not set | JSON (`schemaVersion` 1): up to 5 addresses or queues with their switches, the chosen queue variant, PowerOn ids and the last ztoe check |
| `EmergencyLedger` | REG_SZ | not set | JSON: seen emergencies per address key (48 h) |
| `EmergencyNotified` | REG_SZ | not set | JSON: emergency notification keys already shown (7 days, at most 300) |
| `LeadMinutes` | REG_DWORD | 10 | 1–120 |
| `RefreshMinutes` | REG_DWORD | 30 | 5–240 |
| `StartWithWindows` | REG_DWORD | 0 | Checkbox |
| `KnownQueues` | REG_SZ | `1.1;…;6.2` | Row labels last seen on the page |
| `NotifiedSeries` | REG_SZ | empty | Last 40 warned series (`q<queue>_<start>`) |
| `DarkTheme` | REG_DWORD | 0 | Dark-theme switch; saved the moment it is clicked |
| `Language` | REG_SZ | empty | UI language: empty = as Windows, `uk`, `en` |
| `MainWindowPosition` | REG_SZ | not set | "x,y" of the main window when it was last closed; ignored if no longer on any screen |

Start with Windows writes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\UABlackoutPreWarning`
(the exe path in quotes) and rewrites it at every start, so a moved exe recovers after one manual launch.

## Build and test

| Command | Where | What |
| --- | --- | --- |
| `build.cmd` | Any Windows 10/11 | Builds with the built-in .NET Framework `csc.exe`, embeds icon and manifest, runs the tests |
| `build.sh` | Linux/macOS with Mono | Development build (no manifest; DPI awareness is also set in code) and tests |
| GitHub Actions | `windows-latest` | `build.cmd` on every push; a `v*` tag or a published release gets `UABlackoutPreWarning.exe` attached once (not zipped), scanned on VirusTotal (secret `VIRUSTOTAL_API_KEY`), the result added to the release notes and the README badge |
| `virustotal` workflow | `windows-latest`, by hand | Scans a published release's exe again and updates its notes and, for the latest release, the README badge |

`tests/Core.Tests` is a dependency-free test runner (64 tests) covering the fixture, synthetic markup
(no `<tbody>`, `bgcolor`, multiple days, malformed rows), planner rules, settings, strings, the language
choice and donations.json (including the repository's own file). Since 1.6.0 it also runs the Android golden
cases (`tests/Fixtures/vectors`), a saved ztoe address page and a saved PowerOn answer of 01.12.2026, the JSON
reader, the address book and the address cache.

`tools\screenshots\shots.cmd <culture> <folder> windows` opens every window in both themes on a real desktop,
plus the queue help, the address picker (Житомир, проспект Миру, 23-А) and a language switch, and saves PNGs
(no toast). Without a visible desktop (a minimised remote session) it draws each window instead; it uses the working copy's
`donations.json`, so the Donations section can be checked before the file is pushed.

Manual test matrix before a release: Windows 10 22H2 x86 and x64, Windows 10 LTSC 2019 x64, Windows 11
x64 at 100 % and 150 % scaling. Check: start from Downloads (SmartScreen), one toast with sound, no repeat
after restart, stale notice with the network unplugged, Start with Windows on and off.

## Risks

| Risk | Mitigation |
| --- | --- |
| ZTOE changes the table markup | Loose matching; clear status message instead of a crash; fixture makes fixes quick |
| Banner overrides the grid | Banner text is shown in the status area; the app does not interpret it |
| Site slow or down | Last good schedule kept; retries; stale notice |
| Unsigned exe | SmartScreen prompt on first run (README explains); code signing optional |
| Do Not Disturb / Focus Assist | Toast may be hidden; README explains |
| A donation site blocks automated requests (savelife.in.ua answers 403) | Its favicon falls back to a letter tile; the link itself still works |
| donations.json edited by mistake | Only titled https links are shown; malformed JSON shows no section; a test checks the repository file |
