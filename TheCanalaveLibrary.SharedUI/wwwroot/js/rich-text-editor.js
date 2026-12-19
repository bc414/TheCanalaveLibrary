// EditorView.SetHtmlAsync's load (SharedUI/RichText/); its summary says why it bypasses Blazored's.
// No setSelection after it: a load never takes focus, so a draft restore filling three editors leaves the page where it was.
window.canalaveEditor = {
    loadHtml: function (host, html) {
        const quill = Quill.find(host.querySelector('.ql-container'));
        quill.setContents(quill.clipboard.convert({ html: html }));
    }
};
