// Tells .NET when the tab is shown or hidden: notices refresh after the reader returns, and a banner in a background
// tab does not count as seen.
export function watch(target) {
    const report = () => {
        const visible = document.visibilityState === "visible";
        target.invokeMethodAsync(visible ? "Visible" : "Hidden").catch(() => { });
    };
    document.addEventListener("visibilitychange", report);
    if (document.visibilityState !== "visible") report();
    return { dispose: () => document.removeEventListener("visibilitychange", report) };
}
