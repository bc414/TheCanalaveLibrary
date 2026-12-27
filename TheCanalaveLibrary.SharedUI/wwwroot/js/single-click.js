/**
 * A double click presses what its first click was on, and nothing else. The answer to the first click can bring
 * something else under the pointer: a dialog, what a closed one stood over, the next row, another page. Nobody
 * meant that, so the second click is dropped there. Where the pointer itself was moved on to something else, what
 * the first click was on still stands where it was clicked, and the second click goes through.
 *
 * On a button marked data-single-click the second click is dropped even where it lands on the same one, as while the
 * answer is on its way: a double click on Move up moves one place. A click soon after one on a marked button, or on a
 * marked button soon after another click, is dropped wherever it lands.
 *
 * The browser counts the clicks (detail) by the system's own double-click time, whatever has come under
 * the pointer in between, but counts anew once the pointer has moved a few pixels, and may count every tap
 * of a finger as a first one. So a click soon after another and close to it is taken for its second one
 * too, a finger's from further off.
 *
 * A key's press counts as none, and is let be, but on a marked button: Enter held down there, or a key pressed twice,
 * counts once too. Where its answer comes at once the button keeps the focus, and would hear the next press.
 */
(function () {
    // What a click on an element presses: the control it is in or labels, or itself, as the ground beside a dialog.
    function pressed(element) {
        const control = element?.closest('a, button, input, label, select, summary, textarea') ?? element;
        return control?.control ?? control;
    }

    let last = { time: -Infinity };
    let marked = false; // whether a click of the run that `last` ends was on a marked button

    // The click that led to this page was on the one before it. Storage can be refused; that click is then not known.
    const kept = 'last-click';
    try {
        last = JSON.parse(sessionStorage.getItem(kept)) ?? last;
    } catch { }

    function drop(e) {
        e.preventDefault();
        e.stopPropagation();
    }

    // A held Enter presses its button again and again; Space presses once, as it is let go.
    let held = false;
    for (const type of ['keydown', 'keyup'])
        window.addEventListener(type, (e) => (held = e.repeat && e.key === 'Enter'), true);

    let keyed = { time: -Infinity }; // the last key's press let through on a marked button

    // On the window, ahead of Blazor's own listener on the document.
    window.addEventListener('click', function (e) {
        const time = performance.timeOrigin + e.timeStamp;
        if (e.detail === 0) {
            const button = e.target.closest('[data-single-click]');
            if (button === null) return;
            if (held || (button === keyed.button && time - keyed.time < 500)) drop(e);
            else keyed = { button, time };
            return;
        }

        const x = e.clientX, y = e.clientY, path = location.pathname, press = pressed(e.target);
        // One that the browser counts as a second is none here where its first was not heard, as on a disabled button.
        const second = time - last.time < (e.detail > 1 ? 1000 : 500)
            && Math.hypot(x - last.x, y - last.y) < (e.pointerType === 'mouse' ? 10 : 24);
        marked = (second && marked) || press.closest('[data-single-click]') !== null;
        const dropped = second && (marked || path !== last.path
            || (press !== last.press && pressed(document.elementFromPoint(last.x, last.y)) !== last.press));
        if (dropped) {
            drop(e);
            // Who clicks on and on is heard again a moment after the first click, which may have been on a page that had
            // yet to come alive; on a marked button only after a pause, since each click heard there takes another row.
            if (!marked) return;
        }

        last = { press, path, x, y, time };
        try {
            sessionStorage.setItem(kept, JSON.stringify({ x, y, time }));
        } catch { }
    }, true);
})();
