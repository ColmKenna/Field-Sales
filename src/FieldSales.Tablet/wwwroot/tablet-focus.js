// Moves keyboard focus to an element Blazor names by id: the next tab of a tab strip (arrow keys), or the heading of a
// panel that has just opened (WCAG 2.2 SC 2.4.3). A missing element is ignored; the screen may have moved on.
window.tabletFocus = {
    to(id) {
        document.getElementById(id)?.focus({ preventScroll: false });
    }
};
