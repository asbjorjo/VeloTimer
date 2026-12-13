// The visitor's sport pick (docs/multi-sport-plan.md, decision 16): remembered on this device for a year, then the
// page reloads so the server renders the new sport's lists, words and palette. Clearing it returns to the host's sport.
window.velotimeSport = {
    select(sport) {
        const secure = location.protocol === "https:" ? "; Secure" : "";
        document.cookie = sport
            ? `velotime-sport=${encodeURIComponent(sport)}; Path=/; Max-Age=31536000; SameSite=Lax${secure}`
            : `velotime-sport=; Path=/; Max-Age=0; SameSite=Lax${secure}`;
        window.location.reload();
    }
};
