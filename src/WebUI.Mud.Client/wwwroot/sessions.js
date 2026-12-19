// My sessions helpers (docs/sprint-breakdown-plan.md): the sprint effort threshold per rider and item, kept on this device.
const key = riderItem => `velotime-sprint-max:${riderItem}`;

export function loadSprintMax(riderItem) {
    try { return window.localStorage.getItem(key(riderItem)); } catch { return null; }
}

export function saveSprintMax(riderItem, value) {
    try {
        if (value) window.localStorage.setItem(key(riderItem), value);
        else window.localStorage.removeItem(key(riderItem));
    } catch { /* storage blocked: the threshold lasts for the visit */ }
}
