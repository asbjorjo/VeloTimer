// Links the VeloTime brand in the app bar back to the app's home page, as in the WebUI.
// Home is taken when the WebUI client (velotime.webui) starts sign-in, in this order:
// - the origin of its redirect_uri, when the authorization request carries one;
// - the origin of the referring page: the WebUI sends its request by PAR (pushed authorization request), so the URL
//   has only client_id and request_uri. Needs a realm Referrer-Policy that keeps the origin (strict-origin-when-cross-origin);
// - the Keycloak host without its "auth." label (auth.veloti.me -> veloti.me), which misses only other sport hosts.
// Later pages of the flow (registration, password reset) post back without client_id, so home is kept for the tab in
// sessionStorage. Other clients (third-party apps) get no link.
(() => {
    const webUiClient = "velotime.webui";
    const storageKey = "velotime-home";

    function homeFrom(address) {
        try {
            const url = new URL(address);
            const local = url.hostname === "localhost" || url.hostname === "127.0.0.1";
            return url.origin !== window.location.origin && (url.protocol === "https:" || local) ? `${url.origin}/` : null;
        } catch {
            return null;
        }
    }

    function homeFromRequest() {
        const query = new URLSearchParams(window.location.search);
        if (query.get("client_id") !== webUiClient) {
            return null;
        }
        return homeFrom(query.get("redirect_uri")) ?? homeFrom(document.referrer) ?? homeFromKeycloakHost();
    }

    function homeFromKeycloakHost() {
        const { protocol, hostname } = window.location;
        return protocol === "https:" && hostname.startsWith("auth.") ? `https://${hostname.slice("auth.".length)}/` : null;
    }

    function rememberedHome() {
        try {
            const home = homeFromRequest();
            if (home) {
                window.sessionStorage.setItem(storageKey, home);
                return home;
            }
            return window.sessionStorage.getItem(storageKey);
        } catch {
            return homeFromRequest();
        }
    }

    function linkBrand() {
        const brand = document.getElementById("kc-header-wrapper");
        const home = rememberedHome();
        if (!brand || !home || brand.querySelector("a")) {
            return;
        }
        const link = document.createElement("a");
        link.href = home;
        link.className = "vt-home-link";
        link.append(...brand.childNodes);
        brand.append(link);
    }

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", linkBrand);
    } else {
        linkBrand();
    }
})();
