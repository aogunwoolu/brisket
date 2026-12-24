# Microsoft Store listing: Brisket

Text for Partner Center. The package comes from `make-msix.ps1`.

## Properties

- **Category:** Productivity
- **Privacy policy:** https://buffet-apps.vercel.app/privacy.html
- **Website:** https://buffet-apps.vercel.app/brisket.html
- **Support:** https://github.com/aogunwoolu/brisket/issues
- **Pricing:** Free

## Store listing (English, United States)

**Product name:** Brisket

**Short description:**
A clipboard manager that keeps everything you copy on a shelf of cards along the bottom of the screen. Press Ctrl+Shift+V, find it, paste it.

**Description:**
Brisket keeps everything you copy and lays it out as a shelf of cards along the bottom of the screen, so you can find something you copied last week and paste it in two keystrokes.

Press Ctrl+Shift+V anywhere. Type to search: it matches any part of a word, the app something came from, and text inside images. Press Enter to paste the selected card back where you were typing, or Ctrl+1 to Ctrl+9 for the first nine cards.

It keeps plain and rich text, links, images, file lists, code and colours, with a swatch for hex, rgb() and hsl() values. Save the things you use often to colour-coded pinboards, which can sync between your PCs through your own OneDrive if you turn that on. The editor changes case, sorts and trims lines, formats JSON, encodes URLs and Base64, and finds and replaces with regular expressions.

The paste stack lets you copy several things and paste them back one at a time, which is handy for filling in forms. Text in copied screenshots is read on your PC with Windows' own text recognition, so you can search for it.

AI assistants that support MCP can search your history and pinboards, only if you turn that on in settings and set the assistant up yourself.

Brisket records nothing until you agree on first run. It has no account and no analytics, and your history stays on your PC, encrypted. You can pause it, clear it or tell it to ignore an app at any time.

**Features:**
- Everything you copy, on a searchable shelf (Ctrl+Shift+V)
- Text, links, images, files, code and colours
- Search text inside copied images
- Pinboards for things you use often, with optional OneDrive sync
- Paste stack: copy several things, paste them in order
- An editor for case, lines, JSON, URL and Base64
- Drag cards into other apps
- Keep history for a day, a week, a month, a year or forever

**Search terms:** clipboard, clipboard manager, clipboard history, paste, copy, snippets, pinboard

**Screenshots:** `3-brisket.png` from the Discord post (2160x1440), plus a capture of the shelf.

## Notes for certification

Brisket is a WPF desktop app packaged as MSIX.
- **runFullTrust:** it's a desktop app; it watches the clipboard, registers a global hotkey (Ctrl+Shift+V) and pastes into the app you were using.
- **Files:** Clips and settings are kept in the package's own data folder (LocalState), which Windows removes on uninstall. Pinboards are only kept in the user's OneDrive folder if they turn on sync. The unvirtualizedResources capability from the first submission has been removed.
- **Encryption:** the history database, copied pictures and local pinboards are encrypted with a random key protected by Windows data protection for the user's account.
- **Consent:** the first run explains what is recorded, and nothing is recorded until the user chooses Start recording. Starting with Windows, OneDrive sync and access for AI assistants are all off until the user turns them on.
- **AI assistants:** Brisket contains no AI. "Brisket.exe --mcp" is a local, read-only server over standard input and output that an assistant on the same PC can start; it opens no network port and refuses requests while the setting is off.

To try it: open Brisket, choose Start recording, copy a few pieces of text, then press Ctrl+Shift+V. Press Enter to paste the selected card.
