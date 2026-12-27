const COLOR_SCHEMES = {
    midnight: 'dark',
    paper: 'light',
    terminal: 'dark',
    brutalist: 'light'
};

let storageListener = null;
let activeDotNetRef = null;

function safeGet(key) {
    try {
        return window.localStorage.getItem(key);
    } catch {
        return null;
    }
}

function safeSet(key, value) {
    try {
        window.localStorage.setItem(key, value);
    } catch {
        // Ignore storage errors (private mode / blocked storage); DOM still updates.
    }
}

function updateColorSchemeMeta(colorScheme) {
    let meta = document.querySelector('meta[name="color-scheme"]');
    if (!meta) {
        meta = document.createElement('meta');
        meta.setAttribute('name', 'color-scheme');
        document.head.appendChild(meta);
    }
    meta.setAttribute('content', colorScheme === 'light' ? 'light' : 'dark');
}

function applyToDocument(themeId, colorScheme) {
    delete document.documentElement.dataset.miniappRoute;
    document.documentElement.dataset.dashboardTheme = themeId;
    updateColorSchemeMeta(colorScheme || COLOR_SCHEMES[themeId] || 'dark');
}

export function initTheme(dotNetRef, storageKey, validThemeIds, defaultThemeId) {
    dispose();

    const validSet = new Set(Array.isArray(validThemeIds) ? validThemeIds : Object.keys(COLOR_SCHEMES));
    const fallback = validSet.has(defaultThemeId) ? defaultThemeId : 'midnight';
    const stored = safeGet(storageKey);
    const resolved = stored && validSet.has(stored) ? stored : fallback;

    activeDotNetRef = dotNetRef;
    storageListener = (event) => {
        if (event.key !== storageKey || !event.newValue || !validSet.has(event.newValue)) {
            return;
        }
        applyToDocument(event.newValue, COLOR_SCHEMES[event.newValue]);
        if (activeDotNetRef) {
            activeDotNetRef.invokeMethodAsync('OnExternalThemeChanged', event.newValue).catch(() => {});
        }
    };

    window.addEventListener('storage', storageListener);
    return resolved;
}

export function applyTheme(themeId, colorScheme, storageKey) {
    applyToDocument(themeId, colorScheme);
    safeSet(storageKey, themeId);
}

export function enterMiniAppMode() {
    dispose();
    delete document.documentElement.dataset.dashboardTheme;
    document.documentElement.dataset.miniappRoute = 'true';
    updateColorSchemeMeta('dark');
}

export function dispose() {
    if (storageListener) {
        window.removeEventListener('storage', storageListener);
        storageListener = null;
    }
    activeDotNetRef = null;
}
