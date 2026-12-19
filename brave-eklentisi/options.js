const select = document.querySelector("#language");
const result = document.querySelector("#status");
const save = document.querySelector("#save");
const test = document.querySelector("#test");
languageReady.then(() => {
    translatePage();
    select.value = uiLanguage;
    save.disabled = false;
    test.disabled = false;
});

document.querySelector("#settings").addEventListener("submit", async event => {
    event.preventDefault();
    try {
        await chrome.storage.local.set({ [languageKey]: select.value });
        uiLanguage = select.value;
        translatePage();
        result.textContent = tr("Settings saved.");
    } catch {
        result.textContent = tr("Could not save settings.");
    }
});

const connection = document.querySelector("#connection");
test.addEventListener("click", async () => {
    test.disabled = true;
    connection.textContent = tr("Testing connection…");
    try {
        const reply = await chrome.runtime.sendNativeMessage("com.videoindirici.brave", { testConnection: true });
        connection.textContent = (uiLanguage === "tr" ? reply?.messageTr : reply?.messageEn) ??
            (reply?.ok ? tr("The browser is connected to Video Downloader.") : tr("Connect this browser in the desktop app and try again."));
    } catch {
        connection.textContent = tr("Connect this browser in the desktop app and try again.");
    } finally {
        test.disabled = false;
    }
});
