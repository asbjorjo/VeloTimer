// My sessions helpers (docs/sprint-breakdown-plan.md): the rider's sprint effort threshold per item, kept on this device.
const key = itemId => `velotime-sprint-max:${itemId}`;

export function loadSprintMax(itemId) {
    try { return window.localStorage.getItem(key(itemId)); } catch { return null; }
}

export function saveSprintMax(itemId, value) {
    try {
        if (value) window.localStorage.setItem(key(itemId), value);
        else window.localStorage.removeItem(key(itemId));
    } catch { /* storage blocked: the threshold lasts for the visit */ }
}
