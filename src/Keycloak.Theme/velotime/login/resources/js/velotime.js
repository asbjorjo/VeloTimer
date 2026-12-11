// Links the VeloTime brand in the app bar back to the app's home page, as in the WebUI.
// The WebUI client starts sign-in with its redirect_uri on the app host the rider came from (veloti.me, skati.me or
// their development hosts), so its origin is home. Later pages of the flow (registration, password reset) post back
// to Keycloak without it, so the origin is kept for the tab in sessionStorage. Other clients (third-party apps) get
// no link: their redirect_uri is not a VeloTime page.
(() => {
    const webUiClient = "velotime.webui";
    const storageKey = "velotime-home";

    function homeFromRequest() {
        const query = new URLSearchParams(window.location.search);
        if (query.get("client_id") !== webUiClient) {
            return null;
        }
        try {
            const redirect = new URL(query.get("redirect_uri"));
            const local = redirect.hostname === "localhost" || redirect.hostname === "127.0.0.1";
            return redirect.protocol === "https:" || local ? `${redirect.origin}/` : null;
        } catch {
            return null;
        }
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
