// Kept in step with the 768px media queries in admin.css and the mobile-breakpoint
// attributes on every <ck-responsive-table>. See the note in admin.css for the full set.
const MOBILE_BREAKPOINT = 768;

document.addEventListener('DOMContentLoaded', initializeAdminPage);

function initializeAdminPage() {
    const sidebar = initializeSidebar();

    initializeUserMenu();
    initializeTooltips(sidebar.burger);
    initializeScopeDeletionDialog();
    initializeDialogCloseButtons();
    initializeCopyButtons();
    initializeEditorTabs();
}

function initializeSidebar() {
    const storageKey = 'admin_sidebar_collapsed';
    document.documentElement.classList.remove('sidebar-collapsed-preload');

    const sidebar = document.getElementById('sidebar');
    const burger = document.getElementById('burger');
    const mobile = window.matchMedia?.(`(max-width: ${MOBILE_BREAKPOINT}px)`) ?? {matches: false};

    // "collapsed" means two things. On a wide screen it narrows the sidebar to icons; on a phone the sidebar is
    // off-screen unless "collapsed" slides it in. The burger reports whether the full sidebar shows, and an off-screen
    // sidebar is inert, so Tab and screen readers skip links nobody can see (WCAG 2.2 SC 2.4.3, 4.1.2).
    function syncSidebarState() {
        if (!sidebar) {
            return;
        }

        const collapsed = document.body.classList.contains('collapsed');
        burger?.setAttribute('aria-expanded', String(mobile.matches ? collapsed : !collapsed));
        sidebar.toggleAttribute('inert', mobile.matches && !collapsed);
    }

    function setCollapsed(collapsed) {
        document.body.classList.toggle('collapsed', collapsed);
        document.documentElement.classList.remove('sidebar-collapsed-preload');
        syncSidebarState();

        try {
            localStorage.setItem(storageKey, String(collapsed));
        } catch {
        }
    }

    try {
        if (localStorage.getItem(storageKey) === 'true') {
            document.body.classList.add('collapsed');
        }
    } catch {
    }

    syncSidebarState();
    mobile.addEventListener?.('change', syncSidebarState);

    if (burger) {
        burger.addEventListener('click', () => {
            setCollapsed(!document.body.classList.contains('collapsed'));
        });
    }

    // Escape closes the sidebar where it overlays the page, and returns focus to the burger if it was inside.
    document.addEventListener('keydown', event => {
        if (event.key !== 'Escape' || !sidebar || !mobile.matches || !document.body.classList.contains('collapsed')) {
            return;
        }

        const focusWasInside = sidebar.contains(document.activeElement);
        setCollapsed(false);
        if (focusWasInside) {
            burger?.focus();
        }
    });

    return {burger};
}

function initializeUserMenu() {
    const userMenu = document.getElementById('userMenu');
    const userButton = document.getElementById('userBtn');

    if (!userMenu || !userButton) {
        return;
    }

    // One path for every open and close, so the class the CSS reads and the
    // aria-expanded the button reports can never drift apart.
    function setOpen(open) {
        userMenu.classList.toggle('open', open);
        userButton.setAttribute('aria-expanded', String(open));
    }

    userButton.addEventListener('click', () => {
        setOpen(!userMenu.classList.contains('open'));
    });

    document.addEventListener('click', event => {
        if (!userMenu.contains(event.target)) {
            setOpen(false);
        }
    });

    document.addEventListener('keydown', event => {
        if (event.key !== 'Escape' || !userMenu.classList.contains('open')) {
            return;
        }

        // Closing hides the menu, so focus inside it has to be moved somewhere
        // deliberate rather than being dropped back to the document.
        const closingFocusedMenu = userMenu.contains(document.activeElement);
        setOpen(false);

        if (closingFocusedMenu) {
            userButton.focus();
        }
    });
}

// The collapsed sidebar's name tips (WCAG 2.2 SC 1.4.13): the pointer can move onto a tip without it vanishing, it
// stays until the pointer or focus leaves, and Escape dismisses it without moving either.
function initializeTooltips(burger) {
    const tooltip = document.createElement('div');
    tooltip.className = 'tip';
    tooltip.id = 'admin-tip';
    tooltip.setAttribute('role', 'tooltip');
    document.body.appendChild(tooltip);

    let tooltipTarget;
    let hideTimer;

    function hideTooltip() {
        clearTimeout(hideTimer);
        tooltip.classList.remove('show');
        tooltipTarget?.removeAttribute('aria-describedby');
        tooltipTarget = null;
    }

    // Leaving the target waits a moment, so the pointer can cross the gap onto the tip.
    function hideTooltipSoon() {
        clearTimeout(hideTimer);
        hideTimer = setTimeout(hideTooltip, 150);
    }

    function showTooltip(target) {
        if (!document.body.classList.contains('collapsed') || window.innerWidth <= MOBILE_BREAKPOINT || !target.dataset.tip) {
            return;
        }

        clearTimeout(hideTimer);
        tooltipTarget?.removeAttribute('aria-describedby');
        tooltipTarget = target;
        tooltip.textContent = target.dataset.tip;
        // Only a tip that adds to the target's own name describes it; a repeat of the name would be read twice.
        if (target.textContent.trim() !== target.dataset.tip) {
            target.setAttribute('aria-describedby', tooltip.id);
        }

        const targetBounds = target.getBoundingClientRect();
        tooltip.style.top = `${targetBounds.top + targetBounds.height / 2 - tooltip.offsetHeight / 2}px`;
        tooltip.style.left = `${targetBounds.right + 8}px`;
        tooltip.classList.add('show');
    }

    document.querySelectorAll('[data-tip]').forEach(element => {
        element.addEventListener('mouseenter', () => showTooltip(element));
        element.addEventListener('mouseleave', hideTooltipSoon);
        element.addEventListener('focus', () => showTooltip(element));
        element.addEventListener('blur', hideTooltip);
    });

    tooltip.addEventListener('mouseenter', () => clearTimeout(hideTimer));
    tooltip.addEventListener('mouseleave', hideTooltipSoon);

    document.addEventListener('keydown', event => {
        if (event.key === 'Escape' && tooltip.classList.contains('show')) {
            hideTooltip();
        }
    });

    if (burger) {
        burger.addEventListener('click', hideTooltip);
    }

    document.querySelector('.sidebar-scroll')?.addEventListener('scroll', hideTooltip);
}

