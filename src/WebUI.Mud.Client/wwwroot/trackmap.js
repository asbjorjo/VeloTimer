// Map for course layouts (docs/track-map-plan.md): MapLibre GL JS, loaded on first use from the vendored copy in
// lib/maplibre-gl. The .NET TrackMap component owns all state; this module draws what it is given (setOverlay) and
// reports clicks and drags back (MapClicked, VertexMoved, HandleMoved, PinMoved, PlaceClicked).

let library;

function loadLibrary() {
    if (!library) {
        const css = new URL('./lib/maplibre-gl/maplibre-gl.css', import.meta.url).href;
        if (!document.querySelector(`link[href="${css}"]`)) {
            const link = document.createElement('link');
            link.rel = 'stylesheet';
            link.href = css;
            document.head.appendChild(link);
        }
        library = import('./lib/maplibre-gl/maplibre-gl.mjs');
    }
    return library;
}

/** Whether this browser can draw the map (MapLibre 6 needs WebGL2). */
export function supported() {
    try {
        const canvas = document.createElement('canvas');
        return !!canvas.getContext('webgl2');
    } catch {
        return false;
    }
}

function styleFor(basemap, dark) {
    const url = (dark && basemap.darkUrl) || basemap.url;
    if (basemap.kind === 'style') return url;
    return {
        version: 8,
        sources: {
            basemap: {
                type: 'raster',
                tiles: [url],
                tileSize: 256,
                maxzoom: basemap.maxZoom || 19,
                attribution: basemap.attribution || ''
            }
        },
        layers: [{ id: 'basemap', type: 'raster', source: 'basemap' }]
    };
}

function linesData(overlay) {
    return {
        type: 'FeatureCollection',
        features: (overlay.lines || []).map(line => ({
            type: 'Feature',
            properties: { color: line.color },
            geometry: { type: 'LineString', coordinates: line.coordinates }
        }))
    };
}

function element(className, text) {
    const node = document.createElement('div');
    node.className = className;
    if (text) node.textContent = text;
    return node;
}

/**
 * Creates a map in `container`. `options`: basemap, dark, centre ([lon, lat]), zoom, clickable.
 * Returns an object whose methods the component calls.
 */
