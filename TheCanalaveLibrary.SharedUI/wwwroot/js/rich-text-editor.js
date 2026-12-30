// EditorView's calls (SharedUI/RichText/); its summaries say why they bypass Blazored's.

// Two calls make an editor, Blazored's and start: the first to arrive makes it, and a second editor over it would break both.
{
    const createQuill = QuillFunctions.createQuill;
    QuillFunctions.createQuill = function (box, ...options) {
        if (box.__quill) return;
        createQuill(box, ...options);
        box.loadedHtml = box.__quill.root.innerHTML; // nothing can be typed yet
        // The browser says so of typing alone, not of a paste, a format, an undo or an import, which Quill makes itself.
        box.__quill.on('text-change', () => box.dispatchEvent(new Event('input', { bubbles: true })));
        const tooltip = box.__quill.theme.tooltip;
        const save = tooltip.save;
        tooltip.save = function () {
            this.textbox.value = withScheme(this.textbox.value.trim());
            save.call(this);
        };
    };

    // Completes what was typed in the link box as example.com/page or name@example.com, which the browser would look for
    // on this site. The save keeps a path of this site that begins with a slash, and leaves out any other link that names
    // no site, such as one to chapter2.html.
    const withScheme = typed =>
        /^[^\s\/?#:@]+@[^\s\/?#:@]+\.[^\s\/?#:@]+(\?|$)/.test(typed) ? `mailto:${typed}`
        : /^([\p{L}\p{N}][\p{L}\p{M}\p{N}._-]*\.(?!x?html?(?![\p{L}\p{N}-]))\p{L}[\p{L}\p{M}\p{N}-]+|\d+(\.\d+){3})\.?(:\d+)?([\/?#]|$)/iu.test(typed) ? `https://${typed}`
        : typed;
}

window.canalaveEditor = {
    // Every editor's host by its id, until forget: Blazor finds none that has left the page, and its text may still be asked for.
    hosts: new Map(),
    // Makes the editor as Blazored does. No host: the editor has left the page.
    start: function (host, placeholder, id) {
        if (!host) return;
        canalaveEditor.hosts.set(id, host);
        const [toolbar, box] = host.children;
        QuillFunctions.createQuill(box, toolbar, false, placeholder, 'snow', null, 'info', false);
    },
    forget: function (id) {
        canalaveEditor.hosts.delete(id);
    },
    getHtml: function (host, id) {
        return Quill.find((host ?? canalaveEditor.hosts.get(id)).querySelector('.ql-container')).root.innerHTML;
    },
    getLoadedHtml: function (host) {
        return host.querySelector('.ql-container').loadedHtml;
    },
    // No setSelection after it: a load never takes focus, so a draft restore filling three editors leaves the page where it was.
    loadHtml: function (host, html) {
        const quill = Quill.find(host.querySelector('.ql-container'));
        quill.setContents(quill.clipboard.convert({ html: html }));
    }
};
