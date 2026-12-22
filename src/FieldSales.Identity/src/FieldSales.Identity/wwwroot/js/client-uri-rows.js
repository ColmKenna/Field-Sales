function addUriRow(containerId, inputName, placeholder, ariaLabel) {
    const container = document.getElementById(containerId);
    const div = document.createElement('div');
    div.className = 'uri-input-row';
    div.style.display = 'flex';
    div.style.gap = '8px';
    div.style.marginBottom = '8px';

    const label = ariaLabel || (
        inputName.includes('PostLogout') ? 'Post-logout redirect URI' :
        inputName.includes('Cors') ? 'Allowed CORS origin' : 'Redirect URI'
    );
    const removeLabel = `Remove ${label.toLowerCase()}`;

    // _UriInputSection names the group's single validation message after the
    // container, so an added row can describe itself the same way the server
    // rendered rows do.
    const errorId = `${containerId}-error`;
    const describedBy = document.getElementById(errorId) ? ` aria-describedby="${errorId}"` : '';

    div.innerHTML = `
        <input type="url" name="${inputName}" class="form-control" placeholder="${placeholder}" aria-label="${label}"${describedBy} />
        <button type="button" class="btn-danger btn-sm" onclick="removeUriRow(this)" aria-label="${removeLabel}">&times;</button>
    `;
    container.appendChild(div);
}

function removeUriRow(button) {
    const row = button.closest('.uri-input-row');
    if (!row) {
        return;
    }

    const nextRow = row.nextElementSibling;
    const prevRow = row.previousElementSibling;
    const fieldset = typeof row.closest === 'function' ? row.closest('fieldset') : null;

    const focusTarget =
        nextRow?.querySelector?.('input, button') ??
        prevRow?.querySelector?.('input, button') ??
        fieldset?.querySelector?.('.uri-add-btn') ??
        null;

    if (focusTarget && typeof focusTarget.focus === 'function') {
        focusTarget.focus();
    }

    row.remove();
}
