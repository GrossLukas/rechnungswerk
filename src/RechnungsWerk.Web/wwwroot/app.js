// Kleine Helfer ohne Inline-Skripte, damit die strenge Content-Security-Policy greift.

// Knöpfe mit data-print öffnen den Druckdialog.
document.addEventListener('click', (event) => {
    const trigger = event.target instanceof Element ? event.target.closest('[data-print]') : null;
    if (trigger) {
        event.preventDefault();
        window.print();
    }
});

// „Zum Inhalt springen“ setzt den Fokus in den Inhalt derselben Seite. Der Anker allein würde über <base href="/">
// zur Startseite führen und Eingaben verwerfen.
document.addEventListener('click', (event) => {
    const skip = event.target instanceof Element ? event.target.closest('.skip-link') : null;
    if (skip) {
        event.preventDefault();
        document.getElementById('main')?.focus();
    }
});

// Ungespeicherte Eingaben: Ein Klick auf einen Verweis führte ohne Rückfrage weg, und alles Getippte wäre verloren.
// Gemerkt wird das Formular (data-guard), in dem zuletzt jemand etwas geändert hat; ist es von der Seite verschwunden,
// gibt es auch nichts mehr zu verlieren.
let edited = null;
const hasEdits = () => edited?.isConnected === true;
const noteEdit = (event, selector) => {
    const form = event.target instanceof Element ? event.target.closest(selector)?.closest('[data-guard]') : null;
    if (form) {
        edited = form;
        // Blendet ein „Gespeichert“ von vorhin aus – es stimmt jetzt nicht mehr.
        form.dataset.edited = '';
    }
};
for (const type of ['input', 'change']) {
    document.addEventListener(type, (event) => noteEdit(event, 'input, select, textarea'));
}
// Positionen kommen und gehen per Knopf, ganz ohne Eingabe.
document.addEventListener('click', (event) => noteEdit(event, '.lines button'));
document.addEventListener('submit', (event) => {
    if (event.target === edited) {
        edited = null;
        delete event.target.dataset.edited;
    }
}, true);
document.addEventListener('click', (event) => {
    const link = event.target instanceof Element ? event.target.closest('a[href]') : null;
    if (!link || !hasEdits() || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey
        || link.target === '_blank' || link.hasAttribute('download') || link.classList.contains('skip-link')) {
        return;
    }

    event.preventDefault();
    event.stopPropagation();
    const dialog = document.getElementById('leave-dialog');
    dialog.returnValue = '';
    dialog.addEventListener('close', () => {
        if (dialog.returnValue === 'discard') {
            edited = null;
            link.click();
        }
    }, { once: true });
    dialog.showModal();
}, true);
// Tab schließen und neu laden kann nur der Browser aufhalten.
window.addEventListener('beforeunload', (event) => {
    if (hasEdits()) {
        event.preventDefault();
    }
});

// Strg/Cmd+Enter speichert das Formular, in dem der Fokus steht.
document.addEventListener('keydown', (event) => {
    if (event.key !== 'Enter' || !(event.ctrlKey || event.metaKey) || !(event.target instanceof Element)) {
        return;
    }

    const form = event.target.closest('form');
    if (form) {
        event.preventDefault();
        // Erst den gerade getippten Wert übernehmen, dann absenden.
        event.target.dispatchEvent(new Event('change', { bubbles: true }));
        form.requestSubmit();
    }
});

// Wer „23.12.26“ tippt, meint 2026; der Browser macht daraus das Jahr 26. Ergänzt wird erst beim Verlassen des Felds: Vorher
// kann es der Anfang einer vierstelligen Zahl sein.
document.addEventListener('focusout', (event) => {
    const field = event.target;
    const [, year, day] = (field instanceof HTMLInputElement && field.type === 'date' && field.value.match(/^00(\d\d)(-.+)$/)) || [];
    if (year) {
        field.value = `${year < 50 ? 20 : 19}${year}${day}`;
        field.dispatchEvent(new Event('change', { bubbles: true }));
    }
});
// Enter speichert, ohne dass jemand das Feld verlässt; Firefox kennt das getippte Jahr dann noch gar nicht. Also kurz hinaus und zurück.
document.addEventListener('keydown', (event) => {
    if (event.key === 'Enter' && event.target instanceof HTMLInputElement && event.target.type === 'date') {
        event.target.blur();
        event.target.focus();
    }
}, true);

