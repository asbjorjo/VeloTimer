// Downloads the WebAssembly runtime's files for Blazor.start (loadBootResource). .NET fetches them with "force-cache",
// which accepts any stored response whatever its age, an error included. During a rollout a page from a new pod can ask
// an old pod for a file it doesn't have, and the browser would then replay that stored 404 on every later visit. So a
// failed download is tried again past the browser's cache, which also replaces the stored response.
window.velotimeBootResource = (() => {
    const retryDelays = [0, 500, 2000];
    // The JavaScript modules are imported by URL, so they keep the default loading.
    const downloads = new Set(["assembly", "dotnetwasm", "globalization", "pdb"]);

    async function download(uri, integrity, cache) {
        // With an integrity hash the browser rejects an error response; without one the status has to be checked.
        const response = await fetch(uri, integrity ? { cache, integrity } : { cache });
        if (!response.ok) throw new Error(`Downloading ${uri} failed with status ${response.status}.`);
        return response;
    }

    async function load(uri, integrity) {
        try {
            return await download(uri, integrity, "force-cache");
        } catch (error) {
            let lastError = error;
            for (const delay of retryDelays) {
                if (delay) await new Promise(resolve => setTimeout(resolve, delay));
                try {
                    return await download(uri, integrity, "reload");
                } catch (retryError) {
                    lastError = retryError;
                }
            }
            throw lastError;
        }
    }

    return (type, name, defaultUri, integrity) => downloads.has(type) ? load(defaultUri, integrity) : undefined;
})();
