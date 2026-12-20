// The console sidebar's state for assistive technology (WCAG 2.2 SC 2.4.3, 4.1.2) and its name tips (SC 1.4.13).
import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {createRequire} from 'node:module';
import test from 'node:test';

const projectRoot = new URL('../../../../src/FieldSales.Identity/src/FieldSales.Identity/', import.meta.url);
const {JSDOM} = createRequire(new URL('package.json', projectRoot))('jsdom');
const script = await readFile(new URL('wwwroot/js/admin.js', projectRoot), 'utf8');

const shell = `
    <aside class="sidebar" id="sidebar">
        <nav class="sidebar-scroll" aria-label="Main">
            <a href="/Admin/Clients" class="nav-item" data-tip="Clients"><span class="label">Clients</span></a>
            <a href="/Admin/Keys" class="nav-item" data-tip="Signing keys and rotation"><span class="label">Keys</span></a>
        </nav>
    </aside>
    <header class="header"><button class="burger" id="burger" aria-label="Toggle sidebar" aria-expanded="true" aria-controls="sidebar"></button></header>
    <main id="main"></main>`;

// jsdom has no matchMedia; this one answers the console's 768px query and can be flipped like a resized window.
function mediaQuery(matches) {
    const listeners = [];
    return {
        matches,
        addEventListener: (type, listener) => listeners.push(listener),
        set(next) { this.matches = next; listeners.forEach(listener => listener({matches: next})); }
    };
}

async function open({mobile = false, collapsed = false} = {}) {
    const dom = new JSDOM(`<!doctype html><html><body>${shell}</body></html>`, {url: 'https://admin.test/Admin', runScripts: 'outside-only'});
    const media = mediaQuery(mobile);
    dom.window.matchMedia = () => media;
    if (collapsed) dom.window.localStorage.setItem('admin_sidebar_collapsed', 'true');
    const ready = new Promise(resolve => dom.window.document.addEventListener('DOMContentLoaded', resolve, {once: true}));
    dom.window.eval(script);
    await ready;
    const document = dom.window.document;
    return {
        dom, media, document,
        burger: document.getElementById('burger'),
        sidebar: document.getElementById('sidebar'),
        tip: () => document.querySelector('.tip'),
        key: name => document.activeElement.dispatchEvent(new dom.window.KeyboardEvent('keydown', {key: name, bubbles: true})),
        wait: ms => new Promise(resolve => dom.window.setTimeout(resolve, ms))
    };
}

test('on a wide screen the burger reports the full sidebar, and collapsing to icons keeps it reachable', async () => {
    const page = await open();
    assert.equal(page.burger.getAttribute('aria-expanded'), 'true');
    assert.equal(page.sidebar.hasAttribute('inert'), false);

    page.burger.click();
    assert.equal(page.burger.getAttribute('aria-expanded'), 'false');
    assert.equal(page.sidebar.hasAttribute('inert'), false);
});

test('on a phone the off-screen sidebar is inert until the burger slides it in', async () => {
    const page = await open({mobile: true});
    assert.equal(page.burger.getAttribute('aria-expanded'), 'false');
    assert.equal(page.sidebar.hasAttribute('inert'), true);

    page.burger.click();
    assert.equal(page.burger.getAttribute('aria-expanded'), 'true');
    assert.equal(page.sidebar.hasAttribute('inert'), false);
});

test('escape closes the phone sidebar and returns focus to the burger', async () => {
    const page = await open({mobile: true, collapsed: true});
    const link = page.sidebar.querySelector('a');
    link.focus();

    page.key('Escape');
    assert.equal(page.sidebar.hasAttribute('inert'), true);
    assert.equal(page.burger.getAttribute('aria-expanded'), 'false');
    assert.equal(page.document.activeElement, page.burger);
});

test('escape on a wide screen leaves the sidebar alone', async () => {
    const page = await open({collapsed: true});
    page.sidebar.querySelector('a').focus();
    page.key('Escape');
    assert.equal(page.document.body.classList.contains('collapsed'), true);
    assert.equal(page.burger.getAttribute('aria-expanded'), 'false');
});

test('resizing across the breakpoint updates the sidebar state', async () => {
    const page = await open();
    page.media.set(true);
    assert.equal(page.sidebar.hasAttribute('inert'), true);
    assert.equal(page.burger.getAttribute('aria-expanded'), 'false');
    page.media.set(false);
    assert.equal(page.sidebar.hasAttribute('inert'), false);
    assert.equal(page.burger.getAttribute('aria-expanded'), 'true');
});

test('a name tip stays while the pointer moves onto it, and escape dismisses it', async () => {
    const page = await open({collapsed: true});
    const keys = page.sidebar.querySelectorAll('a')[1];
    const mouse = (element, type) => element.dispatchEvent(new page.dom.window.MouseEvent(type));

    mouse(keys, 'mouseenter');
    assert.equal(page.tip().getAttribute('role'), 'tooltip');
    assert.equal(page.tip().classList.contains('show'), true);
    assert.equal(keys.getAttribute('aria-describedby'), 'admin-tip');

    mouse(keys, 'mouseleave');
    mouse(page.tip(), 'mouseenter');
    await page.wait(200);
    assert.equal(page.tip().classList.contains('show'), true);

    page.key('Escape');
    assert.equal(page.tip().classList.contains('show'), false);
    assert.equal(keys.hasAttribute('aria-describedby'), false);
});

test('a name tip hides once the pointer has left both the link and the tip', async () => {
    const page = await open({collapsed: true});
    const clients = page.sidebar.querySelector('a');
    const mouse = (element, type) => element.dispatchEvent(new page.dom.window.MouseEvent(type));

    mouse(clients, 'mouseenter');
    assert.equal(clients.hasAttribute('aria-describedby'), false, 'a tip that repeats the name does not describe it');
    mouse(clients, 'mouseleave');
    await page.wait(200);
    assert.equal(page.tip().classList.contains('show'), false);
});
