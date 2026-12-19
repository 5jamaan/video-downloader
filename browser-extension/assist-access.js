const description = document.querySelector("#description");
const grant = document.querySelector("#grant");
const id = location.hash.slice(1);
let origins;

function request(action) {
    return extensionApi.runtime.sendMessage({ type: "assist-access", action, id });
}

languageReady.then(() => {
    translatePage();
    return request("describe");
}).then(job => {
    if (!job) throw new Error();
    origins = job.origins;
    description.textContent = job.host + tr(": allow site access below to prepare the video.");
    grant.disabled = false;
}).catch(() => {
    description.textContent = tr("This request is no longer waiting in the queue.");
});

grant.addEventListener("click", async () => {
    grant.disabled = true;
    try {
        if (await extensionApi.permissions.request({ origins })) {
            const result = await request("granted");
            if (result?.ok) return;
            description.textContent = tr("Could not connect to the download queue.");
        } else {
            description.textContent = tr("Site access was not granted. You can try requesting it again.");
        }
    } catch {
        description.textContent = tr("The site access request could not be completed.");
    }
    grant.disabled = false;
});
