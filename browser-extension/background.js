if (typeof importScripts === "function") {
    importScripts("platform.js", "translations.js", "language.js");
}

const downloadMenu = "video-indirici-download";
const sessionMenu = "video-indirici-youtube-session";
const abyssMenu = "video-indirici-abyss";
const abyssToolbarMenu = "video-indirici-abyss-toolbar";
const activityMenu = "video-indirici-activity";
const settingsMenu = "video-indirici-settings";
const batchMenu = "video-indirici-page-videos";
const youtubeOrigin = "https://*.youtube.com/*";
const youtubeAccess = { permissions: ["cookies"], origins: [youtubeOrigin] };
const abyssAccess = { origins: ["https://*.abyssplayer.com/*"] };
const youtubePages = ["https://*.youtube.com/*", "https://youtu.be/*"];
const actionTitle = () => tr("Video Downloader · Send the video on this page");
let sessionPermission;
let sessionTemporary;
let sessionOperations = 0;
let abyssPermission;
let abyssTemporary;
let abyssOperations = 0;

async function configureMenus() {
    await languageReady;
    await extensionMenus.removeAll();
    extensionMenus.create({
        id: batchMenu,
        title: tr("Collect video links on this page"),
        contexts: ["page", "link", "video", "action"],
        documentUrlPatterns: ["https://*/*", "http://*/*"]
    });
    extensionMenus.create({
        id: downloadMenu,
        title: tr("Download with Video Downloader"),
        contexts: ["video", "link", "page"],
        documentUrlPatterns: ["https://*/*", "http://*/*"]
    });
    extensionMenus.create({
        id: sessionMenu,
        title: tr("Download with YouTube session"),
        contexts: ["video", "page"],
        documentUrlPatterns: youtubePages
    });
    extensionMenus.create({
        id: abyssMenu,
        title: tr("Download Abyss stream"),
        contexts: ["video", "page"],
        documentUrlPatterns: abyssAccess.origins
    });
    extensionMenus.create({
        id: abyssToolbarMenu,
        title: tr("Download Abyss stream in this tab"),
        contexts: ["action"]
    });
    extensionMenus.create({ id: activityMenu, title: tr("Submission history"), contexts: ["action"] });
    extensionMenus.create({ id: settingsMenu, title: tr("Settings"), contexts: ["action"] });
    await extensionApi.action.setTitle({ title: actionTitle() });
}

extensionApi.runtime.onInstalled.addListener(configureMenus);
extensionApi.storage.onChanged.addListener((changes, area) => {
    if (area === "local" && changes[languageKey]) configureMenus();
});

function webUrl(value) {
    if (!value) return null;
    try {
        const url = new URL(value);
        return ["https:", "http:"].includes(url.protocol) && !url.username && !url.password ? url : null;
    } catch {
        return null;
    }
}

function youtubeVideo(value) {
    const url = webUrl(value);
    if (!url || url.protocol !== "https:") return false;
    if (url.hostname === "youtu.be") return url.pathname.length > 1;
    return /(^|\.)youtube(?:-nocookie)?\.com$/.test(url.hostname) &&
        (url.pathname === "/watch" && url.searchParams.has("v") ||
         url.pathname === "/playlist" && url.searchParams.has("list") ||
         /^\/(?:shorts|embed|live)\/[^/]+/.test(url.pathname));
}

function abyssPlayer(value) {
    const url = webUrl(value);
    return url?.protocol === "https:" && /(^|\.)abyssplayer\.com$/.test(url.hostname);
}

function abyssPage(value) {
    const url = webUrl(value);
    return abyssPlayer(value) || url?.hostname === "ihavenotv.com" || url?.hostname === "www.ihavenotv.com";
}

