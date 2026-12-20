// Copies the built ck-responsive-table-webcomponent bundle from node_modules
// into wwwroot so it can be served as a static asset and referenced from
// Pages/Shared/_AdminLayout.cshtml via <script type="module">. A patched copy
// is kept (see copy-vendored.js).
const path = require("path");
const {copyVendored} = require("./copy-vendored");

copyVendored({
    name: "copy-ck-responsive-table",
    pkgDir: path.join(__dirname, "..", "node_modules", "@colmkenna", "ck-responsive-table-webcomponent"),
    destDir: path.join(__dirname, "..", "wwwroot", "lib", "ck-responsive-table-webcomponent"),
});
