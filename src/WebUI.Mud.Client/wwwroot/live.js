// Live page helpers (docs/live-rider-feed-plan.md phase 2): spoken callouts and their per-device settings.
const settingsKey = "velotime-live";

export function speechSupported() {
    return "speechSynthesis" in window && "SpeechSynthesisUtterance" in window;
}

// Speaks the text in the page language, cutting off a callout still being spoken so the newest lap wins.
export function speak(text, lang) {
    if (!speechSupported()) return false;
    window.speechSynthesis.cancel();
    const utterance = new SpeechSynthesisUtterance(text);
    utterance.lang = lang;
    utterance.rate = 1.1;
    window.speechSynthesis.speak(utterance);
    return true;
}

export function loadSettings() {
    try { return window.localStorage.getItem(settingsKey); } catch { return null; }
}

export function saveSettings(value) {
    try { window.localStorage.setItem(settingsKey, value); } catch { /* storage blocked: settings last for the visit */ }
}
