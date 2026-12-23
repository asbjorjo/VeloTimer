// Live riders on the Facilities map (docs/track-map-plan.md, "Live riders on the Facilities map"): a plain dot per rider,
// without names, on every track that is drawn large enough to see where on it they are. The stream and the riders'
// estimated places come from display-track.js, which the info screens use too.

/** A track shows its riders when its longer side covers this many pixels: by size, so a road course needs less zoom than a velodrome. */
export const MinimumPixels = 150;
const FrameMs = 33;

/** An outline of [longitude, latitude] pairs as display-track.js draws on: flat, with one unit as long both ways. */
export function flatten(track) {
    const middle = track.outline.reduce((sum, point) => sum + point[1], 0) / track.outline.length;
    const shrink = Math.cos(middle * Math.PI / 180);
    // Metre-sized numbers round better than degrees; the origin is the outline's first point.
    const [lon, lat] = track.outline[0];
    const scale = 111_320;
    const xy = track.outline.flatMap(point => [(point[0] - lon) * shrink * scale, (point[1] - lat) * scale]);
    return { id: track.id, closed: track.closed, lap: track.lap, points: track.points, xy, centre: [0, 0],
        toLngLat: (x, y) => [lon + x / scale / shrink, lat + y / scale] };
}

/** Whether a track is in view and drawn large enough. `project` gives a point's pixels in a `width` x `height` map. */
export function visible(track, project, width, height) {
    const pixels = track.outline.map(project);
    const xs = pixels.map(p => p.x), ys = pixels.map(p => p.y);
    const left = Math.min(...xs), right = Math.max(...xs), top = Math.min(...ys), bottom = Math.max(...ys);
    return Math.max(right - left, bottom - top) >= MinimumPixels && right >= 0 && left <= width && bottom >= 0 && top <= height;
}

/**
 * Shows riders on `map`. `riding` is display-track.js, `newMarker` makes a map marker for an element. A facility's stream
 * is open only while one of its tracks is visible and the page is, so nobody uses the relay for riders they cannot see.
 */
export function createLive(map, riding, newMarker, { page = document, nextFrame = requestAnimationFrame, cancelFrame = cancelAnimationFrame,
    clock = () => performance.now() } = {}) {
    let facilities = [];
    let frame = null;
    let lastDrawn = -Infinity;
    const open = new Map(); // facility id -> { feed, tracks, views, dots }

    const close = id => {
        const shown = open.get(id);
        open.delete(id);
        shown.feed.stop();
        for (const dot of shown.dots.values()) dot.marker.remove();
    };

    const draw = () => {
        frame = open.size > 0 ? nextFrame(draw) : null;
        const at = clock();
        if (at - lastDrawn < FrameMs) return;
        lastDrawn = at;
        for (const { feed, tracks, views, dots } of open.values()) {
            const seen = new Set();
            for (const track of tracks) {
                // One track at a time, as each has its own origin. A rider belongs to the track their sample names.
                const riders = new Map([...feed.riders].filter(([, rider]) => {
                    const sample = riding.latestSample(rider);
                    return sample && riding.trackOf(tracks, sample) === track;
                }));
                if (!views.has(track)) views.set(track, new Map());
                for (const rider of riding.locate({ riders }, views.get(track), [track], feed.now())) {
                    seen.add(rider.id);
                    const place = track.toLngLat(rider.place.x, rider.place.y);
                    let dot = dots.get(rider.id);
                    if (dot) dot.marker.setLngLat(place);
                    else {
                        const element = page.createElement('div');
                        element.className = 'vt-map-rider';
                        element.setAttribute('aria-hidden', 'true');
                        // MapLibre sets position and opacity on the marker itself, so the dot is a child.
                        const inner = page.createElement('div');
                        element.appendChild(inner);
                        dots.set(rider.id, dot = { marker: newMarker(element, place), inner });
                    }
                    dot.inner.className = rider.late ? 'vt-map-rider-dot late' : 'vt-map-rider-dot';
                }
            }
            for (const [id, dot] of dots) if (!seen.has(id)) { dot.marker.remove(); dots.delete(id); }
        }
    };

    /** Opens and closes streams for what the map shows now. */
    const update = () => {
        const { clientWidth: width, clientHeight: height } = map.getContainer();
        const wanted = page.hidden ? [] : facilities.filter(facility =>
            facility.tracks.some(track => visible(track, point => map.project(point), width, height)));
        for (const id of [...open.keys()]) if (!wanted.some(facility => facility.id === id)) close(id);
        for (const facility of wanted) {
            if (open.has(facility.id)) continue;
            open.set(facility.id, { feed: riding.connect(facility.id), views: new Map(), dots: new Map(),
                tracks: facility.tracks.map(track => riding.measure(flatten(track))) });
        }
        if (open.size > 0 && frame === null) draw();
    };

    // Only when a move has ended: zooming past a track opens nothing.
    map.on('moveend', update);
    map.on('resize', update);
    page.addEventListener('visibilitychange', update);

    const clear = () => { for (const id of [...open.keys()]) close(id); };
    return {
        /** The facilities to show riders at: `id` and `tracks` (`id`, `closed`, `lap`, `outline`, `points`). */
        set(next) {
            clear();
            facilities = next;
            update();
        },
        dispose() {
            map.off('moveend', update);
            map.off('resize', update);
            page.removeEventListener('visibilitychange', update);
            clear();
            if (frame !== null) cancelFrame(frame);
            frame = null;
        }
    };
}
