// Calls back into .NET when the tab becomes visible again, so notices refresh after the reader returns.
export function watch(target) {
    const handler = () => {
        if (document.visibilityState === "visible") target.invokeMethodAsync("Visible").catch(() => { });
    };
    document.addEventListener("visibilitychange", handler);
    return { dispose: () => document.removeEventListener("visibilitychange", handler) };
}
