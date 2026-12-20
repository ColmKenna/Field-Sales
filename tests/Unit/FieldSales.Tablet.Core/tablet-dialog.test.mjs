import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const source = readFileSync(new URL('../../../src/FieldSales.Tablet/wwwroot/tablet-dialog.js', import.meta.url), 'utf8');

function screen({ autofocus = 0, cancel = 0 } = {}) {
    const elements = new Map();
    const main = { isConnected: true, focus() { document.activeElement = this; } };
    const document = {
        activeElement: null,
        getElementById: id => elements.get(id) ?? null,
        querySelector: selector => (selector === 'main' ? main : null)
    };
    const action = () => ({
        clicks: 0,
        disabled: false,
        isConnected: true,
        click() { this.clicks++; },
        focus() { document.activeElement = this; }
    });
    const actions = [action(), action(), action()];
    const listeners = new Map();
    const dialog = {
        isConnected: true,
        open: false,
        showModals: 0,
        showModal() { this.open = true; this.showModals++; },
        close() { this.open = false; },
        querySelector(selector) {
            if (selector.startsWith('[autofocus]')) return autofocus === null || actions[autofocus].disabled ? null : actions[autofocus];
            if (selector === '[data-dialog-cancel]') return cancel === null ? null : actions[cancel];
            return null;
        },
        querySelectorAll() { return actions; },
        addEventListener(name, callback) {
            if (!listeners.has(name)) listeners.set(name, []);
            listeners.get(name).push(callback);
        },
        emit(name, event) { for (const callback of listeners.get(name) ?? []) callback(event); }
    };
    elements.set('d1', dialog);
    const opener = action();
    const window = {};
    runInNewContext(source, { window, document });
    return { api: window.tabletDialog, dialog, actions, opener, main, document, elements };
}

const escape = () => { const event = { prevented: false, preventDefault() { this.prevented = true; } }; return event; };
const tab = shiftKey => ({ key: 'Tab', shiftKey, prevented: false, preventDefault() { this.prevented = true; } });

test('calls for dialogs Blazor has already removed do nothing', () => {
    const { api, dialog, elements, document } = screen();
    assert.doesNotThrow(() => api.open('missing'));
    assert.doesNotThrow(() => api.close('missing'));
    dialog.isConnected = false;
    api.open('d1');
    assert.equal(dialog.open, false);
    elements.clear();
    assert.doesNotThrow(() => api.close('d1'));
    assert.equal(document.activeElement, null);
});

test('opening shows the dialog modally and focuses its autofocus action', () => {
    const { api, dialog, actions, document } = screen({ autofocus: 1 });
    api.open('d1');
    assert.equal(dialog.open, true);
    assert.equal(document.activeElement, actions[1]);
});

test('opening focuses the first enabled action when nothing asks for focus', () => {
    const { api, actions, document } = screen({ autofocus: null });
    actions[0].disabled = true;
    api.open('d1');
    assert.equal(document.activeElement, actions[1]);
});

test('closing returns focus to the element that had it when the dialog opened', () => {
    const { api, dialog, opener, document } = screen();
    opener.focus();
    api.open('d1');
    api.close('d1');
    assert.equal(dialog.open, false);
    assert.equal(document.activeElement, opener);
});

test('closing returns focus to the element Blazor named, even when another had focus', () => {
    const { api, actions, opener, document } = screen();
    actions[2].focus();
    api.open('d1', opener);
    api.close('d1');
    assert.equal(document.activeElement, opener);
});

test('closing focuses main when the opener has gone or is unavailable', () => {
    const { api, opener, main, document } = screen();
    opener.focus();
    api.open('d1');
    opener.isConnected = false;
    api.close('d1');
    assert.equal(document.activeElement, main);

    const second = screen();
    second.opener.focus();
    second.api.open('d1');
    second.opener.disabled = true;
    second.api.close('d1');
    assert.equal(second.document.activeElement, second.main);
});

test('a second open of the same dialog keeps the first opener and does not show it twice', () => {
    const { api, dialog, actions, opener, document } = screen();
    opener.focus();
    api.open('d1');
    actions[2].focus();
    api.open('d1');
    assert.equal(dialog.showModals, 1);
    api.close('d1');
    assert.equal(document.activeElement, opener);
});

test('Escape takes the cancel action exactly once, even after the dialog is reopened', () => {
    const { api, dialog, actions } = screen({ cancel: 2 });
    api.open('d1');
    api.close('d1');
    api.open('d1');
    const event = escape();
    dialog.emit('cancel', event);
    assert.equal(event.prevented, true);
    assert.equal(actions[2].clicks, 1);
    assert.equal(actions[0].clicks + actions[1].clicks, 0);
});

test('Escape keeps the dialog open and takes no action while the cancel action is unavailable or absent', () => {
    const { api, dialog, actions } = screen({ cancel: 0 });
    api.open('d1');
    actions[0].disabled = true;
    const event = escape();
    dialog.emit('cancel', event);
    assert.equal(event.prevented, true);
    assert.equal(actions[0].clicks, 0);

    const bare = screen({ cancel: null });
    bare.api.open('d1');
    const other = escape();
    bare.dialog.emit('cancel', other);
    assert.equal(other.prevented, true);
    assert.equal(bare.dialog.open, true);
});

test('Tab and Shift+Tab wrap at the dialog boundaries without changing middle navigation', () => {
    const { api, dialog, actions, document } = screen();
    api.open('d1');
    actions[2].focus();
    let event = tab(false);
    dialog.emit('keydown', event);
    assert.equal(event.prevented, true);
    assert.equal(document.activeElement, actions[0]);
    event = tab(true);
    dialog.emit('keydown', event);
    assert.equal(event.prevented, true);
    assert.equal(document.activeElement, actions[2]);
    actions[1].focus();
    event = tab(false);
    dialog.emit('keydown', event);
    assert.equal(event.prevented, false);
    dialog.emit('keydown', { key: 'Enter', preventDefault() { throw new Error('only Tab is handled'); } });
});

test('Tab wraps past disabled actions and stays put when nothing can take focus', () => {
    const { api, dialog, actions, document } = screen();
    api.open('d1');
    actions[2].disabled = true;
    actions[1].focus();
    let event = tab(false);
    dialog.emit('keydown', event);
    assert.equal(document.activeElement, actions[0]);
    for (const action of actions) action.disabled = true;
    event = tab(false);
    dialog.emit('keydown', event);
    assert.equal(event.prevented, true);
});
