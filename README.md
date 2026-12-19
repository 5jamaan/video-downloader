# Video Downloader

Video Downloader is a Windows desktop download queue with an optional browser extension for Google Chrome, Mozilla Firefox, Microsoft Edge, and Brave. Use it with media you are allowed to download.

[Türkçe](README.tr.md) · [Privacy](PRIVACY.md) · [MIT License](LICENSE) · [Third-party tools](THIRD_PARTY_NOTICES.md)

## Install

The Windows x64 beta comes as a per-user installer or a portable ZIP. The package includes the browser extension.

1. Run the Windows x64 setup, or extract the portable package to a folder you can write to.
2. Open `VideoIndirici.exe`. The app checks and downloads required tools from their upstream publishers. Set the default download folder.
3. Optional browser integration: open **Settings → Browser connection**. Choose a browser, then select **Connect browser and open extensions**. The app suggests the Windows default browser when it is supported.
4. Select **Open extension folder** to locate the packaged folder. Choose the installation method for your browser.

   - In Chrome, Edge, and Brave, enable **Developer mode**, select **Load unpacked**, and choose the extension folder.
   - In Firefox 128 or later, select **Load Temporary Add-on** in **This Firefox** and open `manifest.json` from the extension folder. Firefox removes temporary extensions when it closes. Use the same steps to load it again.

5. In the extension’s settings, select **Test desktop connection**.

The desktop app also accepts pasted links without a browser extension. The setup runs without administrator access.

## Use

- Paste URLs on separate lines, or right-click in the browser and select **Download with Video Downloader** or **Collect video links on this page**.
- Review file names and destinations before approving. **Folder for entire list…** sets one destination for a batch.
- Move items using the arrows or the queue context menu. Pause or resume individual downloads. Queue order and approved destinations are saved.
- Adjust parallel downloads, browser tabs, and the desktop language under **Settings**. The extension has its own language setting. English is the default in both, with Turkish available.
- Open **Update results…** to see tools and versions checked at startup. Select a queue row and use **Copy diagnostic log** to copy a report with web URLs and your Windows profile path removed.

Browser assistance opens a limited number of temporary tabs for approved downloads when needed. The queue indicates when site permission or manual playback is required.

## Build and package

Use the Windows PowerShell instructions in [CONTRIBUTING.md](CONTRIBUTING.md). The local package script creates a portable ZIP, a source ZIP, and SHA-256 checksums. With an Inno Setup compiler path, it also builds a per-user Windows setup executable.

See the [beta release notes](CHANGELOG.md) for highlights and package details.
