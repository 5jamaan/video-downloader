# Privacy and data

- The desktop app stores preferences, queue URLs, download destinations, and completion records locally under the current Windows user account. The extension stores its language and recent submission titles, times, and results in browser extension storage.
- The app contacts your selected media sources and the upstream services needed to obtain tool updates. A requested browser-assisted download can open temporary browser tabs. The extension asks for site access before it inspects sites outside the current tab.
- YouTube session cookies are requested only through the dedicated session action. The app uses a temporary cookie file for the download engine and removes it when the operation finishes. Keep any manually selected cookie file private.
- The application has no analytics or crash-upload service. **Copy diagnostic log** removes HTTP(S) URLs and the current Windows profile path. Review the copied text for private titles and other local paths before sharing it.
- The installer keeps user preferences and queue records on uninstall. Delete those records yourself if you want to clear your local download history.