// Runs only in the active document, in the extension's isolated world.
function inspectPage() {
    const address = value => {
        if (!value) return null;
        try {
            const url = new URL(value, document.baseURI);
            return ["http:", "https:"].includes(url.protocol) ? url.href : null;
        } catch {
            return null;
        }
    };
    const mediaPath = value => value && /\.(?:m3u8|mpd|mp4|webm|m4v|mov|ogv)$/i.test(new URL(value).pathname);
    const size = element => {
        const bounds = element.getBoundingClientRect();
        return bounds.width * bounds.height;
    };
    const visibleVideos = Array.from(document.querySelectorAll("video")).filter(element => size(element) > 0);
    visibleVideos.sort((left, right) => Number(left.paused) - Number(right.paused) || size(right) - size(left));
    const active = visibleVideos[0];
    const sources = active ? [active.currentSrc, active.getAttribute("src"),
        ...Array.from(active.querySelectorAll("source[src]"), element => element.getAttribute("src"))]
        .map(address).filter(Boolean).slice(0, 3) : [];
    const media = Array.from(new Set(performance.getEntriesByType("resource")
        .map(entry => address(entry.name)).filter(mediaPath)));
    if (active && media.length === 1 && sources.length === 0) sources.push(media[0]);

    const embeds = Array.from(document.querySelectorAll("iframe"))
        .map(element => ({
            size: size(element),
            url: address(element.getAttribute("src")) || address(element.getAttribute("data-src"))
        }))
        .filter(item => item.size > 0 && item.url &&
            (/(^|\.)(?:abyssplayer\.com|abysscdn\.com|abyss\.to|youtube\.com|youtube-nocookie\.com|vimeo\.com|dailymotion\.com|twitch\.tv)$/i.test(new URL(item.url).hostname) ||
             /\/(?:embed|player)(?:\/|$)/i.test(new URL(item.url).pathname)))
        .sort((left, right) => right.size - left.size);
    return { sources, embed: embeds[0]?.url, page: location.href };
}

function safeReferrer(source, referringPage) {
    const url = webUrl(source);
    const referrer = webUrl(referringPage);
    if (!url || !referrer || referrer.protocol === "https:" && url.protocol === "http:") return null;
    return url.origin === referrer.origin ? referrer.origin + referrer.pathname : referrer.origin + "/";
}

async function pageSources(info, tab) {
    const candidates = new Map();
    const add = (value, referringPage) => {
        const url = webUrl(value);
        if (url && !candidates.has(url.href)) {
            candidates.set(url.href, { url: url.href, referer: safeReferrer(url.href, referringPage) });
        }
    };
    const page = info.pageUrl || tab?.url;
    const frame = info.frameUrl;

    if (info.mediaType !== "video" && webUrl(info.linkUrl)) {
        add(info.linkUrl, frame || page);
    } else if (youtubeVideo(page) || youtubeVideo(frame)) {
        add(youtubeVideo(frame) ? frame : page);
    } else {
        add(info.srcUrl, frame || page);
        let found;
        if (Number.isInteger(tab?.id)) {
            try {
                const result = await extensionApi.scripting.executeScript({ target: { tabId: tab.id }, func: inspectPage });
                found = result[0]?.result;
            } catch {
                // The page can have navigated or be a protected browser document.
            }
        }
        const documentPage = page || found?.page;
        if (!frame || frame === documentPage) {
            for (const source of found?.sources || []) add(source, documentPage);
        }
        add(frame, documentPage);
        if (!info.srcUrl || !webUrl(info.srcUrl)) add(found?.embed, documentPage);
        add(documentPage);
    }
    return Array.from(candidates.values()).slice(0, 5);
}

async function showResult(tabId, status, message) {
    const target = Number.isInteger(tabId) && tabId >= 0 ? { tabId } : {};
    const badge = { pending: "…", queued: "…", started: "✓", approval: "?", review: "?", error: "!" };
    const color = { pending: "#49566A", queued: "#385979", started: "#216850", approval: "#8D5B20", review: "#8D5B20", error: "#A33A2F" };
    await Promise.all([
        extensionApi.action.setBadgeText({ ...target, text: badge[status] }),
        extensionApi.action.setBadgeBackgroundColor({ ...target, color: color[status] }),
        extensionApi.action.setTitle({ ...target, title: message ? tr("Video Downloader · ") + message : actionTitle() })
    ]);
}

