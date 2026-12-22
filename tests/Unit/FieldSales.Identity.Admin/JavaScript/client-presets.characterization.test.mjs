import assert from 'node:assert/strict';
import {readFile} from 'node:fs/promises';
import {createRequire} from 'node:module';
import test from 'node:test';
import vm from 'node:vm';

const projectRoot = new URL('../../../../src/FieldSales.Identity/src/FieldSales.Identity/', import.meta.url);
// Use the dependencies declared by the Identity host's front-end package.
const {JSDOM} = createRequire(new URL('package.json', projectRoot))('jsdom');

async function loadClientUriRowsScript() {
    const containers = new Map();
    const document = {
        addEventListener() {
        },
        createElement() {
            return {
                className: '',
                style: {},
                innerHTML: '',
                remove() {
                    this.removed = true;
                }
            };
        },
        getElementById(id) {
            return containers.get(id) ?? null;
        },
        querySelectorAll() {
            return [];
        }
    };
    const context = {
        document, window: {}, navigator: {}, setTimeout() {
        }
    };
    const script = await readFile(new URL('wwwroot/js/client-uri-rows.js', projectRoot), 'utf8');
    vm.runInNewContext(script, context);

    return {containers, context};
}

test('addUriRow appends a removable URI input using the supplied binding name and placeholder', async () => {
    const {containers, context} = await loadClientUriRowsScript();
    const rows = [];
    containers.set('redirect-uris', {appendChild: row => rows.push(row)});

    context.addUriRow('redirect-uris', 'Input.RedirectUris', 'https://example.test/signin');

    assert.equal(rows.length, 1);
    assert.equal(rows[0].className, 'uri-input-row');
    assert.match(rows[0].innerHTML, /name="Input.RedirectUris"/);
    assert.match(rows[0].innerHTML, /placeholder="https:\/\/example.test\/signin"/);
    assert.match(rows[0].innerHTML, /removeUriRow\(this\)/);
});

test('addUriRow describes an added row with the group validation message', async () => {
    const {containers, context} = await loadClientUriRowsScript();
    const rows = [];
    containers.set('redirect-uris-container', {appendChild: row => rows.push(row)});
    containers.set('redirect-uris-container-error', {});

    context.addUriRow('redirect-uris-container', 'Input.RedirectUris', 'https://example.test/signin');

    assert.match(rows[0].innerHTML, /aria-describedby="redirect-uris-container-error"/);
});

test('addUriRow omits the description when the group has no message element', async () => {
    const {containers, context} = await loadClientUriRowsScript();
    const rows = [];
    containers.set('redirect-uris-container', {appendChild: row => rows.push(row)});

    context.addUriRow('redirect-uris-container', 'Input.RedirectUris', 'https://example.test/signin');

    assert.doesNotMatch(rows[0].innerHTML, /aria-describedby/);
});

test('removeUriRow removes the closest URI row when one exists', async () => {
    const {context} = await loadClientUriRowsScript();
    const row = {
        removed: false, remove() {
            this.removed = true;
        }
    };

    context.removeUriRow({closest: selector => selector === '.uri-input-row' ? row : null});

    assert.equal(row.removed, true);
});

test('addUriRow uses the supplied ariaLabel for both input and remove button', async () => {
    const {containers, context} = await loadClientUriRowsScript();
    const rows = [];
    containers.set('postlogout-uris-container', {appendChild: row => rows.push(row)});

    context.addUriRow(
        'postlogout-uris-container',
        'Input.PostLogoutRedirectUris',
        'https://example.test/signout',
        'Post-logout redirect URI');

    assert.match(rows[0].innerHTML, /aria-label="Post-logout redirect URI"/);
    assert.match(rows[0].innerHTML, /aria-label="Remove post-logout redirect uri"/);
});

test('removeUriRow moves focus to next row, previous row, or section add button before removal', async () => {
    const script = await readFile(new URL('wwwroot/js/client-uri-rows.js', projectRoot), 'utf8');
    const dom = new JSDOM(`<!doctype html><html><body>
        <fieldset>
            <div id="redirect-uris-container">
                <div class="uri-input-row">
                    <input type="url" id="uri-1" />
                    <button type="button" id="remove-1" onclick="removeUriRow(this)">&times;</button>
                </div>
                <div class="uri-input-row">
                    <input type="url" id="uri-2" />
                    <button type="button" id="remove-2" onclick="removeUriRow(this)">&times;</button>
                </div>
                <div class="uri-input-row">
                    <input type="url" id="uri-3" />
                    <button type="button" id="remove-3" onclick="removeUriRow(this)">&times;</button>
                </div>
            </div>
            <button type="button" class="uri-add-btn" id="add-uri-btn">+ Add Redirect URI</button>
        </fieldset>
    </body></html>`, {runScripts: 'outside-only'});

    dom.window.eval(script);
    const {document} = dom.window;

    // Removing middle row moves focus to next row control (#uri-3)
    document.getElementById('remove-2').focus();
    dom.window.removeUriRow(document.getElementById('remove-2'));
    assert.equal(document.getElementById('uri-2'), null);
    assert.equal(document.activeElement, document.getElementById('uri-3'));

    // Removing last remaining sibling moves focus to previous row control (#uri-1)
    document.getElementById('remove-3').focus();
    dom.window.removeUriRow(document.getElementById('remove-3'));
    assert.equal(document.getElementById('uri-3'), null);
    assert.equal(document.activeElement, document.getElementById('uri-1'));

    // Removing final row moves focus to the section add button instead of document.body
    document.getElementById('remove-1').focus();
    dom.window.removeUriRow(document.getElementById('remove-1'));
    assert.equal(document.getElementById('uri-1'), null);
    assert.equal(document.activeElement, document.getElementById('add-uri-btn'));
});

test('selectPreset reads available presets from application/json script element', async () => {
    const script = await readFile(new URL('wwwroot/js/client-presets.js', projectRoot), 'utf8');
    const dom = new JSDOM(`<!doctype html><html><body>
        <script id="available-presets-data" type="application/json">
            [{"id":"m2m","requirePkce":false,"requireClientSecret":true,"grantTypes":["client_credentials"]}]
        </script>
        <input id="selected-preset-input" value="web" />
        <button class="preset-card" data-preset="m2m"></button>
        <input id="input-require-pkce" type="checkbox" checked />
        <input id="input-require-secret" type="checkbox" />
        <input id="grant-auth-code" type="checkbox" checked />
        <input id="grant-client-creds" type="checkbox" />
        <div id="uri-configuration-section"></div>
    </body></html>`, {runScripts: 'outside-only'});

    dom.window.eval(script);
    dom.window.selectPreset('m2m');

    assert.equal(dom.window.document.getElementById('selected-preset-input').value, 'm2m');
    assert.equal(dom.window.document.getElementById('input-require-pkce').checked, false);
    assert.equal(dom.window.document.getElementById('input-require-secret').checked, true);
    assert.equal(dom.window.document.getElementById('grant-auth-code').checked, false);
    assert.equal(dom.window.document.getElementById('grant-client-creds').checked, true);
    assert.equal(dom.window.document.getElementById('uri-configuration-section').style.display, 'none');
    assert.equal(dom.window.document.querySelector('.preset-card').classList.contains('active'), true);
});

