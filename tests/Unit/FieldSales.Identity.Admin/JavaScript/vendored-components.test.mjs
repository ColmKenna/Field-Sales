// The patched @colmkenna web components in wwwroot/lib (VENDORED-PATCHES.md), and the postinstall copy that must not
// overwrite them.
import assert from 'node:assert/strict';
import {mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync} from 'node:fs';
import {readFile} from 'node:fs/promises';
import {createRequire} from 'node:module';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import test from 'node:test';

const projectRoot = new URL('../../../../src/FieldSales.Identity/src/FieldSales.Identity/', import.meta.url);
const projectRequire = createRequire(new URL('package.json', projectRoot));
const {JSDOM} = projectRequire('jsdom');
const {copyVendored, PATCH_MARKER} = projectRequire('./scripts/copy-vendored.js');

const tabsPath = 'wwwroot/lib/ck-tabs-webcomponent/index.esm.js';
const tablePath = 'wwwroot/lib/ck-responsive-table-webcomponent/index.esm.js';

// The bundles are ES modules; jsdom evaluates classic scripts, so the trailing export is dropped.
async function load(relativePath, body) {
    const source = (await readFile(new URL(relativePath, projectRoot), 'utf8')).replace(/^export .*$/m, '');
    const dom = new JSDOM(`<!doctype html><html><head></head><body>${body}</body></html>`, {runScripts: 'outside-only'});
    dom.window.eval(source);
    return dom.window.document;
}

const tabsMarkup = `
    <ck-tabs aria-label="Client secrets">
        <ck-tab label="Active secrets" active><p>List</p></ck-tab>
        <ck-tab label="Generate &quot;new&quot; secret"><p>Form</p></ck-tab>
        <ck-tab label="History"><p>Log</p></ck-tab>
    </ck-tabs>`;

function key(element, name) {
    element.dispatchEvent(new element.ownerDocument.defaultView.KeyboardEvent('keydown', {key: name, bubbles: true}));
}

test('ck-tabs names its tab list from the host and keeps only the chosen tab in the Tab order', async () => {
    const document = await load(tabsPath, tabsMarkup);
    const shadow = document.querySelector('ck-tabs').shadowRoot;

    const list = shadow.querySelector('.tab-headings');
    assert.equal(list.getAttribute('role'), 'tablist');
    assert.equal(list.getAttribute('aria-label'), 'Client secrets');
    assert.deepEqual([...shadow.querySelectorAll('[role="tab"]')].map(tab => tab.getAttribute('tabindex')), ['0', '-1', '-1']);
    assert.deepEqual([...shadow.querySelectorAll('[role="tabpanel"]')].map(panel => panel.getAttribute('tabindex')), ['0', '0', '0']);
});

test('ck-tabs moves the Tab stop with the chosen tab when arrow keys, Home and End are pressed', async () => {
    const document = await load(tabsPath, tabsMarkup);
    const shadow = document.querySelector('ck-tabs').shadowRoot;
    const tabs = () => [...shadow.querySelectorAll('[role="tab"]')];
    const stops = () => tabs().map(tab => tab.getAttribute('tabindex'));

    key(tabs()[0], 'ArrowRight');
    assert.deepEqual(stops(), ['-1', '0', '-1']);
    assert.equal(tabs()[1].getAttribute('aria-selected'), 'true');
    key(tabs()[1], 'End');
    assert.deepEqual(stops(), ['-1', '-1', '0']);
    key(tabs()[2], 'ArrowRight');
    assert.deepEqual(stops(), ['0', '-1', '-1']);
    key(tabs()[0], 'ArrowLeft');
    assert.deepEqual(stops(), ['-1', '-1', '0']);
    key(tabs()[2], 'Home');
    assert.deepEqual(stops(), ['0', '-1', '-1']);
});

test('ck-tabs escapes a quote in the tab list name', async () => {
    const document = await load(tabsPath, '<ck-tabs label=\'Say "hi"\'><ck-tab label="One">x</ck-tab></ck-tabs>');
    const list = document.querySelector('ck-tabs').shadowRoot.querySelector('[role="tablist"]');
    assert.equal(list.getAttribute('aria-label'), 'Say "hi"');
});

test('ck-tabs forwards aria-labelledby onto the tablist and resolves light-DOM label text', async () => {
    const document = await load(tabsPath, `
        <h2 id="editor-heading">API Resource Settings</h2>
        <ck-tabs aria-labelledby="editor-heading">
            <ck-tab label="Basics" active><p>Form</p></ck-tab>
            <ck-tab label="Secrets"><p>List</p></ck-tab>
        </ck-tabs>`);
    const list = document.querySelector('ck-tabs').shadowRoot.querySelector('[role="tablist"]');
    assert.equal(list.getAttribute('aria-labelledby'), 'editor-heading');
    assert.equal(list.getAttribute('aria-label'), 'API Resource Settings');
});

