const languageKey = "displayLanguage";
let uiLanguage = "en";
const languageReady = extensionApi.storage.local.get(languageKey).then(values => {
    uiLanguage = values[languageKey] === "tr" ? "tr" : "en";
}).catch(() => {});

function tr(english) {
    return uiLanguage === "tr" && Object.hasOwn(turkish, english) ? turkish[english] : english;
}

extensionApi.storage.onChanged.addListener((changes, area) => {
    if (area === "local" && changes[languageKey])
        uiLanguage = changes[languageKey].newValue === "tr" ? "tr" : "en";
});

function translatePage() {
    document.documentElement.lang = uiLanguage;
    for (const element of document.querySelectorAll("[data-i18n]"))
        element.textContent = tr(element.dataset.i18n);
}
