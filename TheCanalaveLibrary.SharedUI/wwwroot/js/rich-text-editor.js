// EditorView's calls to its editor (SharedUI/RichText/), which is Quill's.
window.canalaveEditor = {
    // Every editor's host by its id, until forget: Blazor finds none that has left the page, and its text may still be asked for.
    hosts: new Map(),
    // Makes the editor, once however often a circuit makes the call. No host: the editor has left the page. Answers whether
    // the text it opened with may have been sent already.
    start: function (host, placeholder, id, keepAs) {
        if (!host) return;
        canalaveEditor.hosts.set(id, host);
        const [toolbar, box] = host.children;
        const quill = box.__quill ??= canalaveEditor.make(toolbar, box, placeholder);
        if (keepAs) canalaveEditor.keep(host, quill, keepAs);
        return quill.mayBeSent;
    },
    make: function (toolbar, box, placeholder) {
        const quill = new Quill(box, {
            theme: 'snow',
            placeholder,
            modules: {
                toolbar,
                // Tab. An item that can go no deeper stays, or the items within it would come out to its own level.
                keyboard: { bindings: { indent: { handler: (_, { collapsed, offset, line }) => {
                    if (collapsed && offset) return true;
                    const { list, indent = 0 } = line.formats();
                    if (list && line.prev && (line.prev.formats().indent ?? 0) >= indent) quill.format('indent', '+1', 'user');
                } } } },
                // Quill has nine levels, and would put an item below them, as an import can have it, in the outermost list.
                clipboard: { matchers: [['li', (_, delta) => {
                    for (const { attributes } of delta.ops) if (attributes?.indent > 8) attributes.indent = 8;
                    return delta;
                }]] }
            }
        });
        canalaveEditor.settle(quill);
        box.loadedHtml = canalaveEditor.htmlOf(quill); // nothing can be typed yet
        quill.on('text-change', () => {
            canalaveEditor.settle(quill);
            // The browser says so of typing alone, not of a paste, a format, an undo or an import, which Quill makes itself.
            box.dispatchEvent(new Event('input', { bubbles: true }));
        });
        const tooltip = quill.theme.tooltip;
        tooltip.textbox.ariaLabel = 'Link address'; // Quill gives the box a hint alone
        const save = tooltip.save;
        tooltip.save = function () {
            this.textbox.value = canalaveEditor.withScheme(this.textbox.value.trim());
            save.call(this);
        };
        return quill;
    },
    // Takes away what no reader gets, so that nobody writes by it: a level with no item above to stand in, as a deleted item
    // leaves or an import has it, the level of what is no list, and the boxes of a checklist, which a typed [] or a paste
    // makes: its items are bulleted. Items of one level stay so, or the others would be items of the first.
    settle: function (quill) {
        if (!quill.root.querySelector('[class*=ql-indent], [data-list$=checked]')) return;
        const change = new (Quill.import('delta'))();
        let around = []; // the levels the items around the line had, the outermost first
        for (const line of quill.getLines()) {
            const { list, indent = 0 } = line.formats();
            around = list ? around.filter(above => above < indent) : [];
            const level = around.length, kind = /checked/.test(list) ? 'bullet' : list;
            if (list) around.push(indent);
            change.retain(line.length() - 1)
                .retain(1, level === indent && kind === list ? null : { indent: level || null, list: kind ?? null });
        }
        if (change.chop().ops.length) quill.updateContents(change);
    },
    // The text with its lists as readers get them. Quill holds every list as one flat <ol>, each item with its kind in
    // data-list and its level in a class, both of which the save takes off. Its own getSemanticHTML nests them too, but makes
    // every space a non-breaking one and takes the <br> out of an empty line.
    htmlOf: function (quill) {
        let html = '';
        for (const block of quill.root.children) {
            if (block.localName !== 'ol') {
                html += block.outerHTML;
                continue;
            }
            const open = []; // the lists around the item, the outermost first
            const close = () => html += `</li></${open.pop()}>`;
            for (const item of block.children) {
                const level = Number(item.className.match(/ql-indent-(\d)/)?.[1] ?? 0), kind = item.dataset.list === 'bullet' ? 'ul' : 'ol';
                while (open.length > level + 1) close();
                if (open[level] && open[level] !== kind) close();
                if (open[level]) {
                    html += '</li>';
                } else {
                    open.push(kind);
                    html += `<${kind}>`;
                }
                html += `<li>${item.innerHTML}`;
            }
            while (open.length) close();
        }
        return html;
    },
    // Completes what was typed in the link box as example.com/page or name@example.com, which the browser would look for
    // on this site. The save keeps a path of this site that begins with a slash, and leaves out any other link that names
    // no site, such as one to chapter2.html.
    withScheme: typed =>
        /^[^\s\/?#:@]+@[^\s\/?#:@]+\.[^\s\/?#:@]+(\?|$)/.test(typed) ? `mailto:${typed}`
        : /^([\p{L}\p{N}][\p{L}\p{M}\p{N}._-]*\.(?!x?html?(?![\p{L}\p{N}-]))\p{L}[\p{L}\p{M}\p{N}-]+|\d+(\.\d+){3})\.?(:\d+)?([\/?#]|$)/iu.test(typed) ? `https://${typed}`
        : typed,
    // Keeps the text under a name in the tab's own storage from its first letter until it is emptied or sent, and opens the
    // box with one kept there: the tab may have loaded other pages since.
    keep: function (host, quill, name) {
        const kept = canalaveEditor.kept(name), unanswered = kept?.[0] === '?', text = unanswered ? kept.slice(1) : kept;
        if (text && quill.getLength() === 1 && !canalaveEditor.onItsWay.has(name + text)) {
            canalaveEditor.loadHtml(host, text);
            quill.mayBeSent = unanswered;
        }
        quill.keptAs = name; // for lost-changes.js
        quill.on('text-change', () => canalaveEditor.store(name, quill.getText().trim() && canalaveEditor.htmlOf(quill)));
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
        return canalaveEditor.htmlOf(Quill.find((host ?? canalaveEditor.hosts.get(id)).querySelector('.ql-container')));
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