// Ablagefläche hervorheben, solange eine Datei darüber gezogen wird.
const dropzoneOf = (event) => (event.target instanceof Element ? event.target.closest('.dropzone') : null);
for (const type of ['dragenter', 'dragover']) {
    document.addEventListener(type, (event) => dropzoneOf(event)?.classList.add('is-dragover'));
}
for (const type of ['dragleave', 'drop']) {
    document.addEventListener(type, (event) => dropzoneOf(event)?.classList.remove('is-dragover'));
}

// Telefone zeigen PDFs nicht in einem Rahmen an (Chrome für Android gar nicht, iOS nur die erste Seite). Die Belegseite
// zeigt dort statt des Rahmens den Verweis „Vorschau öffnen“.
if (navigator.pdfViewerEnabled === false) {
    document.documentElement.classList.add('no-pdf-viewer');
}

// Auf Papier gehört alles: eingeklappte Angaben der Rechnung vor dem Drucken öffnen und danach wieder schließen.
window.addEventListener('beforeprint', () => {
    for (const details of document.querySelectorAll('.invoice-sheet details:not([open])')) {
        details.open = true;
        details.dataset.openedForPrint = '';
    }
});
window.addEventListener('afterprint', () => {
    for (const details of document.querySelectorAll('.invoice-sheet details[data-opened-for-print]')) {
        details.open = false;
        delete details.dataset.openedForPrint;
    }
});

// Aufrufe aus den Live-Seiten (JS-Interop).
window.rechnungsWerk = {
    // Live-Seiten zeichnen erst in der Verbindung; ihr <PageTitle> erreicht die statische HeadOutlet nie.
    setTitle: (title) => {
        document.title = title;
    },
    // Suche und Auswahl in die Adresse schreiben, ohne neu zu laden: „Zurück“ vom Beleg führt wieder genau hierher.
    setQuery: (url) => {
        history.replaceState(history.state, '', url);
    },
    // Die Seite wird gleich neu geladen, ohne dass jemand noch etwas retten könnte.
    forgetEdits: () => {
        edited = null;
    },
    // Fokus auf ein Element, das erst mit dem letzten Zeichnen erschienen ist.
    focus: (selector) => {
        document.querySelector(selector)?.focus();
    },
    // Eine Datei speichern, die nur im Arbeitsspeicher liegt – etwa den Anhang einer gerade angezeigten Rechnung.
    saveFile: async (name, type, stream) => {
        const url = URL.createObjectURL(new Blob([await stream.arrayBuffer()], { type }));
        const link = document.createElement('a');
        link.href = url;
        link.download = name;
        link.click();
        setTimeout(() => URL.revokeObjectURL(url), 60_000);
    },
    // Nach erfolglosem Absenden: Fokus auf das erste Feld mit Fehler, das rollt es auch ins Bild. Ohne Feld wenigstens
    // die erste allgemeine Meldung zeigen.
    focusFirstError: () => {
        // Nicht gespeichert – die Eingaben sind also weiter in Gefahr.
        edited = document.querySelector('[data-guard]');
        const field = document.querySelector(
            'main :is(input, select, textarea).invalid, main .has-error :is(input, select, textarea)');
        if (field) {
            // In einem zugeklappten Bereich ließe sich das Feld weder sehen noch ansteuern.
            field.closest('details')?.setAttribute('open', '');
            field.focus();
        } else {
            document.querySelector('main .notice-error')?.scrollIntoView({ block: 'nearest' });
        }
    },
};
