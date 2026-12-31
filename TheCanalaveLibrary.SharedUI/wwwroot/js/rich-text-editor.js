// EditorView's calls to its editor (SharedUI/RichText/), which is Quill's, and what the tab keeps of a text typed there or in a
// plain box of several lines (KeptBox).
window.canalaveEditor = {
    // Every editor's host by its id, until forget: Blazor finds none that has left the page, and its text may still be asked for.
    hosts: new Map(),
    // Makes the editor, once however often a circuit makes the call. No host: the editor has left the page. Answers what it
    // opened with (KeptText), where that is a text kept in the tab.
    start: function (host, placeholder, id, keepAs) {
        if (!host) return;
        canalaveEditor.hosts.set(id, host);
        const [toolbar, box] = host.children;
        const quill = box.__quill ??= canalaveEditor.make(toolbar, box, placeholder);
        if (keepAs && !box.keptAs) {
            canalaveEditor.keep(box, keepAs, () => canalaveEditor.htmlOf(quill), html => canalaveEditor.loadHtml(host, html), () => !quill.getText().trim());
            quill.on('text-change', box.keep);
        }
        return box.opened;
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
    // As `start`, for a plain box, whose text is its value: `saved` is what the site has of it, null for a new one. The host hears
    // of what is put in it as of what is typed.
    startPlain: function (host, name, saved) {
        const box = host?.querySelector('textarea');
        if (!box) return;
        if (!box.keptAs) {
            box.loadedHtml = saved ?? '';
            canalaveEditor.keep(box, name, () => box.value, text => canalaveEditor.fill(box, text), () => !box.value.trim());
            box.addEventListener('input', box.keep);
        }
        return box.opened;
    },
    fill: function (box, text) {
        box.value = text;
        for (const type of ['input', 'change']) box.dispatchEvent(new Event(type, { bubbles: true }));
    },
    // The box's saved text takes the place of what the tab had kept.
    putBack: function (host) {
        const box = host.querySelector('textarea');
        canalaveEditor.fill(box, box.loadedHtml);
    },
    // Keeps what is typed under a name in the tab's own storage, until it is what the site has, emptied, sent or given up, and
    // opens the box with a text kept there: the tab may have loaded other pages since.
    keep: function (box, name, get, put, isBlank) {
        const kept = get() === box.loadedHtml ? canalaveEditor.read(name) : null; // else what stands here already takes its place
        const waits = kept && canalaveEditor.onItsWay.has(name + kept.html);
        box.of = box.loadedHtml;
        if (kept && !waits && kept.html !== box.loadedHtml) {
            put(kept.html);
            box.openedHtml = get();
            box.opened = { sent: !!kept.sent, newer: kept.of !== box.loadedHtml, beside: kept.beside, besideOf: kept.besideOf };
            [box.of, box.beside, box.besideOf] = [kept.of, kept.beside, kept.besideOf];
        }
        box.keptAs = name;
        box.keep = () => {
            const html = get(), before = canalaveEditor.read(name);
            canalaveEditor.write(name, isBlank() || html === box.loadedHtml ? null
                : { html, of: box.of, beside: box.beside, besideOf: box.besideOf, sent: before?.html === html && before.sent });
        };
        if (!waits && !box.opened) box.keep();
    },
    // What the host has beside the text by now (EditorView.KeepBeside), and what the site had there as that was begun. Both are
    // null where it is as the site has it.
    beside: function (id, value, of) {
        const box = canalaveEditor.hosts.get(id)?.children[1];
        if (!box) return;
        [box.beside, box.besideOf] = [value, of];
        box.keep();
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
    // A kept text: its `html`, what stands `beside` it, what the site had of either as it was begun (`of`, `besideOf`), and
    // whether it was `sent` and no answer has come: the page may be gone by then, and the text may have been stored. An edit
    // takes that away.
    read: function (name) {
        try {
            return JSON.parse(canalaveEditor.kept(name));
        } catch {
            return null; // as an earlier version of this script kept it
        }
    },
    write: (name, text) => canalaveEditor.store(name, text && JSON.stringify(text)),
    // The kept texts being sent, each behind its name: a box opened meanwhile stays as it is, or the text could be sent twice
    // from it. With each is whether it had been sent before.
    onItsWay: new Map(),
    sending: function (name, html) {
        const kept = canalaveEditor.read(name);
        canalaveEditor.onItsWay.set(name + html, !!kept?.sent);
        if (kept) canalaveEditor.write(name, { ...kept, html, sent: true }); // the html too: the editor's markup can have changed without its text
    },
    // `sent` is null where no answer will come. What was typed in such a box since is still to be sent.
    answered: function (name, html, sent) {
        const sentBefore = canalaveEditor.onItsWay.get(name + html); // none where a circuit makes the call again
        canalaveEditor.onItsWay.delete(name + html);
        const kept = canalaveEditor.read(name);
        if (sent) {
            if (kept?.html === html) canalaveEditor.store(name);
            if (sentBefore === undefined) return; // the box may hold another text, or a later save's, by now
            // What was typed since in a box that stays, as About me's, is a change of what the site has by now.
            for (const box of document.querySelectorAll('.ql-container, textarea'))
                if (box.keptAs === name) box.loadedHtml = box.of = html;
            if (kept && kept.html !== html) canalaveEditor.write(name, { ...kept, of: html });
        } else if (sent === false && sentBefore !== undefined && kept?.html === html) {
            canalaveEditor.write(name, { ...kept, sent: sentBefore }); // a refusal says nothing of an earlier send that got no answer
        }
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
        const box = host.querySelector('.ql-container'), quill = Quill.find(box);
        quill.setContents(quill.clipboard.convert({ html: html }));
        if (!box.keptAs) return;
        box.loadedHtml = box.of = canalaveEditor.htmlOf(quill); // its host empties it once the text was sent, or puts the saved one back
        box.keep();
    }
};
