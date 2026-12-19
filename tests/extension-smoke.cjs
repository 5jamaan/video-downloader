const assert = require("node:assert/strict");
const fs = require("node:fs");
const vm = require("node:vm");
const path = require("node:path");
const root = path.join(__dirname, "..", "brave-eklentisi");
const read = file => fs.readFileSync(path.join(root, file), "utf8");
const listeners = [];
const state = {
    chrome: { storage: { local: { get: async () => ({}) }, onChanged: { addListener: fn => listeners.push(fn) } } },
    URL
};
vm.createContext(state);
vm.runInContext(read("translations.js") + "\n" + read("language.js"), state);

(async () => {
    await vm.runInContext("languageReady", state);
    assert.equal(vm.runInContext('tr("Settings")', state), "Settings");
    listeners[0]({ displayLanguage: { newValue: "tr" } }, "local");
    assert.equal(vm.runInContext('tr("Settings")', state), "Ayarlar");
    assert.equal(vm.runInContext('tr("Test desktop connection")', state), "Masaüstü bağlantısını test et");
    const manifest = JSON.parse(read("manifest.json"));
    assert.equal(manifest.name, "Video Downloader");
    assert.equal(manifest.options_ui.page, "options.html");
    console.log("PASS extension English default and Turkish settings switch");
})().catch(error => { console.error(error); process.exitCode = 1; });
