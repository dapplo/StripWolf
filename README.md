<div align="center">
  <img src="media/StripFlow.png" alt="StripWolf Logo" width="300" />
  <p><i>As comics are called strips in Dutch, and follow a flow, Wolf is the reverse of flow.</i></p>
</div>

A cross-platform comic book reader built with Avalonia UI that supports offline reading and comic servers ([Komga](https://github.com/gotson/komga) and [StripWolf Server](#stripwolf-server)).

## Features

- **Local Comic Reading**: Read CBZ, CBR, CB7, CBT, PDF, and EPUB files stored on your device
- **PDF Support**: Import PDF files - they are automatically converted to CBZ format for optimal viewing. A page that is one scanned picture with white margins (a scan centered on a page of another shape) is shown cut to the picture
- **EPUB Support**: On supported platforms you can import EPUB files either by converting them to CBZ on import or by converting pages on demand while you read
- **Extended Format Support**: Read CB7 (7-Zip) and CBT (TAR) archives natively, while solid RAR archives are automatically converted to CBZ for reliable reading
- **ComicInfo.xml Support**: Automatically extracts and displays metadata from ComicInfo.xml files embedded in comic archives
- **Printed ISBNs (desktop)**: Reads the ISBN from the imprint page of comics without a readable barcode, on your computer. The
  text recognition is an optional download (13 to 19 MB, 28 to 55 MB on disk; Windows, Linux and Macs with Apple silicon), so the
  app itself stays small
- **Details from Online Catalogues**: Turns the ISBN or UPC barcode of a comic into its title, series, number, authors, publisher
  and summary, without a server: the national libraries of Germany, France, the Netherlands and the USA, Open Library, and with
  your own free key Metron (US comics) and Google Books. "Look up details online" when you edit a comic's details, or
  automatically for new comics (Settings > Library, off by default)
- **ACBF Panel Data**: Comic archives with an ACBF document (`*.acbf`, Advanced Comic Book Format) use its frames as the panels in Guided mode, in the order the author defined, instead of detecting them
- **Server Integration**: Connect to your Komga server or StripWolf Server to browse and download comics
- **StripWolf Server Pairing**: Connect to a [StripWolf Server](#stripwolf-server) by scanning a QR code, no password needed
- **Welcome Experience**: First-run guided tour that introduces library, servers, activity, and settings capabilities
- **Multiple Reading Modes**:
  - **Normal**: Standard full-page reading, one page or two side by side. In two-page mode the cover and double pages in one image are shown alone, so the pages beside each other are those that face each other in the book; a button moves the pairs by one page for a comic without a cover
  - **Continuous scroll**: All pages below each other without a gap, for webtoons. A series the server marks as a webtoon, and a comic made of long strips, opens this way by itself
  - **Zoomed**: Split view with page overview and magnified area
  - **Guided**: Automatic panel detection (or the ACBF frames of the comic) for scene-by-scene navigation (available on limited platforms and still in development)
- **Hide white borders**: A button in the reader leaves out the empty light border around the pages, so that they are larger on the screen. The comic file is not changed
- **Edit the page while reading**: The pencil in the reader (or the E key) opens the page shown now to set its type (an ad, a scanner page, a cover) or fix its panels, and Save goes back to the same page. A comic from a StripWolf Server can be changed there too, with the "Edit panels" right
- **Handedness Options**: Choose between left-handed and right-handed layouts for Zoomed and Guided modes
- **Your own bookmarks**: Set bookmarks on pages with a note in the reader (the bookmark button or the B key, Shift+B for the page shown now) and jump back to them; the bookmarks inside a comic are listed too. They work without a server; with a StripWolf Server they are the same in the browser and on your other devices
- **Want to read**: Mark comics or whole series you still want to read, they get their own list until you have read them. A series you don't want to go on with now can be set aside: it leaves "Continue Reading" until you read in it again
- **Reading history**: What you read and when, on the Activity tab. Both work without a server; with a StripWolf Server they are the same in the browser and on your other devices
- **Offline Reading**: Download comics from your server for offline access
- **Reading Progress**: Automatically tracks your reading progress
- **Cross-Platform**: Works on Windows, Linux, macOS, and Android
- **Semantic Versioning**: Powered by GitVersion for clear version tracking

## Support

If you like the project, you can support me:
- **Ko-fi**: [Support on Ko-fi](https://ko-fi.com/lakritzator)
- **PayPal**: [Donate with PayPal](https://paypal.me/lakritzator)

## Supported Formats

| Format | Extension | Support |
|--------|-----------|---------|
| CBZ (ZIP) | .cbz | ✅ Native |
| CBR (RAR) | .cbr | ✅ Native (converted if solid) |
| CB7 (7-Zip) | .cb7 | ✅ Native |
| CBT (TAR) | .cbt | ✅ Native |
| PDF | .pdf | ✅ Converted to CBZ |
| EPUB | .epub | ✅ Supported on android (convert on import or convert while reading) |

The archive type is read from the file's content, not its extension, so a ZIP named `.cbr` (or a RAR named `.cbz`) opens
too. Archives are read with the same code as StripWolf Server (the `Dapplo.StripWolf.Archives` package), which also keeps the
complete pages of a RAR that is cut off at the end.

### Supported Image Formats

Comics can contain images in the following formats:
- JPEG (.jpg, .jpeg)
- PNG (.png)
- GIF (.gif)
- WebP (.webp)
- BMP (.bmp)
- TIFF (.tiff, .tif)
- AVIF (.avif)

## Supported Platforms

- Windows
- Android (APK)
- Linux (still needs testing)
- macOS (still needs testing)

## Installation

### Android APK

Download the latest APK from the [Releases](https://github.com/dapplo/StripWolf/releases) page:

1. Download `StripWolf-Android.apk` from the latest release
2. On your Android device, enable "Install from unknown sources" in Settings > Security
3. Open the downloaded APK file and follow the installation prompts
4. The app is now ready to use

**Note**: If you are trying to build the APK yourself or run from Visual Studio, the app is signed with a development key for sideloading. This will conflict with the packages build officially, and you will lose your local comics and information.

### Windows

Download `StripWolf-Windows-x64-Setup.exe` from the [Releases](https://github.com/dapplo/StripWolf/releases) page and run it. It installs StripWolf for your user (no administrator rights needed) and registers it for comic books (CBZ, CBR, CB7, CBT), so they open with a double-click. For PDF files StripWolf is added to "Open with". If Windows asks which app to use, or another app is already the default, pick StripWolf in **Settings > Apps > Default apps > StripWolf**.

There is also a portable `StripWolf-Windows-x64.zip`, extract it to your preferred location. The portable version doesn't register any file types.

### Linux

Download the `StripWolf-Linux-x64.tar.gz` from the [Releases](https://github.com/dapplo/StripWolf/releases) page:

```bash
mkdir -p ~/StripWolf
tar -xzvf StripWolf-Linux-x64.tar.gz -C ~/StripWolf
~/StripWolf/install.sh
```

`install.sh` adds StripWolf to the application menu and makes it the default application for comic books, so they open with a double-click (PDF files can be opened with "Open With"), and for `stripwolf://` pairing links. Run it again after moving the folder, `install.sh --uninstall` removes the registration.

### macOS

*Brew*:
```bash
brew tap dapplo/tap
brew trust --cask dapplo/tap/stripwolf   # Homebrew 6+ only installs from third-party taps you trust
brew install --cask stripwolf
```

*Manuall installation:*

Download the appropriate archive from the [Releases](https://github.com/dapplo/StripWolf/releases) page:
- **Intel Macs**: `StripWolf-macOS-x64.tar.gz`
- **Apple Silicon (M1/M2/M3)**: `StripWolf-macOS-arm64.tar.gz`

Extract the archive:
```bash
tar -xzvf StripWolf-macOS-*.tar.gz -C ~/Applications
```

StripWolf registers itself for comic books (CBZ, CBR, CB7, CBT) when macOS sees the app, they open with a double-click. For PDF files it is available in "Open With".

**Gatekeeper Notice**: Because the application is ad-hoc signed, macOS will block it on first run with a security warning. To easily bypass this:
- **Using Finder**: Right-click (or Control-click) `StripWolf.app` in your `~/Applications` folder, select **Open**, and then click **Open** in the dialog. You only need to do this once; macOS will approve the app and all its nested library files.
- **Using Terminal**: Alternatively, clear the download quarantine flag recursively on the extracted bundle:
  ```bash
  xattr -d com.apple.quarantine ~/Applications/StripWolf.app
  ```

## Requirements

- .NET 11.0 SDK

## Building

### Desktop (Windows/Linux/macOS)

```bash
cd src/StripWolf
dotnet build StripWolf.Desktop/StripWolf.Desktop.csproj -c Release
```

### Android APK

```bash
cd src/StripWolf
dotnet build StripWolf.Android/StripWolf.Android.csproj -c Release
```

## Project Structure

```
src/StripWolf/
├── StripWolf/               # Core library (shared code)
│   ├── Data/             # Database service for local storage
│   ├── Models/           # Data models (Comic, KomgaServer, etc.)
│   │   └── Komga/        # Komga API models
│   ├── Services/         # Business logic services
│   │   ├── ComicReaderService.cs       # CBZ/CBR reading
│   │   ├── PdfToCbzConverterService.cs # PDF to CBZ conversion
│   │   ├── KomgaApiService.cs          # Komga API client
│   │   └── LibraryService.cs           # Library management
│   ├── ViewModels/       # MVVM view models
│   └── Views/            # Avalonia XAML views
├── StripWolf.Desktop/       # Desktop launcher (Windows/Linux/macOS)
└── StripWolf.Android/       # Android launcher
```

## Komga API

This app connects to [Komga](https://github.com/gotson/komga), a media server for comics/mangas/BDs. 
Configure your server URL and credentials in the Settings page to:

- Browse libraries and series
- Download books for offline reading
- Sync reading progress
- Have the next unread books of a series downloaded while you read it, and read downloads removed again (**Settings > Server
  Settings**, both off by default). A comic is only removed when you finished it after switching this on, the server has the book
  and knows that you read it. Your own comics, favorites, and downloads you changed on the device always stay

## StripWolf Server

[StripWolf Server](https://github.com/dapplo/StripWolf-Server) is a Komga-compatible server made for StripWolf. When you add a
server by hand, choose its **Server type**: Komga or StripWolf Server. Pairing (below) always adds a StripWolf Server. The
extras:

- **Pairing instead of typing credentials**: on the server, open your account page and create a pairing code. Scan the QR
  code with the camera app of your phone or tablet (or click the link on a desktop): StripWolf opens and shows the server
  address and a device name. After you confirm, it receives an API key of your account and adds the server. Without a camera,
  choose **Settings > Server Settings > Pair with StripWolf Server** and enter the server address and the short code shown next to the
  QR code (`XXXX-XXXX`). The code works once and only for a few minutes; the API key appears on your account page on the
  server ("StripWolf on <device name>"), where you can revoke it. Pairing again with a server that is already configured
  replaces its API key. StripWolf never connects to the address in a link before you confirm it, and warns about plain
  `http://` addresses (the code and the key would travel unencrypted).
- **A home address**: a server that is reached through the internet can have a second address in your home network, for example
  `192.168.1.20:8342` (**Home address** in the server's settings). StripWolf uses it while you are at home, so the pages don't take
  the detour through the internet, and the server URL everywhere else. The connection is encrypted, and the server has to prove that
  it is yours before the API key is sent, so another device with the same address in another network gets nothing. It needs
  StripWolf Server of December 2026 or later.
- **Help the server (desktop)**: a NAS is slow at searching comics for barcodes and printed ISBNs. Under **Settings > Help a
  server** this computer does that work while StripWolf is open: enter the server's address and a code from its **Helpers** page,
  and say where the server's comics are on this computer, such as a network share. It helps only inside your private network
  unless you allow more.
- **Faster progress sync**: reading progress made offline is sent in one request (last change wins), instead of one request
  per book.
- **What is new**: "Recently Added Books" and "Recently Added Series" show what was added since you last pressed **Mark as
  seen**, from newest to oldest, page by page. The mark is kept on the server, so it counts on all your devices and in the
  browser, and can be undone. An older StripWolf Server (and Komga) shows its latest books and series as before.
- **Upload to server**: any comic on the device (imported, or downloaded from another server) can be sent to a StripWolf
  Server from its comic information (**Share** > "Upload to server"), into a library that takes uploads; the server files it into the
  right series. StripWolf first asks the server whether it already has the comic (the same file, ISBN or barcode) and shows
  the doubles; "Upload anyway" still sends it. The button shows only when a StripWolf Server is configured whose account may
  upload, and never offers the server the comic came from. The upload continues when the dialog is closed.
- **Share**: the comic information has one Share button next to "Read Now". It opens a dialog with every way to pass the
  comic on: "Share with an app…" (the Android/iOS share sheet: chats, mail, AirDrop, cloud drives), "Save a copy…" (any
  folder), "Show in folder" (desktops), "Upload to server", and for a comic from a server its series in the app and its book
  and series pages in the browser.

The server type is stored with the server and decides which API StripWolf uses; it never guesses per request. With a
StripWolf Server every request goes to its own API (`/api/stripwolf/v1/...`), which offers everything Komga's API does plus
the StripWolf extras ("Test connection" shows its version, or warns when the server doesn't answer as a StripWolf Server); the
server keeps `/api/v1` strictly Komga compatible. Komga servers use `/api/v1` as always and are never asked anything
StripWolf-specific. Servers added before StripWolf asked for the type are checked once (`GET /api/stripwolf/v1/capabilities`,
which answers only on StripWolf Server) the next time they are opened, and the result is saved; until then they are used as
Komga.

A StripWolf Server is also faster to keep in sync, on code paths of their own (Komga keeps the ones it always had):

- **Reading progress**: StripWolf remembers the position in the server's change log. The background sync asks only for what
  changed since then (`GET /api/stripwolf/v1/sync?since=...`, usually one small request) instead of listing the books of every
  series with downloaded comics. The first sync, or one the server asks to start over, lists them once as for Komga.
- **Covers**: StripWolf Server names the current cover of every series and book. A cached cover with that name is shown
  without asking the server at all (Komga covers are checked again after an hour), a changed cover is fetched at once, and the
  covers a screen still needs come in one request (`POST /api/stripwolf/v1/thumbnails`) instead of one request each.
- **Catalogue on the device**: StripWolf keeps a copy of every series and book of a StripWolf Server on the device. It is
  filled once in large pages of the same change log (an interrupted first fill continues where it stopped) and then kept
  current with the changes since the last sync, when the Servers tab opens or is refreshed. Libraries, series lists, the books
  of a series and search then come from the device, fast also with many thousands of comics; covers still load only for the
  visible cards. Search ignores case and accents and matches titles, series, numbers, authors and ISBNs. Without a connection
  the saved catalogue is shown (with a note), together with Keep Reading and the newest books and series; downloaded comics
  can be read. When the server asks to start over, the old catalogue stays in use until the new one is complete.

The `stripwolf://` links are registered by the Windows installer, the Linux `install.sh`, the macOS app and the Android and
iOS apps.

## Technology Stack

- **.NET**: Current version 10
- **UI Framework**: Avalonia UI 12.x (cross-platform)
- **MVVM**: CommunityToolkit.Mvvm
- **Storage**: SQLite via sqlite-net-pcl
- **CB(R/T/Z/7) Support**: SharpCompress
- **PDF Support**: PDFiumCore for PDF rendering, SixLabors.ImageSharp for image processing
- **EPUB support**: VerseOne.EPub rendered in a WebView, currently only working on Windows (but not the package one) and Android
- Development is **supported** by AI; using Claude, Copilot and Gemini for brainstorming, discussing and providing prototypes and code. This is not vibe-coding, every part is reviewed for shape & direction and tested. One PR might contain hours of planning and discussing, although sometimes it already is "perfect" for what it does.


## License

GPLv3, see [LICENSE](LICENSE) file for details.
