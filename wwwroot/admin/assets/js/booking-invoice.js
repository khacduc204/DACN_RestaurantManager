
        (() => {
            const autoPrint = (document.getElementById("bookingInvoiceConfig").dataset.autoPrint === "true");
            if (autoPrint) {
                window.addEventListener('load', () => {
                    setTimeout(() => window.print(), 400);
                });
            }
        })();
    