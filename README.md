# WhatYouHear

**What you hear is what you get.** Press record and WhatYouHear captures what's coming out of your speakers. You don't need routing, virtual cables or a DAW.

## Install
Go to **Releases** (right side of this page), download `WhatYouHear-Setup-x.x.x.exe` and run it.

## How it works
- **One app**: pick an app from the list (a green dot means it's playing sound right now). Only that app is recorded, so notifications, Discord pings and other apps stay out. Chrome, Firefox and the like are captured with all their helper processes.
- **Everything**: records the full mix going to an output (speakers, headphones, audio interface).
- Hit the red button (or **Ctrl+Alt+R** from anywhere). **Ctrl+Alt+P** pauses and resumes.
- Files are saved as WAV, **exactly as captured** (no normalizing, no processing). 32-bit float keeps even peaks above 0 dBFS; 24 and 16-bit are there if you want smaller files.
- Silent stretches are kept as real silence, so the recording stays in time with what you heard.
- Drag a recording from the list straight into REAPER. Right-click it to play, show it in the folder, rename it, or delete it.
- 📌 keeps the window on top.

## Notes
- "One app" needs Windows 10 version 2004 or newer. "Everything" works on any Windows 10/11.
- Some copy-protected streams (certain Netflix or Spotify setups) can record as silence. That's Windows/DRM, not the app.
- The per-app volume in the Windows volume mixer affects the recording level. The master volume usually doesn't.
