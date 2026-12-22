// The visitor's sport pick (docs/multi-sport-plan.md, decision 16): remembered until the browser closes, then the
// page reloads so the server renders the new sport's lists, words and palette. Clearing it returns to the host's sport.
window.velotimeSport = (() => {
    const secure = location.protocol === "https:" ? "; Secure" : "";
    // Cookies from before December 2026 lasted a year: writing the pick again makes it end with the browser session.
    const current = document.cookie.split("; ").find(c => c.startsWith("velotime-sport="));
    if (current) document.cookie = `${current}; Path=/; SameSite=Lax${secure}`;
    return { select(sport) {
        document.cookie = sport
            ? `velotime-sport=${encodeURIComponent(sport)}; Path=/; SameSite=Lax${secure}`
            : `velotime-sport=; Path=/; Max-Age=0; SameSite=Lax${secure}`;
        window.location.reload();
    } };
})();
