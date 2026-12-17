# ProHance Visualizer

A small native Windows overlay showing how long it has been since your last keyboard input, mouse click, or scroll. **Cursor movement alone does not count as activity.** The default reminder is **2 minutes**, with an optional Windows chime. No installation, administrator access, Python, Node, or .NET SDK is needed to run it.

## Start

Double-click **`Start.cmd`**, or run **`bin\ProHanceVisualizer.exe`** directly after building. The launcher builds from source using `build.cmd` if needed; it does not require running a PowerShell script. Windows 10/11 with .NET Framework 4.x is required (normally already included). Keep the executable wherever you like. Only one instance runs per Windows session.

For another computer, send the compiled **`ProHanceVisualizer.exe`** or the portable ZIP, rather than relying on a GitHub source ZIP (which excludes `bin`). Extract the portable ZIP to a writable folder and double-click the executable. It opens stopped; click **Start tracking** to begin. Logs are created in a `logs` folder beside the standalone executable. Your own settings and tracking logs are not included in the portable ZIP.

If an older launcher reports that `build.ps1` is not digitally signed, use the updated `Start.cmd` and `build.cmd`, or run the compiled executable directly. No PowerShell execution-policy changes are required. Organizational application restrictions may still require your IT team's approval to run the executable.

The overlay starts near the upper-right corner of your primary display. Drag its background to move it. While tracking, its progress bar fills toward the reminder threshold, then the timer and status turn amber. Keyboard input, mouse button presses/releases, and vertical or horizontal scrolling reset the timer. Moving the cursor alone leaves it running. The overlay does not take keyboard focus when an alert occurs. Monitoring begins when you click Start tracking; earlier activity cannot be reconstructed.

The app now opens **stopped**. Click **Start tracking** when you begin work and **Stop tracking** when you finish or take a break. Today's saved totals remain visible. Starting resumes those totals with a fresh two-minute allowance, without counting the stopped interval. Stopping settles and saves the current totals, suspends foreground-app monitoring, and disables automatic inactivity reminders. Start/Stop are also available in the system tray menu. Restarting the app always returns to stopped; it does not automatically resume a previous running session.

## Settings and controls

- **Settings:** set minutes and seconds (5 seconds to 120 minutes), sound on/off, repeat interval (0 = once; otherwise 10–3,600 seconds), always on top, and opacity.
- **Test sound:** plays the Windows exclamation sound. Actual audio depends on your Windows volume, sound scheme, and output device.
- **Start tracking / Stop tracking:** control all time and software tracking. Productive, tracked, and excluded totals stay frozen while stopped (they still reset at local midnight).
- **Mute / Unmute:** silence reminders while tracking continues. Unmuting while already beyond the threshold triggers a new reminder.
- **Hide:** hide the overlay without changing whether tracking is running or stopped. Double-click its system tray icon to bring it back.
- **System tray menu:** show the overlay, open settings, pause/resume, preview an alert for five seconds, or exit completely. The icon may be in Windows' hidden-icons menu.

Settings and overlay position are saved to `%LOCALAPPDATA%\ProHanceVisualizer\settings.json`. A hidden overlay is shown again on the next launch. Launch at Windows sign-in is not enabled automatically; to enable it yourself, put a shortcut to the executable in your Windows Startup folder.

## Productive hours

The overlay shows **Productive today** in hours, minutes, and seconds, plus total **Tracked** time and **Excluded** time. Every interval since a qualifying input counts for its first **two minutes**. After that, productive time freezes until the next keyboard input, click, or scroll. The excess is excluded permanently; returning to activity does not add it back. Cursor movement alone cannot restart counting.

For example, five minutes with no qualifying input adds **2 productive minutes** and **3 excluded minutes**. If you then work for another minute, your total becomes **3 productive minutes** out of **6 tracked minutes**. There is no advance credit: during the initial two minutes, productive time increases as real time passes.

Totals reset at **local midnight** and are saved in `%LOCALAPPDATA%\ProHanceVisualizer\daily-totals.json` every 15 seconds and on normal exit. Today's totals resume after a restart; time while the app was closed is not tracked. A crash can lose up to 15 seconds of unsaved totals. Tracking begins with the productive-hours version; earlier activity cannot be reconstructed. Historical daily totals are kept in the CSV log described below.

The productive grace period is **fixed at two minutes**, independently of the configurable reminder threshold. Changing when a chime plays does not change your productive-hours calculation. Mute only silences reminders; Stop freezes tracking. Hiding the overlay does not change its running/stopped state. If monitoring is unavailable, time is not credited. A long gap spanning midnight is split at the day boundary without granting a new two-minute allowance.

## Daily CSV log

**`logs\productive-hours.csv`** in the project folder keeps one row per date, with these columns:

