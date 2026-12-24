/**
 * A link to a place on the page it stands on scrolls that place into view and gives it the keyboard's
 * focus. Left to the browser, a bare "#id" leads to Home, since <base href="/"> resolves it; left to
 * Blazor, the page's own address with a "#id" scrolls and leaves the focus on the link. The address
 * stays as it is, so the page is not moved.
 */
(function () {
    // As the router tells pages apart: "/Tags/" is "/tags".
    const path = address => address.origin + address.pathname.replace(/\/$/, '').toLowerCase();

    document.addEventListener('click', function (e) {
        const link = e.target.closest('a[href*="#"]:not([target])');
        if (!link) return;
        // A query the link does not name, as a social site adds to a shared address, leaves it on its page.
        const elsewhere = path(link) !== path(location) || (link.search && link.search !== location.search);
        const inNewTab = e.ctrlKey || e.metaKey || e.shiftKey;
        if (!link.getAttribute('href').startsWith('#') && (elsewhere || inNewTab)) return;

        e.preventDefault();
        const place = document.getElementById(link.hash.slice(1));
        if (!place) return;
        if (place.tabIndex < 0) {
            // It can take the focus, and Tab still passes it by. Only while it has it: left so, a click on any text
            // in the main content would focus all of it, and the next key would draw the focus ring around it.
            place.tabIndex = -1;
            place.addEventListener('blur', () => place.removeAttribute('tabindex'), { once: true });
        }
        place.focus({ preventScroll: true });
        place.scrollIntoView();
    }, true);
})();
