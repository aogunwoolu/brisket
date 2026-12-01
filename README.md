<img src="docs/icon.png" width="72" alt="Brisket icon: three fanned slices on a black tile">

# Brisket

A clipboard manager for Windows. It keeps everything you copy and lays it out as a shelf of cards along the bottom of the screen, so you can find something you copied last week and paste it in two keystrokes.

<img src="docs/shelf.png" alt="The Brisket shelf: pinboard tabs, filters, and cards for colours, text, code, an image, files and a link">

## Using it

Press **Ctrl+Shift+V** anywhere. The shelf opens on the screen you're working on.

- **Type** to search. It matches any part of a word, the name of the app something came from, and text inside images.
- **Enter** pastes the selected card back where you were typing. **Shift+Enter** pastes it as plain text.
- **Ctrl+1** to **Ctrl+9** paste one of the first nine cards straight away.
- **Arrow keys** move between cards. **Shift** or **Ctrl** with a click selects several, and Enter pastes them together.
- **Drag** a card into another app.
- **F2** opens the editor; **Delete** removes a card; **Esc** closes the shelf.
- Filter by type (text, links, images, files, code, colours), by app, by date, or by device.

## What it keeps

Plain and rich text, links, images, file lists, code and colours (hex, `rgb()` and `hsl()` show a swatch). Each card shows the app it came from and when. History is kept for a day, a week, a month, a year or forever, your choice.

## Pinboards

Save things you use often (replies, links, brand colours, snippets) to colour-coded pinboards, so they never get buried in the history. Right-click a card and choose **Add to pinboard**. Pinboards are saved to `OneDrive\Brisket` when OneDrive is set up, so they reach your other PCs and are backed up. If two PCs change them at the same time, Brisket merges the two versions; deleted items stay deleted.

## Editing text

The editor has tools for case (UPPER, lower, Title, Sentence, camelCase, snake_case, kebab-case), lines (trim, join, sort, remove duplicates, reverse), conversions (JSON format and minify, URL and Base64 encoding, HTML and string escaping) and find and replace with regex. Tools work on the selection, or the whole text when nothing is selected, and everything can be undone. **Save**, **Save as new**, or **Save and paste** straight back into the app you were in.

## Paste stack

Press **Ctrl+Alt+C**, copy several things, then each **Ctrl+V** pastes the next one in order. Good for filling in forms. You can also select cards on the shelf and choose **Paste one by one**. A small note at the bottom of the screen shows what's next. The keyboard is only watched while a stack is active.

## Text in images

Copied screenshots and images are read with Windows' built-in text recognition, on your PC, once each. Their text becomes searchable, and **Copy text from image** is on the right-click menu.

## Your phone

With an Android phone linked through Phone Link:

- Turn on **cross-device copy and paste** in Phone Link's settings and things you copy on the phone land in Brisket, marked **Phone**.
- If Phone Link offers to let the phone **access this PC's clipboard**, turn it on and whatever you paste from Brisket appears in Gboard's clipboard suggestions.

Settings shows whether Phone Link is ready and how many items have come from the phone.

## AI assistants (MCP)

Brisket includes a read-only [Model Context Protocol](https://modelcontextprotocol.io) server, so Claude, Cursor, Codex and other assistants can search your history and pinboards. Settings has buttons that copy the setup command for each. For Claude Code:

```
claude mcp add --scope user brisket -- "C:\path\to\Brisket.exe" --mcp
```

Tools: `search_clipboard`, `recent_clipboard`, `get_clip`, `list_pinboards`, `get_pinboard`. Assistants can't change anything, and there's a switch in Settings to turn access off.

## Privacy

- Everything stays on your PC. Pinboards also go to your own OneDrive if it's set up. Brisket makes no other network requests.
- Copies that password managers mark as private are never recorded. Copies from 1Password, Bitwarden, KeePass and other password managers are ignored, and you can add your own apps to that list.
- Recording can be paused at any time from the tray menu.

## Shortcuts and settings

Both shortcuts can be changed: open Settings, click the shortcut, and press the keys you want. Right-click the tray icon for the menu; `Brisket.exe --settings` opens Settings directly.

## Install

Download the latest build from [Releases](https://github.com/aogunwoolu/brisket/releases):

- `Brisket-x.y.z.exe` needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).
- `Brisket-x.y.z-standalone.zip` runs without installing anything else.

Run it, and turn on **Start with Windows** in Settings if you want it at login.

## Light on resources

Brisket doesn't poll: Windows tells it when the clipboard changes. The shelf is built once and opens instantly, cards are only drawn when they're on screen, images are shown from small thumbnails, and OCR runs once per image in the background. When the shelf has been closed for a little while, Brisket hands its memory back to Windows.

## Build

Requires the .NET 10 SDK on Windows 10 or 11.

```powershell
dotnet build src/Brisket
dotnet publish src/Brisket -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

The icons are drawn by `tools/make-icons.ps1`. Debug builds read a few environment variables for working on the UI without touching your real data: `BRISKET_DATA` (use a separate data folder), `BRISKET_PREVIEW_EDITOR=1` (open the editor on the newest text item) and `BRISKET_TRACE=1` (log scroll events).

## Licence

MIT. See [LICENSE](LICENSE).
