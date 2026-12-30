// The app is in English, so do not let Google pick a language from the visitor's location.
const scriptUrl = 'https://accounts.google.com/gsi/client?hl=en';

let scriptLoading = null;
let isInitialized = false;
// Google keeps one callback per page load, but the app moves between pages without reloading.
let current = null;

function loadScript() {
    if (window.google?.accounts?.id) {
        return Promise.resolve();
    }

    scriptLoading ??= new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = scriptUrl;
        script.async = true;
        script.onload = resolve;
        script.onerror = () => {
            script.remove();
            scriptLoading = null;
            reject(new Error('Google sign-in script could not be loaded.'));
        };
        document.head.appendChild(script);
    });
    return scriptLoading;
}

export async function render(container, component, key, clientId) {
    current = { component, key };
    try {
        await loadScript();
    } catch {
        return false;
    }

    if (!isInitialized) {
        window.google.accounts.id.initialize({
            client_id: clientId,
            callback: (response) => current?.component.invokeMethodAsync('HandleCredentialAsync', response.credential)
        });
        isInitialized = true;
    }

    window.google.accounts.id.renderButton(container, {
        type: 'standard',
        theme: 'outline',
        size: 'large',
        text: 'continue_with',
        shape: 'rectangular',
        width: Math.min(400, Math.max(200, container.clientWidth))
    });
    return true;
}

export function release(key) {
    if (current?.key === key) {
        current = null;
    }
}
