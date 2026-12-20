// Native modal dialogs for the tablet's Blazor screens (WCAG 2.2 SC 2.1.1, 2.4.3, 4.1.2). Blazor opens a dialog by id once it
// is on screen and closes it when it leaves. While open, Tab and Shift+Tab stay inside it and Escape takes the dialog's own
// [data-dialog-cancel] action. On close, focus returns to what opened it, or to <main> when that has gone.
(() => {
    const focusable = "button, [href], input, select, textarea, [tabindex]:not([tabindex='-1'])";
    const prepared = new WeakSet();
    const opened = new Map();
    const actions = dialog => [...dialog.querySelectorAll(focusable)].filter(element => !element.disabled);

    function prepare(dialog) {
        if (prepared.has(dialog)) return;
        dialog.addEventListener("cancel", event => {
            event.preventDefault();
            // Escape follows the same Blazor event path as the dialog's cancel action, and does nothing while that is unavailable.
            const cancel = dialog.querySelector("[data-dialog-cancel]");
            if (cancel && !cancel.disabled) cancel.click();
        });
        dialog.addEventListener("keydown", event => {
            if (event.key !== "Tab") return;
            const within = actions(dialog);
            if (within.length === 0) { event.preventDefault(); return; }
            const first = within[0];
            const last = within[within.length - 1];
            if (event.shiftKey && document.activeElement === first) {
                event.preventDefault();
                last.focus();
            } else if (!event.shiftKey && document.activeElement === last) {
                event.preventDefault();
                first.focus();
            }
        });
        prepared.add(dialog);
    }

    window.tabletDialog = {
        open(id, returnTo) {
            const dialog = document.getElementById(id);
            if (!dialog?.isConnected) return;
            prepare(dialog);
            if (!opened.has(id)) opened.set(id, { dialog, returnTo: returnTo?.isConnected ? returnTo : document.activeElement });
            if (!dialog.open) dialog.showModal();
            (dialog.querySelector("[autofocus]:not(:disabled)") ?? actions(dialog)[0])?.focus();
        },
        close(id) {
            const entry = opened.get(id);
            if (!entry) return;
            opened.delete(id);
            if (entry.dialog.open) entry.dialog.close();
            const back = entry.returnTo?.isConnected && !entry.returnTo.disabled ? entry.returnTo : document.querySelector("main");
            back?.focus({ preventScroll: true });
        }
    };
})();
