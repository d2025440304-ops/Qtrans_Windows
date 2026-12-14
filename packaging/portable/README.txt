QuickTranslate for Windows (Portable Edition)
=============================================

1. Portable Mode (`.portable`)
------------------------------
This archive includes an empty `.portable` marker file next to `QuickTranslate.exe`.
When `.portable` is present in the application directory, QuickTranslate automatically
stores its configuration in:

    ./data/settings.json

instead of `%LOCALAPPDATA%\QuickTranslate\settings.json`.

To switch back to standard per-user AppData storage, delete `.portable` before launching.
You can move the entire folder (along with `./data/settings.json`) to another location or
USB drive while keeping all preferences, presets, and window geometry.

2. API Key Storage (Windows Credential Manager)
-----------------------------------------------
For security and privacy, QuickTranslate NEVER writes your LDFY API key to `settings.json`
or any log file. Even in portable mode, the API key is stored encrypted per Windows user
account inside Windows Credential Manager (`QuickTranslate/ldfy-api-key`).

When moving the portable folder to a different Windows machine or user account, re-enter
your LDFY API key in Settings -> 隐私 (Privacy).

3. Windows SmartScreen First-Run Notice
---------------------------------------
Early / unsigned builds may trigger a "Windows protected your PC" SmartScreen prompt on
first launch:
  1. Click "More info" (详细信息).
  2. Verify the file came from the official GitHub Releases page.
  3. Click "Run anyway" (仍要运行).

4. Quick Usage & CLI Flags
--------------------------
- Default global hotkey: Ctrl+Alt+M (customizable in Settings -> 快捷键).
- Close floating window: Esc / Ctrl+W / Ctrl+Alt+M.
- Exit completely: Right-click the system tray icon -> 退出 QuickTranslate.
- CLI flags:
  - `--takeover` : Gracefully close an already-running instance and take over.
  - `--quit`     : Gracefully signal a running instance to exit and wait until it closes.
