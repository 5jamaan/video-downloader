const assistClientKey = "brave-assistance-profile";
const assistTabsKey = "brave-assistance-tabs";
const assistSlots = 8;
const assistJobs = new Map();
const assistTabs = new Map();
let assistClientPromise;
let assistPort;
let assistWakeup;
let assistWindowId;
let assistSavedTabs = Promise.resolve();

function prepareAssistClient() {
    if (!assistClientPromise) {
        assistClientPromise = (async () => {
            const stored = await extensionApi.storage.local.get(assistClientKey);
            const id = stored[assistClientKey] || crypto.randomUUID();
            if (!stored[assistClientKey]) await extensionApi.storage.local.set({ [assistClientKey]: id });
            connectAssistance(id);
            return id;
        })().catch(error => {
            assistClientPromise = null;
            throw error;
        });
    }
    return assistClientPromise;
}

function connectAssistance(client) {
    if (assistPort) return;
    clearTimeout(assistWakeup);
    try {
        const port = extensionApi.runtime.connectNative(nativeHost);
        let misses = 0;
        assistPort = port;
        const poll = () => {
            if (assistPort !== port) return;
            try { port.postMessage({ assist: "poll", assistClient: client }); }
            catch { port.disconnect(); }
        };
        port.onMessage.addListener(async reply => {
            if (reply?.ok) misses = 0;
            else misses++;
            try {
                if (reply?.ok || misses >= 2)
                    await reconcileAssistance(client, reply?.ok ? reply.tasks || [] : []);
            }
            finally {
                if (assistPort === port)
                    assistWakeup = setTimeout(poll, reply?.tasks?.length ? 750 : 2500);
            }
        });
        port.onDisconnect.addListener(async () => {
            if (assistPort !== port) return;
            assistPort = null;
            clearTimeout(assistWakeup);
            await reconcileAssistance(client, []);
            assistWakeup = setTimeout(() => connectAssistance(client), 6000);
        });
        poll();
    } catch {
        assistPort = null;
        assistWakeup = setTimeout(() => connectAssistance(client), 6000);
    }
}

function rememberAssistTabs() {
    const snapshot = Array.from(assistTabs.entries());
    assistSavedTabs = assistSavedTabs.catch(() => {})
        .then(() => extensionApi.storage.session.set({ [assistTabsKey]: snapshot })).catch(() => {});
    return assistSavedTabs;
}

function sameAssistPage(url, page) {
    const current = webUrl(url);
    const target = webUrl(page);
    return current && target && current.origin === target.origin;
}

async function closeAssistTab(tabId, page) {
    try {
        const tab = await extensionApi.tabs.get(tabId);
        const url = tab.pendingUrl || tab.url;
        const access = extensionApi.runtime.getURL("assist-access.html");
        if (!url || url === "about:blank" || url.startsWith(access + "#") || sameAssistPage(url, page))
            await extensionApi.tabs.remove(tabId);
    } catch { }
}

async function endAssist(job) {
    job.closed = true;
    if (job.tabCreation) await job.tabCreation.catch(() => {});
    clearTimeout(job.accessDeadline);
    if (job.port) {
        job.port.disconnect();
        job.port = null;
    }
    if (job.tabId != null) {
        const tabId = job.tabId;
        job.tabId = null;
        await closeAssistTab(tabId, job.url);
        assistTabs.delete(tabId);
        await rememberAssistTabs();
    }
}

async function reconcileAssistance(client, tasks) {
    const desired = tasks.filter(task => task.id && webUrl(task.url)).slice(0, assistSlots);
    const removing = [];
    for (const [id, job] of assistJobs) {
        if (!desired.some(task => task.id === id)) {
            assistJobs.delete(id);
            removing.push(endAssist(job));
        }
    }
    await Promise.all(removing);
    for (const task of desired) {
        const current = assistJobs.get(task.id);
        if (current) {
            if (task.focus > current.focus) {
                current.focus = task.focus;
                if (current.tabId != null) focusAssistTab(current.tabId);
            }
            continue;
        }
        const job = { ...task, client, closed: false, tabId: null, port: null };
        assistJobs.set(task.id, job);
        if (task.serving) reportAssist(job, "closed");
        else runAssist(job).catch(() => reportAssist(job, "closed"));
    }
}

function assistRequest(job, action, fields = {}) {
    return { ...fields, assist: action, assistClient: job.client, assistId: job.id };
}

async function reportAssist(job, issue) {
    if (job.closed) return;
    await sendToDesktop(assistRequest(job, "status", { assistIssue: issue }));
}

function assistOrigins(page) {
    const url = webUrl(page);
    const origins = [url.protocol + "//" + url.hostname + "/*"];
    if (abyssPage(page) && !abyssPlayer(page)) origins.push(...abyssAccess.origins);
    return origins;
}

async function focusAssistTab(tabId) {
    try {
        const tab = await extensionApi.tabs.update(tabId, { active: true });
        await extensionApi.windows.update(tab.windowId, { focused: true });
    } catch { }
}

async function makeAssistTab(job, url, active) {
    if (job.closed || assistTabs.size >= assistSlots) return false;
    const options = { url, active };
    if (Number.isInteger(assistWindowId)) options.windowId = assistWindowId;
    let tab;
    try { tab = await extensionApi.tabs.create(options); }
    catch {
        if (options.windowId === undefined || job.closed) return false;
        delete options.windowId;
        tab = await extensionApi.tabs.create(options);
    }
    if (job.closed) {
        await closeAssistTab(tab.id, job.url);
        return false;
    }
    job.tabId = tab.id;
    assistTabs.set(tab.id, job.url);
    await rememberAssistTabs();
    if (!active) await extensionApi.tabs.update(tab.id, { muted: true }).catch(() => {});
    if (job.focus > 0) await focusAssistTab(tab.id);
    return true;
}

