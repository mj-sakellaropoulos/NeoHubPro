// The virtual table adjusts spacer heights after rendering variable-length messages.
export function attach(host, page, enabled) {
    const viewport = host.querySelector(".mud-table-container");
    const table = viewport.querySelector("table");
    let following = enabled;
    let lastTop = viewport.scrollTop;
    let disposed = false;

    function followTail() {
        if (following && !disposed) {
            viewport.scrollTop = viewport.scrollHeight;
            lastTop = viewport.scrollTop;
        }
    }

    function onScroll() {
        const top = viewport.scrollTop;
        const atBottom = viewport.scrollHeight - viewport.clientHeight - top <= 3;
        const movedUp = top < lastTop;
        lastTop = top;
        if (!enabled || disposed) return;
        if (following ? (!movedUp || atBottom) : !atBottom) return;
        following = atBottom;
        page.invokeMethodAsync("SetReadingHistory", !following).catch(error => {
            if (!disposed) console.warn("Could not update log following", error);
        });
    }

    const resize = new ResizeObserver(followTail);
    resize.observe(table);
    resize.observe(viewport);
    viewport.addEventListener("scroll", onScroll, { passive: true });
    followTail();

    return {
        disable() { enabled = following = false; },
        resume() { enabled = following = true; followTail(); },
        dispose() {
            disposed = true;
            viewport.removeEventListener("scroll", onScroll);
            resize.disconnect();
        }
    };
}
