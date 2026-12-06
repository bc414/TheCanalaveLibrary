// Device-local storage behind DeviceStore (SharedUI/DeviceStorage/). localStorage survives circuit
// teardown, network drop, reload and browser crash, and behaves identically under InteractiveServer
// and WASM. Mechanism only: each caller owns its key, its payload and what a refused save means.
// All calls are guarded: localStorage can throw (private browsing, quota) — a failed save returns
// false so the caller can decide whether to care.
window.canalaveDeviceStore = {
    save: function (key, value) {
        try {
            localStorage.setItem(key, value);
            return true;
        } catch {
            return false;
        }
    },
    load: function (key) {
        try {
            return localStorage.getItem(key);
        } catch {
            return null;
        }
    },
    clear: function (key) {
        try {
            localStorage.removeItem(key);
        } catch {
            // Nothing to do — worst case a stale value lingers on the device until the next save.
        }
    }
};