async function submissionFromTab(job) {
    const target = { tabId: job.tabId };
    if (abyssPage(job.url)) {
        const frames = await extensionApi.scripting.executeScript({ target: { ...target, allFrames: true },
            world: "MAIN", func: findAbyssSource }).catch(() => []);
        const frame = frames.find(item => abyssPlayer(item.result?.page) && webUrl(item.result?.url));
        if (frame) {
            if (frame.result.relay) return { frame };
            const source = frame.result;
            return { url: source.url, referer: safeReferrer(source.url, source.page) };
        }
    }
    const outputs = await extensionApi.scripting.executeScript({ target: { ...target, allFrames: true }, func: inspectPage })
        .catch(() => extensionApi.scripting.executeScript({ target, func: inspectPage }).catch(() => []));
    const candidates = new Map();
    for (const { result } of outputs) {
        for (const source of result?.sources || []) {
            if (webUrl(source) && !candidates.has(source))
                candidates.set(source, { url: source, referer: safeReferrer(source, result.page || job.url) });
        }
    }
    const embed = outputs[0]?.result?.embed;
    if (!candidates.size && job.focus === 0 && webUrl(embed) && !abyssPlayer(embed))
        candidates.set(embed, { url: embed, referer: safeReferrer(embed, job.url) });
    const [main, ...alternatives] = Array.from(candidates.values()).slice(0, 5);
    return main ? { ...main, alternatives } : null;
}

async function relayAssistedJob(job, frame) {
    return new Promise(resolve => {
        job.port = openAbyssStream(frame, job.tabId, assistRequest(job, "resolved"),
            reply => resolve(Boolean(reply?.ok)), () => {
                job.port = null;
                resolve(false);
                if (job.serving && !job.closed) reportAssist(job, "closed");
            });
    });
}

async function runAssist(job) {
    const permitted = await extensionApi.permissions.contains({ origins: assistOrigins(job.url) });
    if (job.closed) return;
    if (!permitted) {
        if (job.focus === 0) {
            await reportAssist(job, "permission");
            return;
        }
        const access = extensionApi.runtime.getURL("assist-access.html") + "#" + job.id;
        job.tabCreation = makeAssistTab(job, access, true);
        if (!await job.tabCreation) await reportAssist(job, "closed");
        else job.accessDeadline = setTimeout(() => reportAssist(job, "permission"), 5 * 60 * 1000);
        return;
    }
    job.tabCreation = makeAssistTab(job, job.url, job.focus > 0);
    if (!await job.tabCreation) {
        await reportAssist(job, "closed");
        return;
    }
    await waitForPlayer(job);
}

async function waitForPlayer(job) {
    const started = Date.now();
    let reportedPlay = false;
    while (!job.closed) {
        const tab = await extensionApi.tabs.get(job.tabId).catch(() => null);
        if (!tab) {
            await reportAssist(job, "closed");
            return;
        }
        if (sameAssistPage(tab.url, job.url)) {
            const submission = await submissionFromTab(job);
            if (job.closed) return;
            if (submission) {
                job.serving = submission.frame ? await relayAssistedJob(job, submission.frame) :
                    Boolean((await sendToDesktop(assistRequest(job, "resolved", submission)))?.ok);
                if (!job.serving) await reportAssist(job, "transfer");
                return;
            }
        }
        if (!reportedPlay && Date.now() - started >= 18000) {
            await reportAssist(job, "play");
            if (job.focus === 0) return;
            reportedPlay = true;
        }
        if (Date.now() - started >= 5 * 60 * 1000) {
            await reportAssist(job, "closed");
            return;
        }
        await new Promise(resolve => setTimeout(resolve, 850));
    }
}

async function handleAssistAccess(message, sender) {
    const job = assistJobs.get(message.id);
    const access = extensionApi.runtime.getURL("assist-access.html");
    if (!job || job.closed || job.tabId !== sender.tab?.id || sender.url?.split("#")[0] !== access)
        return null;
    const origins = assistOrigins(job.url);
    if (message.action === "describe")
        return { origins, host: webUrl(job.url).hostname };
    if (message.action !== "granted" || job.accessAccepted || !await extensionApi.permissions.contains({ origins }))
        return null;
    job.accessAccepted = true;
    clearTimeout(job.accessDeadline);
    await sendToDesktop(assistRequest(job, "access"));
    if (job.closed) return null;
    await extensionApi.tabs.update(job.tabId, { url: job.url });
    waitForPlayer(job).catch(() => reportAssist(job, "closed"));
    return { ok: true };
}

extensionApi.runtime.onMessage.addListener((message, sender, reply) => {
    if (message?.type !== "assist-access") return;
    handleAssistAccess(message, sender).then(reply, () => reply(null));
    return true;
});

extensionApi.tabs.onRemoved.addListener(tabId => {
    if (!assistTabs.delete(tabId)) return;
    rememberAssistTabs();
    const job = Array.from(assistJobs.values()).find(item => item.tabId === tabId);
    if (job && !job.closed) {
        job.tabId = null;
        reportAssist(job, "closed");
    }
});

(async () => {
    const abandoned = (await extensionApi.storage.session.get(assistTabsKey))[assistTabsKey] || [];
    await Promise.all(abandoned.map(([tabId, page]) => closeAssistTab(tabId, page)));
    await rememberAssistTabs();
    const stored = await extensionApi.storage.local.get(assistClientKey);
    if (stored[assistClientKey]) await prepareAssistClient();
})().catch(() => {});
