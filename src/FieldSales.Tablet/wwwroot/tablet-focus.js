// Moves keyboard focus to an element Blazor names by id: the next tab of a tab strip (arrow keys), or the heading of a
// panel that has just opened (WCAG 2.2 SC 2.4.3). If the primary target is absent (e.g. a deleted item), falls back when given.
window.tabletFocus = {
    to(id, fallbackId) {
        const target = document.getElementById(id) ?? (fallbackId ? document.getElementById(fallbackId) : null);
        target?.focus({ preventScroll: false });
    }
};
