import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const source = readFileSync(new URL('../../../src/FieldSales.Tablet/wwwroot/tablet-focus.js', import.meta.url), 'utf8');

function setup(ids = []) {
    const elements = new Map();
    const document = {
        activeElement: null,
        getElementById: id => elements.get(id) ?? null
    };
    for (const id of ids) {
        elements.set(id, { id, focus() { document.activeElement = this; } });
    }
    const window = {};
    runInNewContext(source, { window, document });
    return { api: window.tabletFocus, document, elements };
}

test('focuses primary target when present', () => {
    const { api, document, elements } = setup(['trigger-1', 'sync-heading']);
    api.to('trigger-1', 'sync-heading');
    assert.equal(document.activeElement, elements.get('trigger-1'));
});

test('falls back to fallbackId when primary target is missing', () => {
    const { api, document, elements } = setup(['sync-heading']);
    api.to('deleted-trigger', 'sync-heading');
    assert.equal(document.activeElement, elements.get('sync-heading'));
});

test('does not throw when both primary and fallback targets are missing', () => {
    const { api, document } = setup([]);
    assert.doesNotThrow(() => api.to('missing', 'also-missing'));
    assert.equal(document.activeElement, null);
});
