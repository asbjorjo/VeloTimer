// Theme mode: "system" (default), "light" or "dark". The chosen mode and the resolved
// dark flag live in cookies so the server can render the right palette on first paint.
window.velotimeTheme = (() => {
    const modeCookie = "velotime-theme";
    const darkCookie = "velotime-dark";
    const media = window.matchMedia ? window.matchMedia("(prefers-color-scheme: dark)") : null;
    const read = name => document.cookie.split("; ").find(c => c.startsWith(name + "="))?.split("=")[1];
    const write = (name, value) => {
        const secure = location.protocol === "https:" ? "; Secure" : "";
        document.cookie = `${name}=${value}; Path=/; Max-Age=31536000; SameSite=Lax${secure}`;
    };
    const mode = () => {
        const value = read(modeCookie);
        return value === "light" || value === "dark" ? value : "system";
    };
    const resolve = value => value === "dark" || (value === "system" && !!media && media.matches);
    let listener = null;
    const sync = () => write(darkCookie, resolve(mode()) ? "1" : "0");
    sync();
    if (media) media.addEventListener("change", () => {
        sync();
        if (listener && mode() === "system") listener.invokeMethodAsync("SystemChanged", media.matches);
    });
    return {
        state: () => ({ mode: mode(), dark: resolve(mode()) }),
        set: value => {
            write(modeCookie, value === "light" || value === "dark" ? value : "system");
            sync();
            return resolve(mode());
        },
        watch: reference => { listener = reference; }
    };
})();
