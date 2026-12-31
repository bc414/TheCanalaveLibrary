/**
 * Makes good what a page on a circuit loses with its connection, and any page as its tab is thrown out (LostChanges,
 * SharedUI/Layout/).
 * A field tells of what was typed or picked in it once, and Blazor does not send a lost event again, while the page goes on
 * showing it, so the next save would store the form without it: it is sent again. A control marked data-stores-at-once is
 * not, since its change is itself the save, and what a user does is made again by hand alone (Brian's choice): it is put
 * back to what its mark says is stored, and the user is told.
 * Once the circuit itself is gone, or the browser has thrown out the hidden tab to save memory, the page is drawn or loaded
 * anew without what was typed on it: the user is told, and the texts that nothing else keeps are given back.
 */
(function () {
    const unheard = new Map(); // each field whose last event is not known to have arrived, and that event, oldest first
    const filled = new WeakMap(); // each field that was typed or picked in, and the value that left in it
    let circuit, name, left;

    // Behind Blazor's own listener, so that the question goes out behind the event and is answered once it has arrived. A
    // question lost with the connection never is.
    async function ask(e) {
        const field = e.target;
        if (!('value' in field)) return; // an editor has no value
        filled.set(field, field.value);
        if (!circuit) return; // in WebAssembly every event arrives
        unheard.delete(field);
        unheard.set(field, e);
        try {
            await circuit.invokeMethodAsync('Answer');
        } catch { } // the circuit is gone, and the fields it knew with it
        if (unheard.get(field) === e) unheard.delete(field);
    }

    // A control and its mark are drawn from one value, so where its change was heard after all, the two agree once the
    // circuit has shown what it still had to. A file picker's value is never drawn: it is disabled while its file is on its way.
    function putBack(control) {
        const stored = control.getAttribute('data-stores-at-once');
        const [shows, value] = control.type === 'checkbox' ? ['checked', stored === 'True'] : ['value', stored];
        if (control[shows] === value || (control.type === 'file' && control.disabled)) return false;
        control[shows] = value;
        return true;
    }

    // What would go with the page by now, or null: only the texts of more than a line are taken along, and of those
    // only the ones that neither the tab nor a draft keeps, with the ones that a NoticeDialog had given back and that may be
    // nowhere else. Whether a text was saved is not known here.
    function unsaved() {
        const fields = [...document.querySelectorAll('input, select, textarea')].filter(field =>
            // Else the page has changed it since, as a box that its save empties. A tick box always counts: its value never changes.
            filled.get(field) === field.value && ![field.loadedHtml, field.openedHtml].includes(field.value) // as of an editor, below
            && (!field.hasAttribute('data-stores-at-once') || unheard.has(field)));
        const editors = [...document.querySelectorAll('.ql-container')].filter(({ __quill: quill, loadedHtml, openedHtml }) =>
            quill && ![loadedHtml, openedHtml].includes(canalaveEditor.htmlOf(quill))); // else nothing was typed there on this page
        const givenBack = [...document.querySelectorAll('[data-only-here]')];
        if (!fields.length && !editors.length && !givenBack.length) return null;
        const alone = box => !canalaveDraftAutosave.holds(box) && !(box.keptAs && canalaveEditor.kept(box.keptAs));
        const plain = box => box.localName === 'p'; // else a RichTextView is in it
        return {
            html: [...editors.filter(alone).map(box => canalaveEditor.htmlOf(box.__quill)),
                ...givenBack.filter(box => !plain(box)).map(box => box.firstElementChild.innerHTML)],
            text: [...fields.filter(field => field.localName === 'textarea' && alone(field)).map(field => field.value),
                ...givenBack.filter(plain).map(box => box.textContent)]
        };
    }

    // In the tab's own storage: the page may be loaded anew for it, and its member have to sign in first. What was kept there
    // before and is not closed yet stays, and a text that is in both, as of a page left twice, is there once.
    function keep(lost) {
        if (!lost) return;
        const before = JSON.parse(canalaveEditor.kept(name)) ?? { html: [], text: [] };
        const both = of => [...new Set([...before[of], ...lost[of]])];
        canalaveEditor.store(name, JSON.stringify({ html: both('html'), text: both('text') }));
    }

    // Of a hidden page, which hears nothing more if the browser throws it out. The next page in the tab takes what it finds
    // here for lost, so one that is shown again or left takes it away.
    function putBy() {
        if (name && !left) canalaveEditor.write(`hidden:${name}`, document.hidden ? unsaved() : null);
    }

    window.addEventListener('change', ask);
    window.addEventListener('input', ask); // a text typed back to what it was when its field was entered ends in no change
    window.addEventListener('pagehide', () => {
        canalaveEditor.store(`hidden:${name}`);
        left = true; // the browser calls it hidden after this
        if (circuit && document.getElementById('components-reconnect-modal').open) keep(unsaved()); // the connection is down
    });
    window.addEventListener('pageshow', () => left = false); // the browser may have kept it for a step back
    document.addEventListener('visibilitychange', () => {
        putBy();
        setTimeout(putBy, 3000); // a save or a draft's backup that was on its way has been answered
    });

    window.canalaveLostChanges = {
        // `keptAs` names the member, who alone is given back what was typed, on each page until they have closed it.
        start: function (lostChanges, keptAs, onCircuit) {
            circuit = onCircuit ? lostChanges : undefined; // in WebAssembly no change is lost
            const loaded = !name;
            name = keptAs;
            if (loaded) { // else what is there is this page's own
                const thrownOut = canalaveEditor.read(`hidden:${name}`);
                putBy(); // first, since the tab may not have room for it twice
                keep(thrownOut);
            }
            const lost = canalaveEditor.kept(name);
            // As a stream, since a circuit takes no message of more than a megabyte. Where it fails, the next page gives it back.
            if (lost) lostChanges.invokeMethodAsync('GiveBack', DotNet.createJSStreamReference(new Blob([lost]))).catch(() => { });
        },
        closed: () => canalaveEditor.store(name),
        // For ReconnectModal, once the connection is back and before anything can be pressed.
        sendAgain: async function () {
            if (!circuit) return;
            const lost = unsaved(); // as long as the page is there
            try {
                await circuit.invokeMethodAsync('Answer'); // behind what the circuit had still to show
            } catch {
                unheard.clear(); // another circuit has taken its place, and draws the page anew
                keep(lost);
            }
            let notSaved = false;
            for (const field of [...unheard.keys()]) {
                unheard.delete(field);
                if (!field.isConnected) continue;
                if (field.hasAttribute('data-stores-at-once')) notSaved = putBack(field) || notSaved;
                else for (const type of ['input', 'change']) field.dispatchEvent(new Event(type, { bubbles: true }));
            }
            if (notSaved) circuit.invokeMethodAsync('SayNotSaved').catch(() => { });
        }
    };
})();