function pageTitle(tab, info) {
    if (info.mediaType !== "video" && webUrl(info.linkUrl)) return null;
    return tab?.title?.replace(/^\(\d+\)\s*/, "")
        .replace(/\s+-\s+(?:YouTube|watch free online documentaries - ihavenotv\.com)$/i, "")
        .trim().slice(0, 180) || null;
}

function beginAttempt(info, tab, labelOverride) {
    const title = pageTitle(tab, info);
    const link = webUrl(info.linkUrl);
    const path = link?.pathname.split("/").filter(Boolean).at(-1);
    const label = link ? [link.hostname, youtubeVideo(link.href) && link.searchParams.get("v") || path]
        .filter(Boolean).join(" · ").slice(0, 170) : tr("Video link");
    const attempt = { id: crypto.randomUUID(), time: Date.now(), title: labelOverride || title || label,
        suggestedTitle: title, status: "pending", message: tr("Sending to Video Downloader…") };
    attempt.writing = extensionApi.storage.local.set({ ["attempt:" + attempt.id]: {
        id: attempt.id, time: attempt.time, title: attempt.title, status: attempt.status, message: attempt.message
    } }).catch(() => {});
    showResult(tab?.id, attempt.status, attempt.message).catch(() => {});
    return attempt;
}

async function finishAttempt(attempt, tab, reply) {
    if (attempt.done) return;
    attempt.done = true;
    const status = ["started", "queued", "approval", "review"].includes(reply?.status) ? reply.status : reply?.ok ? "queued" : "error";
    const result = { id: attempt.id, time: attempt.time, title: attempt.title, status,
        message: reply?.message || tr("The app did not respond. Check the download queue.") };
    await attempt.writing;
    await Promise.allSettled([
        extensionApi.storage.local.set({ ["attempt:" + attempt.id]: result }),
        showResult(tab?.id, status, result.message),
        status === "started" ? Promise.resolve() : extensionApi.notifications.create(attempt.id, {
            type: "basic", iconUrl: "icon.png", title: tr("Video Downloader · ") + attempt.title,
            message: result.message
        })
    ]);
    try {
        const values = await extensionApi.storage.local.get(null);
        const old = Object.keys(values).filter(key => key.startsWith("attempt:"))
            .sort((a, b) => values[b].time - values[a].time).slice(60);
        if (old.length) await extensionApi.storage.local.remove(old);
    } catch { }
}

async function sendToDesktop(request) {
    for (let attempt = 0; attempt < 2; attempt++) {
        let timeout;
        try {
            const reply = await Promise.race([
                extensionApi.runtime.sendNativeMessage(nativeHost, request),
                new Promise((_, reject) => {
                    timeout = setTimeout(() => reject(new Error(tr("Desktop connection timed out."))), 15000);
                })
            ]);
            if (reply?.status !== "transport") return localizeReply(reply);
        } catch { }
        finally { clearTimeout(timeout); }
    }
    return { message: tr("Video Downloader did not acknowledge the submission. Check the queue before retrying.") };
}

function localizeReply(reply) {
    if (!reply) return reply;
    return { ...reply, message: (uiLanguage === "tr" ? reply.messageTr : reply.messageEn) ?? reply.message };
}

extensionApi.notifications.onClicked.addListener(async notificationId => {
    const reply = await sendToDesktop({ activate: true });
    if (reply?.ok) await extensionApi.notifications.clear(notificationId);
});

