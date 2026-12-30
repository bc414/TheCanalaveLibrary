/**
 * Has a long form (DraftAutosave, SharedUI/Drafts/) backed up soon after each change, ahead of its own rounds, and has the
 * browser ask before the page goes without a backup. Blazor hears nothing of a Log out, a reload, another address, a closed
 * tab or a step back past the document, and none of them waits for a backup begun then.
 */
(function () {
    // The one on the page: the changes made in it, how many of them are on the device or saved, which was the last in each box,
    // and the box being typed in with its text, of which Blazor hears only once the box is left.
    let form;

    // Once Blazor has changed the text, it has heard of it: a pick empties its search box, which keeps the focus.
    const typing = () => form.typed === document.activeElement && form.typed.value === form.text;
    const unkept = () => form?.host.isConnected && (form.changes > form.kept || typing());

    async function keep() {
        const asked = form, changes = asked.changes;
        clearTimeout(asked.pause);
        try {
            if (await asked.draft.invokeMethodAsync('KeepAsync')) asked.kept = Math.max(asked.kept, changes);
        } catch { } // the form or the circuit is gone
    }

    // Behind Blazor's own listeners, so that on a circuit too the change arrives ahead of the question. A press that has
    // changed nothing in the form counts as well, until Blazor has compared the form with what is kept.
    function hear(e) {
        if (!form || (e.type === 'keydown' && e.key !== 'Enter')) return;
        if (e.composedPath().includes(form.fields) && !e.target.closest('a')) { // a link leaves the form as it is
            form.changed.set(e.target, ++form.changes);
            if (e.type === 'change') form.typed = undefined;
            if (e.type === 'input') {
                if ('value' in e.target) [form.typed, form.text] = [e.target, e.target.value]; // an editor has no value
                clearTimeout(form.pause);
                form.pause = setTimeout(keep, 2000);
            }
        }
        if (e.type !== 'input' && unkept()) keep(); // also at a press beside the form, such as the one that opens the menu with Log out
    }

    // The box is told of its change, by which Blazor hears of its text and the form is kept.
    function keepNow() {
        if (typing()) form.typed.dispatchEvent(new Event('change', { bubbles: true }));
        else keep();
    }

    function ask(e) {
        if (!unkept()) return;
        e.preventDefault();
        keepNow(); // for who stays
    }

    for (const type of ['input', 'change', 'click', 'keydown']) window.addEventListener(type, hear);
    window.addEventListener('focusout', () => {
        if (form) form.typed = undefined;
    });
    // A phone's browser says no more than this of a tab that it closes.
    document.addEventListener('visibilitychange', () => {
        if (document.hidden && unkept()) keepNow();
    });

    window.canalaveDraftAutosave = {
        // No host: the form has left the page.
        start: function (host, draft) {
            if (!host || form?.host === host) return;
            form = { host, draft, fields: host.closest('[data-save-hold]'), changes: 0, kept: 0, changed: new WeakMap() };
            // Only once there is a form: some browsers keep no page that listens to it for a step back.
            window.addEventListener('beforeunload', ask);
        },
        // What is saved needs no backup, and what was typed since does.
        saved: function (host) {
            if (form?.host === host) keep();
        },
        // For a page that goes whether or not the form is kept.
        letGo: function (host) {
            if (form?.host !== host) return;
            if (typing()) keepNow();
            form.kept = form.changes;
        },
        // Whether the text of a box of several lines, or of an editor, is saved or in the form's draft. The draft is taken to have
        // every such box in the form's own hold: a form within the form whose texts it has not, as a poll's, has one of its own.
        holds: box => !!form && box.closest('[data-save-hold]') === form.fields
            && !(form.changed.get(box) > form.kept) && !(typing() && form.typed === box)
    };
})();
