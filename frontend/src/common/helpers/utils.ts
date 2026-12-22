import { toast } from 'react-toastify';
import 'react-toastify/dist/ReactToastify.css';
import { version } from '~/emby/app.data';

export function utils_configure() {
    // ToastContainer instances in App and Modal manage containers directly with enableMultiContainer.
}

export type ErrorProps = {
    label: string;
    content: any;
    modal: boolean;
    timeout?: number;
};

export function showError(errorProps: ErrorProps): void {
    const m = `${errorProps.label}: ${errorProps.content instanceof Error ? errorProps.content.message : errorProps.content}`;
    toast.error(m, {
        containerId: errorProps.modal ? 'modalToast' : 'appToast',
        autoClose: errorProps.timeout ? errorProps.timeout : false,
        position: 'top-center',
        bodyStyle: {
            zIndex: 1000,
        },
    });
}

export function showInfo(msg: string, modal: boolean) {
    toast(msg, {
        containerId: modal ? 'modalToast' : 'appToast',
    });
}

export function tryParseInt(i: any) {
    if (isNaN(i)) throw Error(i + ' is not a valid number.');

    return parseInt(i);
}

export function buildApiEndpoint(relativePath: string): string {
    const clean = relativePath.replace(/^\.\.\//, '').replace(/^\/+/, '');
    const apiClient = (window as any).ApiClient;
    if (apiClient && typeof apiClient.getUrl === 'function') {
        return apiClient.getUrl(clean);
    }
    return `../${clean}`;
}

export function openUrl(baseUrl: string, newWindow: boolean) {
    const endpoint = buildApiEndpoint(baseUrl);
    const sep = endpoint.indexOf('?') >= 0 ? '&' : '?';
    const params = [
        `v=${encodeURIComponent(version)}`,
        `X-Emby-Client=${encodeURIComponent(window.ApiClient.appName())}`,
        `X-Emby-Device-Name=${encodeURIComponent(window.ApiClient.deviceName())}`,
        `X-Emby-Device-Id=${encodeURIComponent(window.ApiClient.deviceId())}`,
        `X-Emby-Client-Version=${encodeURIComponent(window.ApiClient.appVersion())}`,
        `X-Emby-Token=${encodeURIComponent(window.ApiClient.accessToken())}`,
    ].join('&');
    const url = `${endpoint}${sep}${params}`;
    if (newWindow) {
        window.open(url, '_blank', 'noopener,noreferrer');
    } else {
        window.location.href = url;
    }
}

export const toBase64 = file =>
    new Promise((resolve, reject) => {
        const reader = new FileReader();
        reader.readAsDataURL(file);
        reader.onload = () => resolve(reader.result);
        reader.onerror = error => reject(error);
    });

export const loadLog = (id: string) => {
    try {
        openUrl(`smartplaylist/log/${encodeURIComponent(id)}`, true);
    } catch (e) {
        const msg =
            e instanceof Response
                ? 'Log file for playlist does not exist yet'
                : e instanceof Error
                ? e.message
                : e;

        showError({ label: 'Error loading playlist log', content: msg, modal: false });
    }
};

let hoverTimer: any;
export const showHoverToast = (content, delay = 2000) => {
    clearTimeout(hoverTimer);
    if (!content || content === '') return;

    hoverTimer = setTimeout(() => {
        toast.info(content, {
            containerId: 'appToast',
            toastId: 'smartPlaylistToast-notes-toast',
            position: 'bottom-right',
            autoClose: false,
        });
    }, delay);
};

export const dismissToast = () => {
    clearTimeout(hoverTimer);
    toast.dismiss();
};
