// Posts the visitor's choice about optional cookies to the BFF and returns the new consent snapshot.
// Throws on any failure; the caller keeps the banner open and says so once.
export async function choose(allow) {
    const tokenResponse = await fetch("/api/antiforgery", { credentials: "same-origin", cache: "no-store" });
    if (!tokenResponse.ok) throw new Error("consent.antiforgery.unavailable");
    const token = await tokenResponse.json();
    const response = await fetch("/consent", {
        method: "POST",
        credentials: "same-origin",
        headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": token },
        body: JSON.stringify({ allow })
    });
    if (!response.ok) throw new Error("consent.save_failed");
    return await response.json();
}
