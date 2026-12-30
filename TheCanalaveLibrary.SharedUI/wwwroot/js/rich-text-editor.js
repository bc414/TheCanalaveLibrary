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
    // Makes the editor as Blazored does. No host: the editor has left the page. Answers whether the text it opened with may
    // have been sent already.
    start: function (host, placeholder, id, keepAs) {
        if (!host) return;
        canalaveEditor.hosts.set(id, host);
        const [toolbar, box] = host.children;
        QuillFunctions.createQuill(box, toolbar, false, placeholder, 'snow', null, 'info', false);
        if (keepAs) canalaveEditor.keep(host, box.__quill, keepAs);
        return box.__quill.mayBeSent;
    },
    // Keeps the text under a name in the tab's own storage from its first letter until it is emptied or sent, and opens the
    // box with one kept there: the tab may have loaded other pages since.
    keep: function (host, quill, name) {
        const kept = canalaveEditor.kept(name), unanswered = kept?.[0] === '?', text = unanswered ? kept.slice(1) : kept;
        if (text && quill.getLength() === 1 && !canalaveEditor.onItsWay.has(name + text)) {
            canalaveEditor.loadHtml(host, text);
            quill.mayBeSent = unanswered;
        }
        quill.keptAs = name; // for lost-changes.js
        quill.on('text-change', () => canalaveEditor.store(name, quill.getText().trim() && quill.root.innerHTML));
    },
    // The tab may refuse its storage, or have no room left: the text is then in its box alone.
    kept: function (name) {
        try {
            return sessionStorage.getItem(name);
        } catch {
            return null;
        }
    },
    store: function (name, html) {
        try {
            if (html) sessionStorage.setItem(name, html);
            else sessionStorage.removeItem(name);
        } catch { }
    },
    // The kept texts being sent, each behind its name: a box opened meanwhile stays empty, or the text could be sent twice from it.
    // With each is what to keep of it once it is refused.
    onItsWay: new Map(),
    // The '?' before the text stays until the answer or an edit: the page may be gone by then, and the text may have been sent.
    sending: function (name, html) {
        // A refusal says nothing of an earlier send of the text that got no answer.
        canalaveEditor.onItsWay.set(name + html, canalaveEditor.kept(name)?.[0] === '?' ? '?' + html : html);
        canalaveEditor.store(name, '?' + html); // also since the editor's markup can have changed without its text
    },
    // `sent` is null where no answer will come. What was typed in such a box since is still to be sent.
    answered: function (name, html, sent) {
        const left = sent ? '' : canalaveEditor.onItsWay.get(name + html); // none where a circuit makes the call again
        canalaveEditor.onItsWay.delete(name + html);
        if (sent !== null && left !== undefined && [html, '?' + html].includes(canalaveEditor.kept(name))) canalaveEditor.store(name, left);
    },
    forget: function (id) {
        canalaveEditor.hosts.delete(id);
    },
    // The text of an editor that has left the page, where the button beside it was pressed before the browser knew that and
    // Blazor never had the press (save-hold.js), nor one further off that holds the text too, as Archive does a reply's.
    pressedLate: function (id) {
        const fields = canalaveEditor.hosts.get(id)?.closest('[data-save-hold]');
        return fields?.unheard && fields.parentElement.contains(fields.unheard) ? canalaveEditor.getHtml(null, id) : null;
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
