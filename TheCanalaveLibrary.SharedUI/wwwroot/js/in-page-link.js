/**
 * A link to a place on the page it stands on scrolls that place into view and gives it the keyboard's
 * focus. Left to the browser, a bare "#id" leads to Home, since <base href="/"> resolves it; left to
 * Blazor, the page's own address with a "#id" scrolls and leaves the focus on the link. The address
 * stays as it is, so the page is not moved.
 */
(function () {
    document.addEventListener('click', function (e) {
        const link = e.target.closest('a[href*="#"]:not([target])');
        if (!link) return;
        const elsewhere = link.href.split('#')[0] !== location.href.split('#')[0];
        const inNewTab = e.ctrlKey || e.metaKey || e.shiftKey;
        if (!link.getAttribute('href').startsWith('#') && (elsewhere || inNewTab)) return;

        e.preventDefault();
        const place = document.getElementById(link.hash.slice(1));
        if (!place) return;
        if (place.tabIndex < 0) place.tabIndex = -1; // it can take the focus, and Tab still passes it by
        place.focus({ preventScroll: true });
        place.scrollIntoView();
    }, true);
})();
