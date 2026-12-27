/**
 * Sends a field's change again where a circuit's connection dropped with it on its way (LostChanges, SharedUI/Layout/).
 * A field tells of what was typed or picked in it once, and Blazor does not send a lost event again, while the page goes on
 * showing it, so the next save would store the form without it. A control marked data-stores-at-once is left out: its change
 * is itself the save, and what a user does is made again by hand alone (Brian's choice).
 */
(function () {
    const unheard = new Map(); // each field whose last event is not known to have arrived, and that event, oldest first
    let circuit;

    // Behind Blazor's own listener, so that the question goes out behind the event and is answered once it has arrived. A
    // question lost with the connection never is.
    async function ask(e) {
        const field = e.target;
        if (!circuit || !('value' in field) || field.hasAttribute('data-stores-at-once')) return; // an editor has no value
        unheard.delete(field);
        unheard.set(field, e);
        try {
            await circuit.invokeMethodAsync('Answer');
        } catch { } // the circuit is gone, and the fields it knew with it
        if (unheard.get(field) === e) unheard.delete(field);
    }

    window.addEventListener('change', ask);
    window.addEventListener('input', ask); // a text typed back to what it was when its field was entered ends in no change

    window.canalaveLostChanges = {
        start: function (lostChanges) {
            circuit = lostChanges;
        },
        // For ReconnectModal, once the connection is back and before anything can be pressed.
        sendAgain: async function () {
            if (!unheard.size) return;
            try {
                await circuit.invokeMethodAsync('Answer'); // behind what the circuit had still to show
            } catch {
                unheard.clear(); // another circuit has taken its place, and draws the page anew
            }
            for (const field of [...unheard.keys()]) {
                unheard.delete(field);
                if (!field.isConnected) continue;
                for (const type of ['input', 'change']) field.dispatchEvent(new Event(type, { bubbles: true }));
            }
        }
    };
})();