async function sendDownload(info, tab, withSession, attempt) {
    let response;
    try {
        const alternatives = await pageSources(info, tab);
        const source = alternatives.shift();
        if (!source) {
            response = { message: tr("No HTTP or HTTPS address was found for this item.") };
        } else {
            const request = { ...source, alternatives, requestId: attempt.id, title: attempt.suggestedTitle };
            if (withSession) {
                if (!youtubeVideo(request.url)) throw new Error(tr("Open a YouTube video page."));
                const stores = await extensionApi.cookies.getAllCookieStores();
                const store = stores.find(item => item.tabIds.includes(tab.id));
                if (!store) throw new Error(tr("The YouTube session for this tab was not found."));
                const cookies = await extensionApi.cookies.getAll({ domain: "youtube.com", storeId: store.id });
                if (!cookies.some(cookie => /^(?:SID|SAPISID|__Secure-[13]PSID)$/.test(cookie.name))) {
                    throw new Error(tr("This browser tab has no signed-in YouTube session."));
                }
                request.sessionCookies = cookies.filter(cookie => !cookie.partitionKey).map(cookie => ({
                    domain: cookie.domain,
                    path: cookie.path,
                    name: cookie.name,
                    value: cookie.value,
                    secure: cookie.secure,
                    hostOnly: cookie.hostOnly,
                    httpOnly: cookie.httpOnly,
                    expires: Math.floor(cookie.expirationDate || 0)
                }));
            }
            response = await sendToDesktop(request);
        }
    } catch (error) {
        response = { message: error.message };
    }
    await finishAttempt(attempt, tab, response);
}

// Runs in the active page and inspects only links already present in its document.
function inspectVideoLinks() {
    const candidates = new Map();
    const address = value => {
        if (!value) return null;
        try {
            const url = new URL(value, document.baseURI);
            if (!/^https?:$/.test(url.protocol) || url.username || url.password) return null;
            url.hash = "";
            return url;
        } catch { return null; }
    };
    const media = /\.(?:mp4|webm|m4v|mov|ogv|avi|mkv|m3u8|mpd)$/i;
    const videoPath = /\/(?:watch|videos?|embed|player|shorts|documentar(?:y|ies))\/[^/]+/i;
    const knownVideo = url => {
        const host = url.hostname;
        const path = url.pathname;
        if (media.test(path)) return true;
        if (/(^|\.)youtube(?:-nocookie)?\.com$/.test(host))
            return path === "/watch" && url.searchParams.has("v") ||
                path === "/playlist" && url.searchParams.has("list") || /^\/(?:shorts|embed|live)\/[^/]+/.test(path);
        if (host === "youtu.be") return path.length > 1;
        if (/(^|\.)vimeo\.com$/.test(host)) return /\/(?:video\/)?\d+(?:\/|$)/.test(path);
        if (/(^|\.)dailymotion\.com$/.test(host)) return /^\/(?:embed\/)?video\/[^/]+/.test(path);
        if (/(^|\.)twitch\.tv$/.test(host)) return /^\/videos\/\d+/.test(path) || host === "clips.twitch.tv" && path.length > 1;
        if (/(^|\.)abyssplayer\.com$/.test(host)) return /^\/[a-z\d_-]+\/?$/i.test(path);
        if (/(^|\.)(?:ihavenotv\.com|watchdocumentaries\.com)$/.test(host))
            return /^\/[a-z\d]+(?:-[a-z\d]+)+\/?$/i.test(path);
        return videoPath.test(path);
    };
    const add = (url, title, uncertain) => {
        if (!url || url.href.length > 8000 || candidates.get(url.href)?.uncertain === false) return;
        candidates.set(url.href, { url: url.href,
            title: title?.replace(/\s+/g, " ").trim().slice(0, 180) || null, uncertain });
    };
    const currentPage = address(location.href)?.href;
    const content = document.querySelector("main, [role='main']");
    for (const element of document.querySelectorAll("a[href], video, iframe[src], iframe[data-src]")) {
        if (element.tagName === "VIDEO") {
            const source = element.currentSrc || element.getAttribute("src") || element.querySelector("source[src]")?.getAttribute("src");
            add(address(source), element.getAttribute("aria-label") || element.getAttribute("title"), false);
            continue;
        }
        if (element.tagName === "IFRAME") {
            const url = address(element.getAttribute("src") || element.getAttribute("data-src"));
            if (url && knownVideo(url)) add(url, element.getAttribute("title"), false);
            continue;
        }
        const url = address(element.href);
        if (!url || url.href === currentPage) continue;
        const title = element.textContent.trim() || element.getAttribute("aria-label") ||
            element.getAttribute("title") || element.querySelector("img[alt]")?.getAttribute("alt");
        const marked = element.hasAttribute("data-video") || element.getAttribute("type")?.startsWith("video/") ||
            element.getAttribute("itemprop")?.split(/\s+/).includes("contentUrl") ||
            /(?:^|\s)(?:videoyu izle|videoyu oynat|watch video|play video)(?:\s|$)/i.test(title || "");
        if (knownVideo(url) || marked) {
            add(url, title, false);
        } else if (title && (!content || content.contains(element)) &&
            !element.closest("nav, header, footer, aside, form, [role='navigation'], [hidden]") &&
            !/\.(?:pdf|zip|jpe?g|png|gif|webp|svg|css|js|exe|docx?)$/i.test(url.pathname) &&
            !/(?:^|\/)(?:login|logout|privacy|contact|about|terms|settings)(?:\/|$)/i.test(url.pathname)) {
            add(url, title, true);
        }
    }
    const sorted = Array.from(candidates.values()).sort((left, right) => Number(left.uncertain) - Number(right.uncertain));
    return { items: sorted.slice(0, 100), total: sorted.length };
}

