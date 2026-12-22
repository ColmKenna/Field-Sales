function confirmDelete(form) {
    const input = form.querySelector('#deleteConfirmInput');
    if (!input) {
        return false;
    }

    const errorEl = form.querySelector('#DeleteConfirmation-error, [data-valmsg-for="DeleteConfirmation"]');
    const errorId = errorEl?.id || 'DeleteConfirmation-error';
    const existingTokens = (input.getAttribute('aria-describedby') || '')
        .split(/\s+/)
        .filter(Boolean)
        .filter(token => token !== errorId);

    if (input.value !== 'DELETE') {
        input.setAttribute('aria-invalid', 'true');
        if (errorEl) {
            if (!errorEl.id) {
                errorEl.id = errorId;
            }
            errorEl.textContent = 'Type DELETE exactly to confirm permanent deletion.';
            errorEl.classList.remove('field-validation-valid');
            errorEl.classList.add('field-validation-error');
            input.setAttribute('aria-describedby', [...existingTokens, errorId].join(' '));
        }
        input.focus();
        return false;
    }

    input.removeAttribute('aria-invalid');
    if (existingTokens.length > 0) {
        input.setAttribute('aria-describedby', existingTokens.join(' '));
    } else {
        input.removeAttribute('aria-describedby');
    }
    if (errorEl) {
        errorEl.textContent = '';
        errorEl.classList.remove('field-validation-error');
        errorEl.classList.add('field-validation-valid');
    }

    return true;
}

document.addEventListener('DOMContentLoaded', () => {
    if (typeof wireQueryStringTabs === 'function') {
        wireQueryStringTabs(document.getElementById('user-details-tabs'), 'overview');
    }
});
