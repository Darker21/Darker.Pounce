// Used by ThisBrowser in Alerts/NotificationBrowsers.cs.
const key = 'pounce-browser';

const agent = navigator.userAgent;
// iPads say they're Macs, but Macs have no touch screen.
const ipad = /iPad/.test(agent) || (/Macintosh/.test(agent) && navigator.maxTouchPoints > 1);

function name() {
    const browser = [['Edge', /Edg/], ['Opera', /OPR\//], ['Samsung Internet', /SamsungBrowser/], ['Firefox', /Firefox|FxiOS/],
        ['Chrome', /Chrome|CriOS/], ['Safari', /Safari/]].find(([, found]) => found.test(agent))?.[0] ?? 'Browser';
    const device = ipad ? 'iPad' : [['iPhone', /iPhone/], ['Android', /Android/], ['Windows', /Windows/], ['Chromebook', /CrOS/],
        ['Mac', /Macintosh/], ['Linux', /Linux/]].find(([, found]) => found.test(agent))?.[0];
    return device ? `${browser} on ${device}` : browser;
}

export async function state() {
    const works = 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window;
    const support = !works ? (ipad || /iPhone/.test(agent) ? 'home-screen' : 'none') : Notification.permission === 'denied' ? 'blocked' : 'ready';
    const registration = support === 'ready' ? await navigator.serviceWorker.getRegistration('/') : null;
    // The person may have cleared the permission since, which ends the subscription.
    const subscribed = await registration?.pushManager.getSubscription();
    return { support, name: name(), addedId: subscribed ? localStorage.getItem(key) : null };
}

export async function subscribe(publicKey) {
    try {
        // Must come first, because some browsers only ask straight after a press.
        if (await Notification.requestPermission() !== 'granted') return null;
        await navigator.serviceWorker.register('/service-worker.js');
        const { pushManager } = await navigator.serviceWorker.ready;
        // A new address each time, so whoever added this browser before stops getting alerts here.
        await (await pushManager.getSubscription())?.unsubscribe();
        const { endpoint, keys } = (await pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: publicKey })).toJSON();
        return { endpoint, p256dh: keys.p256dh, auth: keys.auth };
    } catch {
        // Private windows and some browsers refuse. Never log why, because it can include the address.
        return null;
    }
}

export function remember(id) {
    localStorage.setItem(key, id);
}
