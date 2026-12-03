window.invoiceDesk = {
    openDialog(dialog) {
        if (!dialog.dataset.cancelHook) {
            dialog.addEventListener('cancel', event => {
                event.preventDefault();
                dialog.querySelector('[data-close-dialog]').click();
            });
            dialog.dataset.cancelHook = 'true';
        }
        if (!dialog.open) dialog.showModal();
    },
    async download(url) {
        const response = await fetch(url, { credentials: 'same-origin' });
        if (!response.ok) throw new Error('CSV unavailable');
        const blob = await response.blob();
        const link = document.createElement('a');
        link.href = URL.createObjectURL(blob);
        link.download = response.headers.get('content-disposition')?.match(/filename="?([^";]+)/)?.[1] || 'invoice.csv';
        document.body.appendChild(link); link.click(); link.remove();
        setTimeout(() => URL.revokeObjectURL(link.href), 1000);
    }
};