async function sendPageVideos(info, tab) {
    const attempt = beginAttempt(info, tab, tr("Video links on the page"));
    let response;
    try {
        const page = webUrl(info.frameUrl || info.pageUrl || tab?.url);
        if (!page || !Number.isInteger(tab?.id)) throw new Error(tr("Open a web page to collect links."));
        const target = { tabId: tab.id };
        if (Number.isInteger(info.frameId)) target.frameIds = [info.frameId];
        const [scan] = await extensionApi.scripting.executeScript({ target, func: inspectVideoLinks });
        if (!scan?.result?.items.length) throw new Error(tr("No video links were found on this page."));
        assistWindowId = tab.windowId;
        const request = { requestId: attempt.id, referer: page.origin + page.pathname, items: [],
            assistClient: await prepareAssistClient() };
        const encoder = new TextEncoder();
        let remaining = 120 * 1024;
        for (const item of scan.result.items) {
            if (!webUrl(item.url)) continue;
            remaining -= encoder.encode(JSON.stringify(item)).length + 1;
            if (remaining < 0) break;
            request.items.push(item);
        }
        if (!request.items.length) throw new Error(tr("There are no links to send on this page."));
        response = await sendToDesktop(request);
        if (response?.ok && request.items.length < scan.result.total)
            response.message += tr(" First ") + request.items.length + tr(" links sent.");
    } catch (error) {
        response = { message: error.message || tr("Could not read the links on this page.") };
    }
    await finishAttempt(attempt, tab, response);
}

function findAbyssSource() {
    if (!/(^|\.)abyssplayer\.com$/.test(location.hostname)) return null;
    const players = Object.values(window.videojs?.getPlayers?.() || {}).filter(Boolean);
    const video = document.querySelector("video");
    const liveSources = [video?.currentSrc, ...players.map(player => player.currentSource?.()?.src)]
        .filter(Boolean).map(value => new URL(value, document.baseURI)).filter(url => url.protocol === "https:");
    const direct = liveSources.find(url => /\.(?:mp4|webm|m4v|mov)$/i.test(url.pathname));
    if (direct) return { url: direct.href, page: location.href,
        relay: /\.mp4$/i.test(direct.pathname) &&
            (direct.hostname === "storage.googleapis.com" || direct.origin === location.origin) };

    const candidates = performance.getEntriesByType("resource")
        .map(entry => new URL(entry.name))
        .filter(url => url.origin === location.origin && url.pathname.endsWith(".m3u8"));
    const configured = liveSources.find(url => /\.(?:m3u8|mpd)$/i.test(url.pathname));
    const manifest = configured || candidates.find(url => url.pathname.endsWith("/master.m3u8")) || candidates[0];
    return manifest ? { url: manifest.href, page: location.href,
        relay: manifest.origin === location.origin && manifest.pathname.endsWith(".m3u8") } : null;
}

