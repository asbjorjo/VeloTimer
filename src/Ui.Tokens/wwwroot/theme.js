// Theme mode: "system" (default), "light" or "dark". The chosen mode and the resolved
// dark flag live in cookies so the server can render the right palette on first paint.
// The mode is written only when the visitor picks one, the dark flag on every visit. Both are
// session cookies, so they need no consent (see CookieRegister).
// The resolved scheme is also mirrored to data-vt-theme on <html> for the design tokens
// (velotime-tokens.css) whenever the app reads or changes it, so tokens and component
// library palette switch together. The server renders the first value from the dark cookie.
window.velotimeTheme = (() => {
    const modeCookie = "velotime-theme";
    const darkCookie = "velotime-dark";
    const media = window.matchMedia ? window.matchMedia("(prefers-color-scheme: dark)") : null;
    const read = name => document.cookie.split("; ").find(c => c.startsWith(name + "="))?.split("=")[1];
    const write = (name, value) => {
        const secure = location.protocol === "https:" ? "; Secure" : "";
        document.cookie = `${name}=${value}; Path=/; SameSite=Lax${secure}`;
    };
    const mode = () => {
        const value = read(modeCookie);
        return value === "light" || value === "dark" ? value : "system";
    };
    const resolve = value => value === "dark" || (value === "system" && !!media && media.matches);
    let listener = null;
    const apply = dark => document.documentElement.setAttribute("data-vt-theme", dark ? "dark" : "light");
    const sync = () => write(darkCookie, resolve(mode()) ? "1" : "0");
    // Cookies from before December 2026 lasted a year: writing the choice again makes it end with the browser session.
    if (read(modeCookie)) write(modeCookie, mode());
    sync();
    if (media) media.addEventListener("change", () => {
        sync();
        if (listener && mode() === "system") {
            apply(media.matches);
            listener.invokeMethodAsync("SystemChanged", media.matches);
        }
    });
    return {
        state: () => {
            const dark = resolve(mode());
            apply(dark);
            return { mode: mode(), dark };
        },
        set: value => {
            write(modeCookie, value === "light" || value === "dark" ? value : "system");
            sync();
            const dark = resolve(mode());
            apply(dark);
            return dark;
        },
        watch: reference => { listener = reference; }
    };
})();
