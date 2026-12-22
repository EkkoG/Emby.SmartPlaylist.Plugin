import * as React from 'react';
import { createRoot } from 'react-dom/client';
import App from '~/app';
import { dismissToast } from '~/common/helpers/utils';

const rootRegistry: WeakMap<Element, any> =
    (window as any).__smartPlaylistRoots || ((window as any).__smartPlaylistRoots = new WeakMap<Element, any>());

function findRootElement(view?: Element | null): Element | null {
    if (view) {
        return view.querySelector('#smartplaylist-root');
    }
    const appElements = document.querySelectorAll('#smartplaylist-root');
    return appElements.length > 0 ? appElements[appElements.length - 1] : null;
}

function unmountMounted(mounted: { appElement: Element; root: any } | null): void {
    if (!mounted) {
        return;
    }
    const { appElement, root } = mounted;
    if (root) {
        try {
            root.unmount();
        } catch (_err) {
            // Ignore unmount errors if Emby already detached the view.
        }
    }
    if (appElement) {
        rootRegistry.delete(appElement);
    }
}

function mountApp(view?: Element | null, refreshKey = 0): { appElement: Element; root: any } | null {
    const appElement = findRootElement(view);
    if (!appElement) {
        return null;
    }
    let root = rootRegistry.get(appElement);
    if (!root) {
        root = createRoot(appElement);
        rootRegistry.set(appElement, root);
    }
    root.render(<App appId={appElement.getAttribute('data-app-id')} refreshKey={refreshKey} />);
    return { appElement, root };
}

/**
 * Emby plugin view controller constructor (exported as an AMD module).
 *
 * Intentionally omits prototype.onResume and prototype.onPause so Emby 4.9+
 * viewmanager.js mixes in BaseView (providing onBeginResume, onResume, onPause,
 * scroller handling, and header binding) before invoking this constructor.
 */
function SmartPlaylistController(this: any, view?: Element, _params?: any) {
    const self = this;
    let destroyed = false;
    let refreshKey = 0;
    let hasShownOnce = false;
    let mounted = mountApp(view, refreshKey);

    const onViewShow = () => {
        if (destroyed) {
            return;
        }
        if (mounted && !document.contains(mounted.appElement)) {
            unmountMounted(mounted);
            mounted = null;
        }
        if (!mounted) {
            refreshKey += 1;
            mounted = mountApp(view, refreshKey);
        } else if (hasShownOnce) {
            // Refresh cached views on re-entry (e.g., external updates or Emby user switches).
            refreshKey += 1;
            mounted = mountApp(view, refreshKey);
        }
        hasShownOnce = true;
    };

    const onViewHide = () => {
        dismissToast();
    };

    const onViewDestroy = () => {
        if (typeof self.destroy === 'function') {
            self.destroy();
        }
    };

    if (view && typeof view.addEventListener === 'function') {
        view.addEventListener('viewshow', onViewShow);
        view.addEventListener('viewhide', onViewHide);
        view.addEventListener('viewdestroy', onViewDestroy);
    }

    const baseDestroy = typeof self.destroy === 'function' ? self.destroy : null;
    self.destroy = function (this: any) {
        if (destroyed) {
            return;
        }
        destroyed = true;
        dismissToast();
        if (view && typeof view.removeEventListener === 'function') {
            view.removeEventListener('viewshow', onViewShow);
            view.removeEventListener('viewhide', onViewHide);
            view.removeEventListener('viewdestroy', onViewDestroy);
        }
        unmountMounted(mounted);
        mounted = null;
        if (baseDestroy) {
            baseDestroy.apply(self, arguments);
        }
    };
}

// Standalone dev server fallback (outside Emby's AMD RequireJS loader).
if (typeof (window as any).define !== 'function' || !(window as any).define.amd) {
    mountApp(null, 0);
}

export default SmartPlaylistController;