async function fetchAbyssMedia(url, range, source) {
    if (new URL(url).origin !== location.origin && url !== source) return { status: 403 };
    const response = await fetch(url, {
        credentials: "same-origin", signal: AbortSignal.timeout(25000),
        headers: range ? { Range: range } : {}
    });
    if (!response.ok) return { status: response.status };
    const reader = response.body.getReader();
    const lengthLimit = 4 * 1024 * 1024;
    let length = 0;
    const pieces = [];
    for (let part = await reader.read(); !part.done; part = await reader.read()) {
        length += part.value.length;
        if (length > lengthLimit) {
            await reader.cancel();
            return { status: 413 };
        }
        for (let offset = 0; offset < part.value.length; offset += 16384) {
            pieces.push(String.fromCharCode(...part.value.subarray(offset, offset + 16384)));
        }
    }
    return {
        status: response.status,
        contentType: response.headers.get("content-type")?.split(";")[0],
        contentRange: response.headers.get("content-range"),
        data: btoa(pieces.join(""))
    };
}

async function startAbyssRelay(info, tab, attempt) {
    abyssOperations++;
    let handedOff = false;
    let port;
    const release = async () => {
        abyssOperations--;
        if (abyssOperations === 0) {
            abyssPermission = null;
            if (await abyssTemporary) await extensionApi.permissions.remove(abyssAccess);
        }
    };
    try {
        if (!abyssPermission) {
            abyssTemporary = extensionApi.permissions.contains(abyssAccess).then(granted => !granted);
            abyssPermission = extensionApi.permissions.request(abyssAccess);
        }
        if (!await abyssPermission) {
            await finishAttempt(attempt, tab, { message: tr("Access to the Abyss player was not granted.") });
            return;
        }
        const target = Number.isInteger(info.frameId) && abyssPlayer(info.frameUrl || info.pageUrl)
            ? { tabId: tab.id, frameIds: [info.frameId] }
            : { tabId: tab.id, allFrames: true };
        const frames = await extensionApi.scripting.executeScript({ target, world: "MAIN", func: findAbyssSource });
        const frame = frames.find(item => abyssPlayer(item.result?.page) && webUrl(item.result?.url));
        if (!frame) {
            await finishAttempt(attempt, tab, { message: tr("Play the Abyss video and try again from the player.") });
            return;
        }
        if (!frame.result.relay) {
            const source = frame.result;
            const response = await sendToDesktop({
                url: source.url, displayUrl: source.page, referer: safeReferrer(source.url, source.page),
                requestId: attempt.id, title: attempt.suggestedTitle
            });
            await finishAttempt(attempt, tab, response);
            return;
        }
        port = openAbyssStream(frame, tab.id, { requestId: attempt.id, title: attempt.suggestedTitle },
            message => finishAttempt(attempt, tab, message), release);
        handedOff = true;
    } catch {
        if (port) port.disconnect();
        await finishAttempt(attempt, tab, { message: tr("Could not read the Abyss stream. Play the video and retry from the player.") });
    } finally {
        if (!handedOff) await release();
    }
}