function initializeScopeDeletionDialog() {
    document.querySelectorAll('[data-action="delete-scope"]').forEach(button => {
        button.addEventListener('click', () => {
            const dialog = document.getElementById('delete-scope-modal');
            if (!dialog) {
                return;
            }

            const scopeName = button.dataset.deleteName || '';
            const referenceCount = parseInt(button.dataset.referenceCount || '0', 10);
            const isReferenced = referenceCount > 0;

            dialog.querySelector('#delete-scope-modal-name-input').value = scopeName;
            dialog.querySelector('#delete-scope-modal-name-text').textContent = scopeName;
            dialog.querySelector('#delete-scope-modal-blocked-name-text').textContent = scopeName;
            dialog.querySelector('#delete-scope-modal-blocked-count').textContent = referenceCount;
            dialog.querySelector('#delete-scope-modal-message').hidden = isReferenced;
            dialog.querySelector('#delete-scope-modal-blocked-message').hidden = !isReferenced;
            dialog.querySelector('#delete-scope-modal-confirm').disabled = isReferenced;

            dialog.showModal();
        });
    });
}

function initializeDialogCloseButtons() {
    document.querySelectorAll('[data-action="close-modal"]').forEach(button => {
        button.addEventListener('click', () => button.closest('dialog').close());
    });
}

function initializeCopyButtons() {
    document.querySelectorAll('[data-copy-target]').forEach(button => {
        button.addEventListener('click', () => {
            const target = document.getElementById(button.dataset.copyTarget);
            if (!target) return;
            const textToCopy = target.value !== undefined ? target.value : (target.textContent || '');
            navigator.clipboard.writeText(textToCopy).then(() => {
                const origText = button.textContent;
                button.textContent = 'Copied!';
                setTimeout(() => {
                    button.textContent = origText;
                }, 2000);
            });
        });
    });
}

function copySecretToClipboard() {
    const input = document.getElementById('generated-secret-input');
    if (!input) return;

    input.select();
    navigator.clipboard.writeText(input.value).then(() => {
        const btn = document.getElementById('copy-secret-btn');
        if (btn) {
            const origText = btn.textContent;
            btn.textContent = '✓ Copied!';
            setTimeout(() => {
                btn.textContent = origText;
            }, 2000);
        }
    });
}

function initializeEditorTabs() {
    const tabElements = document.querySelectorAll('.client-editor-tabs, .api-resource-editor-tabs, .user-details-tabs');

    if (tabElements.length === 0 || !window.customElements) {
        return;
    }

    window.customElements.whenDefined('ck-tabs').then(() => {
        tabElements.forEach(tabElement => {
            const shadowRoot = tabElement.shadowRoot;
            if (!shadowRoot) {
                return;
            }

            if (!shadowRoot.querySelector('[data-panel-height-fix]')) {
                const style = document.createElement('style');
                style.dataset.panelHeightFix = '';
                style.textContent = '.panel[style*="display: none"] { display: block !important; position: absolute !important; visibility: hidden !important; pointer-events: none !important; }';
                shadowRoot.appendChild(style);
            }

            equalizeTabHeights(tabElement);
        });

        let resizeTimeout;
        window.addEventListener('resize', () => {
            clearTimeout(resizeTimeout);
            resizeTimeout = setTimeout(() => tabElements.forEach(equalizeTabHeights), 150);
        });
    });
}

function equalizeTabHeights(tabElement) {
    const panels = tabElement.shadowRoot?.querySelectorAll('.panel');
    if (!panels || panels.length < 2) {
        return;
    }

    panels.forEach(panel => panel.style.removeProperty('min-height'));

    const panelHeights = Array.from(panels, panel => {
        const originalStyle = panel.getAttribute('style');
        const isHidden = getComputedStyle(panel).display === 'none';

        if (isHidden) {
            panel.style.setProperty('display', 'block', 'important');
            panel.style.setProperty('position', 'absolute', 'important');
            panel.style.setProperty('visibility', 'hidden', 'important');
            panel.style.setProperty('pointer-events', 'none', 'important');
        }

        const height = panel.scrollHeight;

        if (isHidden) {
            if (originalStyle === null) {
                panel.removeAttribute('style');
            } else {
                panel.setAttribute('style', originalStyle);
            }
        }

        return height;
    });

    const maximumHeight = Math.max(...panelHeights);
    panels.forEach(panel => panel.style.setProperty('min-height', `${maximumHeight}px`, 'important'));
}
