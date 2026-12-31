// What a bug report says about the browser: its name and the window size, which decides the layout.
export function browser() {
    return `${navigator.userAgent}, ${window.innerWidth} x ${window.innerHeight} @${window.devicePixelRatio}x`;
}