function openAbyssStream(frame, tabId, request, onReply, onClose) {
    const port = extensionApi.runtime.connectNative(nativeHost);
    let acknowledged = false;
    const stopped = removedId => { if (removedId === tabId) port.disconnect(); };
    extensionApi.tabs.onRemoved.addListener(stopped);
    const timeout = setTimeout(() => {
        acknowledged = true;
        onReply({ message: tr("The Abyss connection timed out. Check the queue.") });
        port.disconnect();
    }, 20000);
    port.onDisconnect.addListener(() => {
        clearTimeout(timeout);
        extensionApi.tabs.onRemoved.removeListener(stopped);
        if (!acknowledged)
            onReply({ message: tr("The desktop app did not confirm the Abyss connection. Check the queue.") });
        onClose();
    });
    port.onMessage.addListener(async message => {
        if (!message.fetch) {
            acknowledged = true;
            clearTimeout(timeout);
            onReply(localizeReply(message));
            if (!message.ok) port.disconnect();
            return;
        }
        let result;
        try {
            const outputs = await extensionApi.scripting.executeScript({
                target: { tabId, frameIds: [frame.frameId] },
                world: "MAIN", func: fetchAbyssMedia,
                args: [message.fetch, message.range, frame.result.url]
            });
            result = outputs[0]?.result;
        } catch {
            result = { status: 502 };
        }
        try { port.postMessage(result || { status: 502 }); } catch { }
    });
    try {
        port.postMessage({ ...request, url: frame.result.url, displayUrl: frame.result.page, abyssRelay: true });
    } catch {
        port.disconnect();
    }
    return port;
}

extensionMenus.onClicked.addListener(async (info, tab) => {
    if (info.menuItemId === settingsMenu) {
        await extensionApi.runtime.openOptionsPage();
        return;
    }
    if (info.menuItemId === activityMenu) {
        await extensionApi.tabs.create({ url: extensionApi.runtime.getURL("activity.html") });
        return;
    }
    if (info.menuItemId === batchMenu) {
        await languageReady;
        await sendPageVideos(info, tab);
        return;
    }
    const attempt = beginAttempt(info, tab);
    if (info.menuItemId === abyssMenu || info.menuItemId === abyssToolbarMenu ||
        info.menuItemId === downloadMenu && abyssPage(info.frameUrl || info.pageUrl) && !info.linkUrl) {
        await startAbyssRelay(info, tab, attempt);
        return;
    }
    if (info.menuItemId === downloadMenu) {
        await languageReady;
        await sendDownload(info, tab, false, attempt);
        return;
    }
    if (info.menuItemId !== sessionMenu) return;
    sessionOperations++;
    try {
        if (!sessionPermission) {
            sessionTemporary = Promise.all([
                extensionApi.permissions.contains({ permissions: youtubeAccess.permissions }),
                extensionApi.permissions.contains({ origins: youtubeAccess.origins })
            ]).then(([cookies, origin]) => ({
                permissions: cookies ? [] : youtubeAccess.permissions,
                origins: origin ? [] : youtubeAccess.origins
            }));
            sessionPermission = extensionApi.permissions.request(youtubeAccess);
        }
        if (await sessionPermission)
            await sendDownload(info, tab, true, attempt);
        else
            await finishAttempt(attempt, tab, { message: tr("Access to the YouTube session was not granted.") });
    } catch {
        await finishAttempt(attempt, tab, { message: tr("Could not get permission for the YouTube session.") });
    } finally {
        if (--sessionOperations === 0) {
            sessionPermission = null;
            const temporary = await sessionTemporary;
            if (temporary.permissions.length || temporary.origins.length) await extensionApi.permissions.remove(temporary);
        }
    }
});

extensionApi.action.onClicked.addListener(tab => {
    if (abyssPage(tab?.url)) return startAbyssRelay({}, tab, beginAttempt({}, tab));
    return sendToolbarDownload(tab);
});

async function sendToolbarDownload(tab) {
    await languageReady;
    const currentTab = Number.isInteger(tab?.id) && !tab.url ?
        await extensionApi.tabs.get(tab.id).catch(() => tab) : tab;
    return sendDownload({}, currentTab, false, beginAttempt({}, currentTab));
}

if (typeof importScripts === "function") importScripts("assistance.js");
