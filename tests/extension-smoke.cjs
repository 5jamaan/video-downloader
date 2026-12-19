const assert = require("node:assert/strict");
const fs = require("node:fs");
const vm = require("node:vm");
const path = require("node:path");
const root = path.join(__dirname, "..", "browser-extension");
const read = file => fs.readFileSync(path.join(root, file), "utf8");
const listeners = [];
const state = {
    chrome: { storage: { local: { get: async () => ({}) }, onChanged: { addListener: fn => listeners.push(fn) } } },
    URL
};
vm.createContext(state);
const languageScripts = ["platform.js", "translations.js", "language.js"].map(read).join("\n");
vm.runInContext(languageScripts, state);

(async () => {
    await vm.runInContext("languageReady", state);
    assert.equal(vm.runInContext('tr("Settings")', state), "Settings");
    listeners[0]({ displayLanguage: { newValue: "tr" } }, "local");
    assert.equal(vm.runInContext('tr("Settings")', state), "Ayarlar");
    assert.equal(vm.runInContext('tr("Test desktop connection")', state), "Masaüstü bağlantısını test et");
    const manifest = JSON.parse(read("manifest.json"));
    assert.equal(manifest.name, "Video Downloader");
    assert.equal(manifest.options_ui.page, "options.html");
    assert.equal(manifest.background.service_worker, "background.js");
    assert.deepEqual(manifest.background.scripts, ["platform.js", "translations.js", "language.js", "background.js", "assistance.js"]);
    assert.equal(manifest.browser_specific_settings.gecko.id, "video-downloader@5jamaan.github.io");
    const firefox = vm.createContext({ browser: state.chrome, URL });
    vm.runInContext(languageScripts, firefox);
    await vm.runInContext("languageReady", firefox);
    assert.equal(vm.runInContext('tr("Settings")', firefox), "Settings");
    assert.equal(vm.runInContext("nativeHost", firefox), "com.videoindirici.desktop");
    console.log("PASS Chromium and Firefox manifests, English default and Turkish settings switch");
})().catch(error => { console.error(error); process.exitCode = 1; });
