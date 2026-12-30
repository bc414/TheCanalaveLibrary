// Set up event handlers
const reconnectModal = document.getElementById("components-reconnect-modal");
reconnectModal.addEventListener("components-reconnect-state-changed", handleReconnectStateChanged);

const retryButton = document.getElementById("components-reconnect-button");
retryButton.addEventListener("click", retry);

const resumeButton = document.getElementById("components-resume-button");
resumeButton.addEventListener("click", resume);

// Nothing a page on the server sends by itself makes the session last longer (OnCheckSlidingExpiration in Program.cs), and a
// page that is loaded anew does. So that load waits here for somebody, or a computer left on would never sign its member out,
// and a page in use says so, or its member would be signed out in the middle of it.
let lastUsed = Date.now(); // somebody has just opened the page
let sayUsedFrom = lastUsed + 1800000; // the site renews a session no sooner
let reloadOnceUsed = false;
for (const sign of ["pointerdown", "pointermove", "keydown", "wheel", "visibilitychange"]) {
    window.addEventListener(sign, event => {
        if (document.visibilityState !== "visible") return; // the tab was left, not come back to
        if (sign === "pointermove" && !event.movementX && !event.movementY) return; // the page moved under a still pointer
        lastUsed = Date.now();
        if (reloadOnceUsed) {
            reloadOnceUsed = false;
            location.reload();
        } else if (lastUsed >= sayUsedFrom) {
            sayUsedFrom = lastUsed + 1800000;
            // Not heard while the connection is down: said again when the page is used ten seconds later.
            fetch("/Account/SessionStamp?used", { cache: "no-store" }).catch(() => sayUsedFrom = lastUsed + 10000);
        }
    }, true);
}

async function handleReconnectStateChanged(event) {
    if (event.detail.state === "show") {
        reconnectModal.showModal();
    } else if (event.detail.state === "hide") {
        // Closed after this, so that no save can be pressed ahead of what was typed as the connection dropped.
        await window.canalaveLostChanges?.sendAgain();
        reconnectModal.close();
    } else if (event.detail.state === "failed") {
        document.addEventListener("visibilitychange", retryWhenDocumentBecomesVisible);
    } else if (event.detail.state === "rejected") {
        if (Date.now() - lastUsed < 60000) location.reload();
        else reloadOnceUsed = true;
    }
}

async function retry() {
    document.removeEventListener("visibilitychange", retryWhenDocumentBecomesVisible);

    try {
        // Reconnect will asynchronously return:
        // - true to mean success
        // - false to mean we reached the server, but it rejected the connection (e.g., unknown circuit ID)
        // - exception to mean we didn't reach the server (this can be sync or async)
        const successful = await Blazor.reconnect();
        if (!successful) {
            // We have been able to reach the server, but the circuit is no longer available.
            // We'll reload the page so the user can continue using the app as quickly as possible.
            const resumeSuccessful = await Blazor.resumeCircuit();
            if (!resumeSuccessful) {
                location.reload();
            } else {
                reconnectModal.close();
            }
        }
    } catch (err) {
        // We got an exception, server is currently unavailable
        document.addEventListener("visibilitychange", retryWhenDocumentBecomesVisible);
    }
}

async function resume() {
    try {
        const successful = await Blazor.resumeCircuit();
        if (!successful) {
            location.reload();
        }
    } catch {
        location.reload();
    }
}

async function retryWhenDocumentBecomesVisible() {
    if (document.visibilityState === "visible") {
        await retry();
    }
}
