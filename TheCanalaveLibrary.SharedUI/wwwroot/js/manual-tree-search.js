// Manual Tree Search client gestures. Pan/zoom of the tree canvas run on d3-zoom and the floating
// panel's drag on d3-drag (both loaded as plain scripts in App.razor); per-frame gestures run
// entirely here and NEVER touch the SignalR circuit. Blazor owns structure (nodes, lines, layout),
// this module owns only CSS transforms/positions.
//
// d3-zoom keeps the view's transform on the wrap element itself. Blazor re-renders replace the
// canvas's CHILDREN but keep both elements, so adding a node never resets the view — Blazor must
// never set `style` on the pan target or panel elements (it would race this module).
window.canalaveManualTree = (function () {
    const zooms = new WeakMap();      // wrapEl -> d3 zoom behavior
    const attached = new WeakSet();   // guards double-attach of a panel handle across re-renders

    // Gestures that start on a button (a node chip, a zoom button) stay that button's click;
    // the wheel zooms wherever the pointer is, and a second finger starts a pinch wherever it lands.
    function notOnButton(e) {
        return (!e.ctrlKey || e.type === "wheel") && !e.button
            && (e.type === "wheel" || (e.touches && e.touches.length > 1) || !e.target.closest("button"));
    }

    return {
        attachZoom: function (wrapEl, canvasEl, startX, startY) {
            if (!wrapEl || !canvasEl || zooms.has(wrapEl)) return;
            const zoom = d3.zoom()
                .scaleExtent([0.1, 1.6])
                .filter(notOnButton)
                .on("start", function () { wrapEl.classList.add("cursor-grabbing"); })
                .on("end", function () { wrapEl.classList.remove("cursor-grabbing"); })
                .on("zoom", function (e) {
                    const t = e.transform;
                    canvasEl.style.transform = `translate(${t.x}px, ${t.y}px) scale(${t.k})`;
                });
            zooms.set(wrapEl, zoom);
            d3.select(wrapEl).call(zoom).call(zoom.transform, d3.zoomIdentity.translate(startX || 0, startY || 0));
        },

        // Zoom by a factor about the view's centre (the zoom buttons).
        zoomBy: function (wrapEl, factor) {
            const zoom = zooms.get(wrapEl);
            if (zoom) d3.select(wrapEl).call(zoom.scaleBy, factor);
        },

        // Pan across by canvas units, whatever the zoom (re-arranging the tree keeps one node in place).
        panBy: function (wrapEl, dx) {
            const zoom = zooms.get(wrapEl);
            if (zoom) d3.select(wrapEl).call(zoom.translateBy, dx, 0);
        },

        // Scale and centre the whole tree (the canvas's svg spans it) in the view, never past 1:1.
        fit: function (wrapEl, canvasEl) {
            const zoom = zooms.get(wrapEl);
            const svg = canvasEl && canvasEl.querySelector("svg");
            if (!zoom || !svg) return;
            const pad = 16;
            const w = svg.width.baseVal.value, h = svg.height.baseVal.value;
            const vw = wrapEl.clientWidth, vh = wrapEl.clientHeight;
            const k = Math.max(zoom.scaleExtent()[0], Math.min(1, (vw - 2 * pad) / w, (vh - 2 * pad) / h));
            d3.select(wrapEl).call(zoom.transform,
                d3.zoomIdentity.translate((vw - w * k) / 2, (vh - h * k) / 2).scale(k));
        },

        // Floating panel (Deep Dive): drag by its handle; resize is native CSS `resize`.
        // The panel is absolutely positioned within its offset parent (the canvas area).
        attachPanelDrag: function (panelEl, handleEl) {
            if (!panelEl || !handleEl || attached.has(handleEl)) return;
            attached.add(handleEl);
            d3.select(handleEl).call(d3.drag()
                .container(function () { return panelEl.offsetParent; })
                .filter(function (e) { return !e.ctrlKey && !e.button && !e.target.closest("button, a, input, select"); })
                .subject(function () { return { x: panelEl.offsetLeft, y: panelEl.offsetTop }; })
                .on("drag", function (e) {
                    // Once the user drags, left/top own the position — clear the initial right-anchor.
                    panelEl.style.right = "auto";
                    panelEl.style.left = e.x + "px";
                    panelEl.style.top = Math.max(0, e.y) + "px";
                }));
        }
    };
})();
