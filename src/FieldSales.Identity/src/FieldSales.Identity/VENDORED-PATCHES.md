# Patched vendored web components

The admin console serves two @colmkenna web components from `wwwroot/lib`. Both copies carry accessibility fixes
(WCAG 2.2 AA) that the published packages don't have yet. Each patched `index.esm.js` starts with the marker
`@field-sales-patched`, and `scripts/copy-vendored.js` (run by `npm install` as `postinstall`) keeps a copy with
that marker rather than replacing it from `node_modules`.

## Taking an upstream release

1. Release the fixes below in the package, then raise the version in `package.json`.
2. Run `CK_VENDOR_OVERWRITE=1 npm install` in this folder, so the release replaces the patched copy.
3. Check that the release has every fix, using the tests below, then delete this file's section for that package.

Tests: `npm run test:admin-ui` (`tests/Unit/FieldSales.Identity.Admin/JavaScript/vendored-components.test.mjs`)
and `ConsoleContrastTests` in `tests/Unit/FieldSales.Identity.Admin`.

## @colmkenna/ck-tabs (patched from 1.0.4)

- **Tab list role and name (SC 4.1.2).** The headings container has `role="tablist"`. It forwards the host's
  `aria-label` (or `label`) and `aria-labelledby` attributes, resolving light-DOM `aria-labelledby` text as an
  `aria-label` fallback across the shadow boundary.
- **Roving tabindex (SC 2.1.1).** The chosen tab has `tabindex="0"` and the others `-1`. `setActiveTab` moves it, so
  Tab goes from the chosen tab into its panel and the arrow keys move between tabs.
- **Focusable panels.** Each `role="tabpanel"` has `tabindex="0"`, so a keyboard user can reach and scroll it.
- **No fixed panel height (SC 1.4.4, 1.4.10).** `.panel` had `height: 450px; overflow: hidden` and `.panel-content` had
  `height: 100%` with its own scroll area. Panels now grow with their content.
- **Pressed state contrast (SC 1.4.3).** `.tab-heading:active` drew `--text-light` on `--primary-color`, about 3.9:1
  in the console's theme. It now draws `--tab-text` on `--tab-hover-bg`, with an inset bar in `--primary-color`.
- **Focus ring (SC 2.4.7).** `.tab-heading:focus` drew a 2px outline. It's now `:focus-visible` with a 3px outline in
  `--focus-color`, on tabs and on panels.

## @colmkenna/ck-responsive-table-webcomponent (patched from 1.0.1)

- **Table roles and visually hidden header that survive the mobile layout (SC 1.3.1, 4.1.2).** Below the breakpoint,
  rows and cells are `display: flex`, and browsers then drop their table semantics. The generated elements carry
  explicit roles (`table`, `rowgroup`, `row`, `columnheader`, and `cell`), `thead` is visually hidden instead of
  `display: none` so Safari VoiceOver and other screen readers retain column header associations, and injected
  `.small-screen-only` label spans carry `aria-hidden="true"` to prevent duplicate header announcements.
- **Column header scope.** Each generated `<th>` has `scope="col"`.
- **Table names.** Attributes on `<ck-responsive-table>` (such as `aria-label`) are copied to the `<table>`, and a
  `caption` attribute is rendered as a `<caption>` element inside `<table>`.
