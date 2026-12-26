// Each open keypad owns its playback. Never queue a blocked beep for later.
const players = new WeakMap();

export function attach(element) {
    if (!element || players.has(element)) return;
    const state = { remaining: 0, version: 0, primed: false };
    players.set(element, state);
    state.observer = new MutationObserver(() => {
        if (!element.isConnected) detach(element);
    });
    state.observer.observe(document.body, { childList: true, subtree: true });
    element.volume = 0.45;
    state.unlock = () => {
        if (!element.isConnected) return detach(element);
        if (!state.primed && !state.remaining) void enable(element);
    };
    document.addEventListener("pointerup", state.unlock);
    document.addEventListener("keydown", state.unlock);
    element.onended = () => {
        if (!element.isConnected) return detach(element);
        if (state.remaining > 0 && --state.remaining > 0) {
            element.currentTime = 0;
            element.play().catch(() => { state.remaining = 0; });
        }
    };
}

export async function enable(element) {
    const state = players.get(element);
    if (!state) return false;
    if (state.primed || state.remaining) return true;
    const version = ++state.version;
    element.muted = true;
    try {
        await element.play();
        if (version === state.version) {
            element.pause();
            element.currentTime = 0;
            state.primed = true;
        }
        return true;
    } catch {
        return false;
    } finally {
        if (version === state.version) element.muted = false;
    }
}

export async function play(element, count) {
    const state = players.get(element);
    if (!state || !element.isConnected) return false;
    const version = ++state.version;
    element.pause();
    element.muted = false;
    element.currentTime = 0;
    state.remaining = count;
    if (!count) return true;
    try {
        await element.play();
        state.primed = true;
        return true;
    } catch {
        if (version !== state.version) return true;
        state.primed = false;
        state.remaining = 0;
        return false;
    }
}

export function detach(element) {
    const state = players.get(element);
    if (!state) return;
    ++state.version;
    state.observer.disconnect();
    document.removeEventListener("pointerup", state.unlock);
    document.removeEventListener("keydown", state.unlock);
    element.onended = null;
    element.pause();
    players.delete(element);
}
