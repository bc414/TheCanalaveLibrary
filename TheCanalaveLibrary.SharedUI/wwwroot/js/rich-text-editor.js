// EditorView's calls (SharedUI/RichText/); its summaries say why they bypass Blazored's.

// Two calls make an editor, Blazored's and start: the first to arrive makes it, and a second editor over it would break both.
{
    const createQuill = QuillFunctions.createQuill;
    QuillFunctions.createQuill = function (box, ...options) {
        if (box.__quill) return;
        createQuill(box, ...options);
        box.loadedHtml = box.__quill.root.innerHTML; // nothing can be typed yet
    };
}

window.canalaveEditor = {
    // Makes the editor as Blazored does. No host: the editor has left the page.
    start: function (host, placeholder) {
        if (!host) return;
        const [toolbar, box] = host.children;
        QuillFunctions.createQuill(box, toolbar, false, placeholder, 'snow', null, 'info', false);
    },
    getHtml: function (host) {
        return Quill.find(host.querySelector('.ql-container')).root.innerHTML;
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