export async function create(container, dotnet, options) {
    const maplibre = await loadLibrary();
    let basemap = options.basemap;
    let dark = !!options.dark;
    let overlay = { lines: [] };
    let markers = [];
    let disposed = false;
    let live = null;

    const map = new maplibre.Map({
        container,
        style: styleFor(basemap, dark),
        center: options.centre || [10.75, 59.91],
        zoom: options.zoom ?? 15,
        attributionControl: { compact: true },
        cooperativeGestures: false
    });
    map.addControl(new maplibre.NavigationControl({ visualizePitch: false }), 'top-right');
    map.addControl(new maplibre.ScaleControl({ unit: 'metric' }), 'bottom-left');
    map.getCanvas().style.cursor = options.clickable ? 'crosshair' : '';

    const addLayers = () => {
        if (map.getSource('outline')) return;
        map.addSource('outline', { type: 'geojson', data: linesData(overlay) });
        map.addLayer({
            id: 'outline-casing', type: 'line', source: 'outline',
            layout: { 'line-cap': 'round', 'line-join': 'round' },
            paint: { 'line-color': dark ? '#000000' : '#ffffff', 'line-width': 9, 'line-opacity': 0.8 }
        });
        map.addLayer({
            id: 'outline', type: 'line', source: 'outline',
            layout: { 'line-cap': 'round', 'line-join': 'round' },
            paint: { 'line-color': ['get', 'color'], 'line-width': 5 }
        });
    };
    map.on('style.load', addLayers);
    map.on('click', event => {
        if (disposed) return;
        dotnet.invokeMethodAsync('MapClicked', event.lngLat.lng, event.lngLat.lat);
    });

    const drawMarkers = () => {
        // A focused place keeps its focus through the redraw (keyboard users pick pins with Enter).
        const focused = document.activeElement && container.contains(document.activeElement)
            ? document.activeElement.dataset.place : undefined;
        for (const marker of markers) marker.remove();
        markers = [];
        const add = (node, lngLat, settings = {}) => {
            // A click on a marker is not a click on the map (it would add a vertex or move the oval).
            node.addEventListener('click', event => event.stopPropagation());
            const marker = new maplibre.Marker({ element: node, ...settings }).setLngLat(lngLat).addTo(map);
            markers.push(marker);
            return marker;
        };
        for (const arrow of overlay.arrows || []) {
            add(element('vt-map-arrow', '➤'), [arrow.longitude, arrow.latitude],
                { rotation: arrow.bearing - 90, rotationAlignment: 'map' });
        }
        if (overlay.lapLine) {
            add(element('vt-map-lapline'), overlay.lapLine, { rotation: overlay.lapLineBearing || 0, rotationAlignment: 'map' });
        }
        for (const point of overlay.points || []) {
            const node = element(point.timed ? 'vt-map-point timed' : 'vt-map-point');
            node.appendChild(element('vt-map-point-label', point.label));
            node.title = point.label;
            add(node, [point.longitude, point.latitude]);
        }
        (overlay.vertices || []).forEach((vertex, index) => {
            const marker = add(element('vt-map-vertex'), vertex, { draggable: true });
            marker.on('dragend', () => {
                const at = marker.getLngLat();
                dotnet.invokeMethodAsync('VertexMoved', index, at.lng, at.lat);
            });
        });
        for (const handle of overlay.handles || []) {
            const node = element(`vt-map-handle vt-map-handle-${handle.id}`);
            node.title = handle.label;
            node.setAttribute('aria-label', handle.label);
            const marker = add(node, [handle.longitude, handle.latitude], { draggable: true });
            marker.on('dragend', () => {
                const at = marker.getLngLat();
                dotnet.invokeMethodAsync('HandleMoved', handle.id, at.lng, at.lat);
            });
        }
        for (const place of overlay.places || []) {
            const node = document.createElement('button');
            node.type = 'button';
            node.className = 'vt-map-pin vt-map-place';
            node.setAttribute('aria-label', place.label);
            node.dataset.place = place.id;
            node.appendChild(element('vt-map-pin-head'));
            node.appendChild(element('vt-map-place-label', place.label));
            node.addEventListener('click', () => {
                if (!disposed) dotnet.invokeMethodAsync('PlaceClicked', place.id);
            });
            add(node, [place.longitude, place.latitude], { anchor: 'bottom' });
            if (focused === place.id) node.focus();
        }
        if (overlay.pin) {
            // MapLibre positions a marker with its own transform, so the rotated pin head is a child.
            const node = element('vt-map-pin');
            node.appendChild(element('vt-map-pin-head'));
            const marker = add(node, overlay.pin, { draggable: !!overlay.pinDraggable, anchor: 'bottom' });
            marker.on('dragend', () => {
                const at = marker.getLngLat();
                dotnet.invokeMethodAsync('PinMoved', at.lng, at.lat);
            });
        }
    };

    const bounds = () => {
        const all = [];
        for (const line of overlay.lines || []) all.push(...line.coordinates);
        for (const vertex of overlay.vertices || []) all.push(vertex);
        for (const handle of overlay.handles || []) all.push([handle.longitude, handle.latitude]);
        if (overlay.pin) all.push(overlay.pin);
        for (const place of overlay.places || []) all.push([place.longitude, place.latitude]);
        if (all.length === 0) return null;
        const box = new maplibre.LngLatBounds(all[0], all[0]);
        for (const point of all) box.extend(point);
        return box;
    };

    return {
        setOverlay(next, fit) {
            overlay = next || { lines: [] };
            const source = map.getSource('outline');
            if (source) source.setData(linesData(overlay));
            drawMarkers();
            if (fit) this.fit();
        },
        fit() {
            const box = bounds();
            if (!box) return;
            const ne = box.getNorthEast(), sw = box.getSouthWest();
            if (ne.lng === sw.lng && ne.lat === sw.lat) map.jumpTo({ center: ne, zoom: Math.max(map.getZoom(), 16) });
            else map.fitBounds(box, { padding: 48, maxZoom: 18, duration: 0 });
        },
        /** Shows live riders at these facilities (trackmap-live.js), or none. */
        async setLive(facilities) {
            if (!live) {
                if (!facilities || facilities.length === 0) return;
                const [module, riding] = await Promise.all([import('./trackmap-live.js'),
                    import(new URL('./_content/VeloTime.Ui.Tokens/display-track.js', import.meta.url).href)]);
                if (disposed) return;
                live ??= module.createLive(map, riding, (node, lngLat) =>
                    new maplibre.Marker({ element: node, subpixelPositioning: true }).setLngLat(lngLat).addTo(map));
            }
            live.set(facilities || []);
        },
        setBasemap(next, nextDark) {
            basemap = next;
            dark = !!nextDark;
            map.setStyle(styleFor(basemap, dark), { diff: false });
        },
        setClickable(clickable) {
            map.getCanvas().style.cursor = clickable ? 'crosshair' : '';
        },
        centre(longitude, latitude, zoom) {
            map.jumpTo({ center: [longitude, latitude], zoom: zoom ?? map.getZoom() });
        },
        /** Zooms to a box of [longitude, latitude] points (one point: that point at street zoom). */
        show(points) {
            if (!points || points.length === 0) return;
            const box = new maplibre.LngLatBounds(points[0], points[0]);
            for (const point of points) box.extend(point);
            const ne = box.getNorthEast(), sw = box.getSouthWest();
            if (ne.lng === sw.lng && ne.lat === sw.lat) map.easeTo({ center: ne, zoom: 16 });
            else map.fitBounds(box, { padding: 48, maxZoom: 18 });
        },
        resize() {
            map.resize();
        },
        dispose() {
            disposed = true;
            live?.dispose();
            for (const marker of markers) marker.remove();
            markers = [];
            map.remove();
        }
    };
}

