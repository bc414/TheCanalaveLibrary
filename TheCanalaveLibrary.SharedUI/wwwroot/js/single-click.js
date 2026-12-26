/**
 * A double click on a button marked data-single-click presses it once. The answer to the first click can
 * bring another button under the pointer, such as the next row's once the first has left its list, and
 * nobody meant that one. So the second click is dropped wherever it lands, and so is one that lands on a
 * marked button after a first click on something else.
 *
 * The browser counts the clicks (detail) by the system's own double-click time, whatever has come under
 * the pointer in between, but counts anew once the pointer has moved a few pixels, and may count every tap
 * of a finger as a first one. So a click soon after another and close to it is taken for its second one
 * too, a finger's from further off. A key's press counts as none, and is let be.
 */
(function () {
    let last = { timeStamp: -Infinity, clientX: 0, clientY: 0 };
    let marked = false; // whether a click of the run that `last` ends was on a marked button

    // On the window, ahead of Blazor's own listener on the document.
    window.addEventListener('click', function (e) {
        if (e.detail === 0) return;
        const second = e.detail > 1 || (e.timeStamp - last.timeStamp < 500
            && Math.hypot(e.clientX - last.clientX, e.clientY - last.clientY) < (e.pointerType === 'mouse' ? 10 : 24));
        marked = (second && marked) || e.target.closest('[data-single-click]') !== null;
        last = e;
        if (!second || !marked) return;
        e.preventDefault();
        e.stopPropagation();
    }, true);
})();