| Column | Meaning |
| --- | --- |
| Date | Local calendar date (`YYYY-MM-DD`) |
| ProductiveHours | Productive time as decimal hours |
| TrackedHours | Total time tracked while the app was running, in decimal hours |
| ExcludedHours | Tracked time minus productive time, in decimal hours |
| UpdatedAt | Last export timestamp, including the local UTC offset |

Hours use six decimal places and a period as the decimal separator (for example, `1.500000` is 1 hour 30 minutes). The file opens in Excel or a text editor. It is automatically refreshed every 15 seconds and on normal exit, updating today's existing row rather than adding duplicates. Earlier dates stay in the log when the on-screen total resets at midnight. If the app was closed at midnight, it imports the last saved previous-day total before starting today's row. Previously unsaved history cannot be reconstructed.

Use the system tray menu's **Save CSV now** to force an update, or **Open logs folder** to find the file. If the executable is moved outside a `bin` folder, its `logs` folder is created beside it. Keep the CSV with the app if you move it and want to retain history.

If Excel locks the CSV, the overlay shows a save warning and retries on the next autosave after you close Excel. Existing logs with an unexpected header or malformed rows are preserved instead of overwritten. JSON totals continue to save independently if the CSV is locked.

## Active software

The overlay's **Active software** section shows the process filename for the foreground window, for example `chrome.exe` or `WINWORD.exe`. While tracking, it checks the foreground app every 250 milliseconds. When stopped, foreground monitoring is suspended. The window being actively used counts, rather than every running process. App changes do not reset the inactivity timer; keyboard input, clicks, and scrolling still determine the two-minute allowance.

**`logs\software-hours.csv`** stores one row per date and application, with `Date`, `Application`, `ProductiveHours`, `TrackedHours`, `ExcludedHours`, and `UpdatedAt`. Hours use the same rule and decimal-hour format as the daily CSV. The app CSV is saved every 15 seconds, on normal exit, and by **Save CSV now**. It resumes from the saved file when the widget restarts and keeps past dates. Do not edit it while the app is running.

App attribution is approximate to the 250 ms sampling interval. The time between samples is assigned to the previously observed app. Browsers are tracked as a single application; tabs, websites, window titles, document names, and typed text are not captured. The widget itself appears when it is the foreground app. If Windows cannot identify an app, it is recorded as `Unavailable`.

Earlier hours, and hours whose software log was not saved before a crash, appear as **`Unattributed`** when recovering from the saved daily total. They are not guessed or assigned to the currently active software. Small rounding differences may occur between the per-app CSV sum and daily CSV (six decimal places per app). If an existing software CSV is malformed, it is preserved and software export stays blocked until the file is repaired or moved and the widget is restarted.

## Relationship to ProHance

This is an independent reminder, not an official ProHance integration. It observes Windows keyboard and mouse event categories in the current desktop session, distinguishing keyboard, mouse buttons, and scroll events from cursor movement. It retains the last qualifying event time, foreground process names, and aggregate daily durations. It does not read or store key values, typed text, cursor coordinates, window titles, document names, or browsing history, send data anywhere, generate input, or change ProHance settings. Its productive-hours estimate follows your two-minute rule and may differ from ProHance's reports. It does not classify time away from the system. An always-on-top window can appear above normal desktop apps; Windows lock/security screens and some exclusive fullscreen applications can cover it.

[ProHance's own explanation](https://www.prohance.ai/blog/productivity-benchmarking-insights/) describes idle time in terms of mouse/keyboard inactivity, an adjustable idle setting, and a default threshold of **five minutes** (reviewed November 24, 2026). Organization-specific configuration and application exceptions may differ. The overlay's default **two minutes** is your reminder preference, not a claim about your employer's configuration. Match the threshold to your needs or your organization's confirmed rules.

## Build and verify

From PowerShell in this folder (or double-click `build.cmd`):

```powershell
.\build.cmd
$test = Start-Process .\bin\ProHanceVisualizer.exe -ArgumentList '--self-test' -Wait -PassThru
$test.ExitCode  # 0 means passed
```

Close the running app using **tray → Exit** before rebuilding. The build uses the C# compiler shipped with Windows .NET Framework and downloads no packages. Source is in `src\Program.cs`.

The self-test covers start/stop accounting, frozen totals and ignored input while stopped, no backfilling on resume, a fresh allowance after Start, stopped midnight rollover, productive-time caps, app attribution, CSV recovery, persistence, file-lock retries, malformed-file protection, ignored cursor movement, native input registration/cleanup, reminder behavior, and saved settings. Failure details are written to `self-test-failure.log` in the working directory. Startup errors are also reported in a dialog and, when writable, `startup-error.log` beside the executable.
