// The address VeloTime sees this browser at, for Admin → Info screens → Who can open. Asked from the browser, because
// the server side of an interactive page has no request of the visitor's to read it from.
export async function clientAddress() {
    try {
        const response = await fetch("/api/admin/displays/client-address", { cache: "no-store" });
        return response.ok ? (await response.json()).address ?? null : null;
    } catch {
        return null;
    }
}
