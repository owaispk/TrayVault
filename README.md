# TrayVault

A local-only, encrypted password tray app for Windows.

## Use
- **Ctrl+Alt+P** or **left-click the lock icon** in the tray: a Windows 11-style panel slides up from the taskbar, filling the screen height. If locked, type your master password right there. Type to search, **Enter** copies the password, **Shift+Enter** copies the username, **Esc** closes. Hovering a row shows buttons to copy the username or password.
- It follows your Windows light/dark mode and accent colour.
- **Right-click the icon** to add, manage (edit/delete), import from CSV, change the master password, lock, turn "Start with Windows" on or off, or exit.
- Passwords are hidden by default. To see one, right-click it and choose **Show password…**. You type your master password again, and the password is shown for 30 seconds.

## Favorites
- Click the ☆ star on a row (or press **Ctrl+D**) to make it a favorite. You can also tick **Favorite** in the add/edit dialog.
- Favorites are pinned in a ⭐ **Favorites** group at the top of the tray panel, so they're the first thing you see.
- Right-click any row for more options: copy, show password, add or remove favorite, edit.

## Categories
- Preset categories: Remote Desktop, Email, Files & Documents, Websites, Banking, Work, Personal, Other. To create your own, type a new name in the Category box when adding or editing an entry.
- The tray panel runs the full height of the screen, with categories in a bar on the left (All, Favorites, then each category with its count). Click one, or press **Ctrl+↑/↓**, to show only that category. Type to search names, usernames and categories.
- In **Manage passwords**, filter by category and use **Rename category…** to rename a category or merge two.

## Security
- Vault file: `%APPDATA%\TrayVault\vault.dat` (previous version kept as `vault.dat.bak`). Nothing goes to the cloud.
- Encryption: AES-256-GCM with a key derived from your master password (PBKDF2-SHA256, 600,000 iterations), then wrapped again with Windows DPAPI for your account. So the file only opens on this PC, under your Windows account, **and** with your master password. An admin who copies the file can't read it without your master password.
- Copied passwords are kept out of Win+V clipboard history and cloud clipboard sync, and are wiped from the clipboard after 20 seconds.
- Auto-locks after 5 minutes idle, and when you lock Windows, sign out, or the PC sleeps.
- Limits: an admin who controls the PC could still install a keylogger or read the app's memory while it is unlocked. No app can fully prevent that. Use a long master passphrase. **If you forget it, the passwords can't be recovered.**

## Import format
One per line: `name,username,password[,category]`. Browser CSV exports with a `password` header column also work. **Delete the source file after importing.**

## Build / reinstall
```
dotnet publish TrayVault -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true -p:DebugType=none -o publish
powershell -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
```
Self-test: `TrayVault.exe --selftest <folder>`. It writes `selftest.txt` to that folder.
