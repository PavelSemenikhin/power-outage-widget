# Power outage widget

A Windows desktop widget that shows the official hourly power outage schedule
from Cherkasyoblenergo for queue 3.1 in Cherkasy: whether the power is on right
now, when it changes next, and the full schedule for today and tomorrow.

## Features

- **Live status**: green when the power is on, red when it is off, with a
  countdown to the next switch ("on at 08:00 · in 1 h 5 min").
- **Chill mode**: a smiley in sunglasses instead of a countdown on days with no
  outages or no schedule.
- **24-hour timeline** with outage segments and a marker for the current time.
- **Tomorrow's schedule** appears as soon as the company publishes it.
- **Smooth animations** that run at your monitor's refresh rate (180 fps on a
  180 Hz screen): on refresh the text fades out and then rises back line by line
  with a blur-to-sharp transition, timeline segments grow in, and the accent
  colour cross-fades between green and red.
- **Resizable like a window**: drag the bottom right corner or use Ctrl + mouse
  wheel. The aspect ratio is kept and text stays sharp at any size.
- **Lives on the desktop**: stays under other windows, survives Win+D, is hidden
  from the taskbar and Alt+Tab, and starts with Windows.
- **Remembers** its position and size.
- **Works offline gracefully**: keeps the last known schedule and shows a
  warning until the connection is back.
- **Lightweight**: a single small executable, no runtime to install, no admin
  rights needed.

## How it works

```
cherkasyoblenergo.com JSON API
        │  every 15 minutes
        ▼
GitHub Actions ── scraper.py ──► data/3.1.txt, data/3.1.json (committed only on change)
        │
        ▼  raw.githubusercontent.com, every 5 minutes or on double click
Desktop widget (WPF)
```

1. **Scraper** (`scraper.py`). The company publishes each schedule as a news post
   titled "Hourly outage schedule for <day> <month>" (in Ukrainian). The scraper
   reads the latest posts from the site's JSON API, picks the newest post for
   today and for tomorrow (updated schedules replace earlier ones), and extracts
   the time intervals for queue 3.1 from the post body. Cancellation notices
   and schedules that leave the queue out become "no outages"; any unknown layout fails the run loudly instead of
   publishing wrong data.
2. **Pipeline** (`.github/workflows/update.yml`). Runs the tests and the scraper
   every 15 minutes and commits `data/` only when the schedule changed. The
   repository itself is the API: no server to run or pay for.
3. **Widget** (`widget/Widget.cs`). Downloads `data/3.1.txt`, works out the
   current status every second (outages crossing midnight are merged), and
   renders it with WPF, which composes on the GPU in sync with the display.

## Stack

| Part      | Technology |
|-----------|------------|
| Scraper   | Python 3.13, standard library only, `unittest` with a real post as a fixture |
| Pipeline  | GitHub Actions: scheduled scraping, build check of the widget on `windows-latest` |
| Widget    | C# 5, WPF on .NET Framework 4.8, Win32 interop for desktop placement and resizing |
| Installer | PowerShell; compiles the widget with `csc.exe` that ships with Windows |

## Install

Open PowerShell (no admin needed) and run:

```powershell
irm https://raw.githubusercontent.com/PavelSemenikhin/power-outage-widget/main/install.ps1 | iex
```

The installer downloads `Widget.cs`, compiles it locally, adds a shortcut to the
Startup folder and starts the widget. It goes to `D:\Programs\PowerOutageWidget`
if the machine has a D: drive, otherwise to `%LOCALAPPDATA%\PowerOutageWidget`.
Run the same command again to update.

## Usage

| Action | Result |
|--------|--------|
| Drag with the left mouse button | Move the widget |
| Double click | Refresh now (with the animation) |
| Drag the bottom right corner, or Ctrl + wheel | Resize |
| Right click | Menu: refresh, reset size, close |

The schedule refreshes by itself every 5 minutes.

## Uninstall

Close the widget from its right click menu, then delete the program folder,
`%APPDATA%\PowerOutageWidget` and the "Power Outage Widget" shortcut in
`shell:startup`.

## Development

```sh
python -m unittest -v    # parser tests
python scraper.py        # writes data/3.1.txt and data/3.1.json
```
