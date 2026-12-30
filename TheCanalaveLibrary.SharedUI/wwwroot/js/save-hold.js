/**
 * Holds the fields of a form (SaveHold, SharedUI/Controls/) at the press that saves it, before Blazor hears of the press.
 * From then on Blazor's own `inert` holds them and gives them back.
 */
(function () {
    const holds = '[data-save-hold]';

    // The fields beside a button, or around it, and never those outside the dialog that it is in.
    function besideOrAround(button) {
        for (let scope = button; scope; scope = scope.parentElement) {
            const host = scope.matches(holds) ? scope : scope.querySelector(holds);
            if (host || scope.matches('[role=dialog]')) return host;
        }
        return null;
    }

    function hold(host) {
        if (!host?.saveHold || host.inert) return;
        const field = host.contains(document.activeElement) ? document.activeElement : null;
        field?.blur(); // sends what was typed in it, which Blazor then has ahead of the press
        host.inert = true;
        const said = () => host.parentElement?.querySelector('[data-saved]'); // no parent: the form has left the page
        const saidBefore = said();
        let over = false;
        const observer = new MutationObserver(() => {
            if (host.inert) return;
            over = true;
            observer.disconnect();
            clearInterval(asking);
            if (document.activeElement === document.body) field?.focus({ preventScroll: true });
            // What the form says of an accepted save (SavedNotice, in the host or beside it) is below its button, which may be
            // at the screen's lower edge, or far below the field that Enter saved from. One that an earlier save left there is
            // no answer to this press, as to the one that restores a draft: a save takes it away first.
            if (said() !== saidBefore) said()?.scrollIntoView({ block: 'nearest' });
        });
        observer.observe(host, { attributeFilter: ['inert'] });

        // No render gives the fields back where the press saved nothing, or was lost as the connection dropped. Asked once
        // Blazor has the press, so answered after it, and again until it is answered: a lost question never is.
        async function ask() {
            let held = false;
            try {
                held = await host.saveHold.invokeMethodAsync('IsHeld');
            } catch { } // the form or the circuit is gone
            clearInterval(asking);
            if (!held && !over) host.inert = false; // over: the fields may be held for another press by now
        }
        setTimeout(ask);
        const asking = setInterval(ask, 5000);
    }

    window.canalaveSaveHold = {
        // No host: the form has left the page.
        start: function (host, saveHold) {
            if (host) host.saveHold = saveHold;
        }
    };

    // On the window, ahead of Blazor's own listeners on the document, and after single-click.js, which drops a press here too.
    window.addEventListener('click', (e) => {
        const button = e.target.closest('[data-saves]');
        if (button && !e.defaultPrevented) hold(besideOrAround(button));
    }, true);
    window.addEventListener('submit', (e) => hold(e.target.closest(holds) ?? e.target.querySelector(holds)), true);
})();
