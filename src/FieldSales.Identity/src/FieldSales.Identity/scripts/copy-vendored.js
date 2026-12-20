// Copies a @colmkenna web component's built bundle from node_modules into wwwroot/lib, where
// Pages/Shared/_AdminLayout.cshtml loads it with <script type="module">.
//
// A copy whose index.esm.js carries PATCH_MARKER holds accessibility fixes that the published package does not have
// yet (VENDORED-PATCHES.md). It is kept, so an npm install cannot silently undo them. Once a release carries the fixes,
// run the install with CK_VENDOR_OVERWRITE=1 to take the release instead.
const fs = require("fs");
const path = require("path");

const PATCH_MARKER = "@field-sales-patched";

function copyVendored({name, pkgDir, destDir, overwrite = process.env.CK_VENDOR_OVERWRITE === "1", log = console}) {
    if (!fs.existsSync(pkgDir)) {
        log.warn(`[${name}] Package not found at ${pkgDir}. Run "npm install" first. Skipping copy.`);
        return "missing-package";
    }

    const distDir = path.join(pkgDir, "dist");
    if (!fs.existsSync(distDir)) {
        log.warn(`[${name}] No dist/ folder found in package. Skipping copy.`);
        return "missing-dist";
    }

    const current = path.join(destDir, "index.esm.js");
    if (!overwrite && fs.existsSync(current) && fs.readFileSync(current, "utf8").includes(PATCH_MARKER)) {
        log.warn(`[${name}] ${current} carries Field Sales patches (VENDORED-PATCHES.md); keeping it. ` +
            "Set CK_VENDOR_OVERWRITE=1 to replace it with the package's copy.");
        return "kept-patched";
    }

    fs.rmSync(destDir, {recursive: true, force: true});
    fs.mkdirSync(destDir, {recursive: true});

    const esmFile = path.join(distDir, "index.esm.js");
    if (fs.existsSync(esmFile)) {
        fs.copyFileSync(esmFile, current);
        log.log(`[${name}] Copied index.esm.js to ${destDir}`);
    } else {
        fs.cpSync(distDir, destDir, {recursive: true});
        log.log(`[${name}] Copied dist assets to ${destDir}`);
    }
    return "copied";
}

module.exports = {copyVendored, PATCH_MARKER};
