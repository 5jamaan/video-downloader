const list = document.querySelector("#attempts");

async function render() {
    await languageReady;
    translatePage();
    const clock = new Intl.DateTimeFormat(uiLanguage, { dateStyle: "medium", timeStyle: "medium" });
    const records = await extensionApi.storage.local.get(null);
    const attempts = Object.entries(records).filter(([key]) => key.startsWith("attempt:"))
        .map(([, record]) => record).sort((a, b) => b.time - a.time);
    list.replaceChildren();
    if (!attempts.length) {
        const empty = document.createElement("li");
        empty.textContent = tr("No links have been sent yet.");
        list.append(empty);
        return;
    }

    for (const attempt of attempts) {
        const entry = document.createElement("li");
        const title = document.createElement("strong");
        const date = document.createElement("time");
        const result = document.createElement("p");
        const stale = attempt.status === "pending" && Date.now() - attempt.time > 60000;
        entry.dataset.status = stale ? "error" : attempt.status;
        title.textContent = attempt.title;
        date.textContent = clock.format(attempt.time);
        result.textContent = stale ?
            tr("This submission was not confirmed. Check the app queue before retrying.") : attempt.message;
        entry.append(title, date, result);
        list.append(entry);
    }
}

extensionApi.storage.onChanged.addListener(() => render());
render();