test('ck-tabs lets a panel grow with its content and rings keyboard focus at 3px', async () => {
    const source = await readFile(new URL(tabsPath, projectRoot), 'utf8');
    assert.doesNotMatch(source, /height:\s*450px/);
    assert.doesNotMatch(source, /\.tab-heading:focus\s*\{/);
    assert.match(source, /\.tab-heading:focus-visible,\s*\.panel:focus-visible\s*\{\s*outline:\s*3px solid var\(--focus-color/);
    assert.doesNotMatch(source, /\.tab-heading:active\s*\{\s*background:\s*var\(--primary-color/);
});

test('ck-responsive-table keeps table roles, column scope, mobile semantics, and its name after it becomes a table', async () => {
    const document = await load(tablePath, `
        <ck-responsive-table mobile-breakpoint="768px" aria-label="Clients">
            <ck-responsive-thead><ck-responsive-col-head>Name</ck-responsive-col-head><ck-responsive-col-head>Actions</ck-responsive-col-head></ck-responsive-thead>
            <ck-responsive-tbody><ck-responsive-row><ck-responsive-col>Web</ck-responsive-col><ck-responsive-col><a href="#" aria-label="Manage Web">Manage</a></ck-responsive-col></ck-responsive-row></ck-responsive-tbody>
        </ck-responsive-table>`);

    const table = document.querySelector('table');
    assert.equal(table.getAttribute('role'), 'table');
    assert.equal(table.getAttribute('aria-label'), 'Clients');
    assert.deepEqual([...table.querySelectorAll('thead, tbody')].map(group => group.getAttribute('role')), ['rowgroup', 'rowgroup']);
    assert.deepEqual([...table.querySelectorAll('tr')].map(row => row.getAttribute('role')), ['row', 'row']);
    assert.deepEqual([...table.querySelectorAll('th')].map(th => [th.getAttribute('role'), th.getAttribute('scope')]),
        [['columnheader', 'col'], ['columnheader', 'col']]);
    assert.deepEqual([...table.querySelectorAll('td')].map(td => td.getAttribute('role')), ['cell', 'cell']);
    assert.equal(table.querySelector('td a').getAttribute('aria-label'), 'Manage Web');
    const mobileLabels = [...table.querySelectorAll('td span.small-screen-only')];
    assert.equal(mobileLabels.length, 2);
    assert.deepEqual(mobileLabels.map(span => span.getAttribute('aria-hidden')), ['true', 'true']);

    const source = await readFile(new URL(tablePath, projectRoot), 'utf8');
    assert.doesNotMatch(source, /thead\s*\{\s*display:\s*none;/);
    assert.match(source, /thead\s*\{[^}]*clip-path:\s*inset\(50%\)/);
});

test('ck-responsive-table renders a caption element when given a caption attribute', async () => {
    const document = await load(tablePath, `
        <ck-responsive-table mobile-breakpoint="768px" caption="Registered Clients">
            <ck-responsive-thead><ck-responsive-col-head>Name</ck-responsive-col-head></ck-responsive-thead>
            <ck-responsive-tbody><ck-responsive-row><ck-responsive-col>Web</ck-responsive-col></ck-responsive-row></ck-responsive-tbody>
        </ck-responsive-table>`);

    const table = document.querySelector('table');
    assert.equal(table.hasAttribute('caption'), false);
    const caption = table.querySelector('caption');
    assert.ok(caption);
    assert.equal(caption.textContent, 'Registered Clients');
    assert.equal(table.firstElementChild, caption);
});

test('both vendored bundles are marked as patched, so npm install keeps them', async () => {
    for (const path of [tabsPath, tablePath]) {
        assert.match(await readFile(new URL(path, projectRoot), 'utf8'), new RegExp(PATCH_MARKER), path);
    }
});

function fixture(destContent) {
    const root = mkdtempSync(join(tmpdir(), 'copy-vendored-'));
    const pkgDir = join(root, 'pkg');
    const destDir = join(root, 'dest');
    mkdirSync(join(pkgDir, 'dist'), {recursive: true});
    writeFileSync(join(pkgDir, 'dist', 'index.esm.js'), 'release');
    if (destContent !== undefined) {
        mkdirSync(destDir, {recursive: true});
        writeFileSync(join(destDir, 'index.esm.js'), destContent);
    }
    const log = {warnings: [], warn(message) { this.warnings.push(message); }, log() {}};
    return {root, pkgDir, destDir, log, read: () => readFileSync(join(destDir, 'index.esm.js'), 'utf8')};
}

test('the postinstall copy keeps a patched copy and says how to replace it', t => {
    const f = fixture(`// ${PATCH_MARKER}: local fixes`);
    t.after(() => rmSync(f.root, {recursive: true, force: true}));

    assert.equal(copyVendored({name: 'test', pkgDir: f.pkgDir, destDir: f.destDir, overwrite: false, log: f.log}), 'kept-patched');
    assert.match(f.read(), new RegExp(PATCH_MARKER));
    assert.match(f.log.warnings[0], /CK_VENDOR_OVERWRITE=1/);
});

test('the postinstall copy replaces an unpatched copy, or a patched one when told to', t => {
    const plain = fixture('older release');
    const forced = fixture(`// ${PATCH_MARKER}`);
    const fresh = fixture(undefined);
    t.after(() => [plain, forced, fresh].forEach(f => rmSync(f.root, {recursive: true, force: true})));

    assert.equal(copyVendored({name: 'test', pkgDir: plain.pkgDir, destDir: plain.destDir, overwrite: false, log: plain.log}), 'copied');
    assert.equal(plain.read(), 'release');
    assert.equal(copyVendored({name: 'test', pkgDir: forced.pkgDir, destDir: forced.destDir, overwrite: true, log: forced.log}), 'copied');
    assert.equal(forced.read(), 'release');
    assert.equal(copyVendored({name: 'test', pkgDir: fresh.pkgDir, destDir: fresh.destDir, overwrite: false, log: fresh.log}), 'copied');
    assert.equal(fresh.read(), 'release');
});

test('the postinstall copy skips quietly when the package or its build is missing', t => {
    const f = fixture('older release');
    t.after(() => rmSync(f.root, {recursive: true, force: true}));

    assert.equal(copyVendored({name: 'test', pkgDir: join(f.root, 'absent'), destDir: f.destDir, log: f.log}), 'missing-package');
    rmSync(join(f.pkgDir, 'dist'), {recursive: true});
    assert.equal(copyVendored({name: 'test', pkgDir: f.pkgDir, destDir: f.destDir, log: f.log}), 'missing-dist');
    assert.equal(f.read(), 'older release');
});
