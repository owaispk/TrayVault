# TrayVault

A local-only, encrypted password tray app for Windows.

## Use
Everything happens in **one tray panel**. TrayVault never opens other windows, message boxes or pop-up menus.

- **Open it:** press **Ctrl+Alt+P**, or click the lock icon in the tray (left or right click). The panel slides up from the taskbar and fills the screen height. Click the icon or press the hotkey again to close it.
- **Unlock:** type your master password on the panel. On first run, the panel asks you to create one.
- **Copy:** click a row, or press **Enter**, to copy the password. **Shift+Enter** copies the username. Passwords are never shown when you copy them.
- **Row buttons** (hover a row): ☆ favorite, 👁 show password, ✏ edit, 👤 copy username, 🔑 copy password. Right-click a row to edit it.
- **Show password:** click the 👁 button, type your master password again, and the password is shown in the panel for 30 seconds.
- **Add / edit / delete:** "Add password" at the bottom, or the ✏ button (**Ctrl+E**). Delete is on the edit page and needs a second click to confirm.
- **Settings** (⚙ at the top): change master password, lock now, import passwords, rename a category, start with Windows, exit.
- Messages (saved, copied, errors) appear as a short notice at the bottom of the panel.
- On the list and lock screen, clicking elsewhere closes the panel. On a form page it stays open, so you can copy something from another app; press **Esc** to go back.
- It follows your Windows light/dark mode and accent colour.

## Details (PIN and notes)
- Each password has an optional **Details** section on its edit page: a **PIN** (hidden like the password) and **Notes**.
- Rows with a saved PIN show "PIN saved". **Ctrl+Enter** copies the PIN.
- The 👁 Show page (after your master password) shows the password, PIN and notes, with **Copy PIN** and **Copy password** buttons.
- To remove a saved PIN, click **Remove saved PIN** on the edit page, then **Save**.
- Import: a 5th column is the PIN (`name,username,password,category,pin`); CSV files with `pin` / `notes` header columns also work.

## Favorites
- Click the ☆ star on a row (or press **Ctrl+D**), or turn on **Favorite** on the edit page.
- **Favorites is the main screen:** when you have favorites, the panel opens on them. Click **All** (or a category) in the bar on the left to see the rest. Typing in the search box always searches all passwords.

## Categories
- Preset categories: Remote Desktop, Email, Files & Documents, Websites, Banking, Work, Personal, Other. To create your own, type a new name in the Category box when adding or editing an entry.
- The tray panel runs the full height of the screen, with categories in a bar on the left (All, Favorites, then each category with its count). Click one, or press **Ctrl+↑/↓**, to show only that category. Type to search names, usernames and categories.
- To rename a category or merge two, use Settings → Rename a category.

## Windows Hello (fingerprint / face)
Settings → **Unlock with Windows Hello** → type your master password → confirm with Windows Hello.
After that the lock screen asks for your fingerprint or face as soon as the panel opens (Esc or Cancel falls back to the master password).
- Windows Hello keeps a TrayVault key in this PC's TPM. It signs a random challenge only after a fingerprint, face or Hello PIN check; that signature unwraps the vault key stored in `vault.hello` (also DPAPI-protected). The file is useless on another PC or to an admin.
- Your Windows Hello PIN also unlocks TrayVault (Windows always offers it).
- Changing the master password asks for Windows Hello once more to keep it on. If Windows Hello is reset, TrayVault turns Hello unlock off and asks for the master password.

## Backup and restore
Settings → **Back up vault** saves an encrypted `TrayVault-backup-<date>.tvbackup` into a folder you pick
(USB drives and other disks are suggested; cloud-synced folders such as OneDrive are refused).
- A backup has no Windows-account layer, so it opens on any PC — but only with the master password you had when you made it. Make a new backup after changing your master password.
- Every backup is read back and checked right after it's written.
- **Restore from backup** (Settings) replaces your passwords with the backup's and keeps your current master password; the old vault is kept as `vault.before-restore.dat`.
- On a new PC, the first-run screen has **Restore from a backup**: the backup becomes your vault, with its master password.

## Security
- Vault file: `%APPDATA%\TrayVault\vault.dat` (previous version kept as `vault.dat.bak`). Nothing goes to the cloud.
- Encryption: AES-256-GCM with a key derived from your master password (PBKDF2-SHA256, 600,000 iterations), then wrapped again with Windows DPAPI for your account. So the file only opens on this PC, under your Windows account, **and** with your master password. An admin who copies the file can't read it without your master password.
- Copied passwords are kept out of Win+V clipboard history and cloud clipboard sync, and are wiped from the clipboard after 20 seconds.
- Auto-locks after 5 minutes idle, and when you lock Windows, sign out, or the PC sleeps.
- Limits: an admin who controls the PC could still install a keylogger or read the app's memory while it is unlocked. No app can fully prevent that. Use a long master passphrase. **If you forget it, the passwords can't be recovered.**

## Import
Settings → Import passwords. Paste lines like `name,username,password[,category]`, or a browser CSV export with a `password` column. After importing, the clipboard is cleared. **Delete the original file**, because it still has your passwords in plain text.

## Build / reinstall
```
dotnet publish TrayVault -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true -p:DebugType=none -o publish
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
```
Self-test: `TrayVault.exe --selftest <folder>`. It writes `selftest.txt` to that folder.
