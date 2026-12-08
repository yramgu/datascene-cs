// The plot engine (Python resources/shell.html, ported): one cell per plot inside a root element that Blazor
// leaves alone. C# drives it: ds.layout() (which plots, tabs or grid), ds.render(), ds.toImage().
// Clicks, legend clicks and cell selection go back to C# through a DotNetObjectReference.
window.ds = (() => {
  let root = null;
  let dotnet = null;
  const cells = new Map(); // plot id → { cell, gd, bound }
  let mode = "single";
  let active = null;
  const MIN_CELL_WIDTH = 320; // px; the number of grid columns follows the available width

  function ensureCell(id) {
    let c = cells.get(id);
    if (!c) {
      const cell = document.createElement("div");
      cell.className = "cell";
      const gd = document.createElement("div");
      gd.className = "gd";
      cell.appendChild(gd);
      // Capture phase: selecting a grid cell must not stop Plotly's own zoom/pan/hover.
      cell.addEventListener("mousedown", () => {
        if (mode === "grid" && id !== active) dotnet.invokeMethodAsync("OnSelect", id);
      }, true);
      root.appendChild(cell);
      c = { cell, gd, bound: false };
      cells.set(id, c);
      if (active === null) active = id;
      applyLayout();
    }
    return c;
  }

  const visible = (id) => mode === "grid" || id === active;

  function applyLayout() {
    if (!root) return;
    root.className = "plots-root " + mode;
    const n = Math.max(1, cells.size);
    const fit = Math.max(1, Math.floor((root.clientWidth - 8) / (MIN_CELL_WIDTH + 8)));
    const cols = Math.min(n, fit, n <= 4 ? 2 : 3);
    root.style.setProperty("--cols", cols);
    root.style.setProperty("--rows", Math.min(2, Math.ceil(n / cols)));
    for (const [id, c] of cells) {
      c.cell.classList.toggle("active", id === active);
      c.cell.style.display = visible(id) ? "" : "none";
    }
    requestAnimationFrame(() => {
      for (const [id, c] of cells) if (visible(id) && c.gd.data) Plotly.Plots.resize(c.gd);
    });
  }

  let resizeTimer = null;
  const onResize = () => {
    clearTimeout(resizeTimer);
    resizeTimer = setTimeout(applyLayout, 60);
  };

  function bind(id, c) {
    c.gd.on("plotly_click", (ev) => {
      const pts = ev.points.map((p) => ({
        series: (p.data && p.data.meta) || (p.data && p.data.name) || "",
        x: p.x, y: p.y, key: p.customdata === undefined ? null : p.customdata,
      }));
      dotnet.invokeMethodAsync("OnClick", id, JSON.stringify(pts));
    });
    // C# decides what a legend click means (hide/show, or cross-filter when plots are linked), so the result
    // is part of the plot settings instead of a toggle lost on the next redraw.
    c.gd.on("plotly_legendclick", (ev) => {
      const t = ev.data[ev.curveNumber] || {};
      dotnet.invokeMethodAsync("OnLegend", id, String(t.meta !== undefined ? t.meta : (t.name || "")));
      return false;
    });
    c.gd.on("plotly_legenddoubleclick", () => false);
    // Parallel coordinates: a brush (drag along an axis) or an axis move restyles the trace. C# keeps both in the
    // plot settings, so they survive the next redraw and the table lists the selected lines.
    c.gd.on("plotly_restyle", () => {
      const t = c.gd.data && c.gd.data[0];
      if (!t || t.type !== "parcoords") return;
      const dims = t.dimensions || [];
      const ranges = {};
      for (const d of dims) {
        let cr = d.constraintrange;
        if (!cr || !cr.length) continue;
        if (!Array.isArray(cr[0])) cr = [cr];
        ranges[d.name || ""] = cr.map((r) => [r[0], r[1]]);
      }
      dotnet.invokeMethodAsync("OnParcoords", id, JSON.stringify({ order: dims.map((d) => d.name || ""), ranges }));
    });
    c.bound = true;
  }

  return {
    init(rootEl, ref) {
      root = rootEl;
      dotnet = ref;
      new ResizeObserver(onResize).observe(root);
    },

    layout(newMode, ids, newActive) {
      mode = newMode;
      active = newActive;
      for (const id of [...cells.keys()]) {
        if (!ids.includes(id)) {
          Plotly.purge(cells.get(id).gd);
          cells.get(id).cell.remove();
          cells.delete(id);
        }
      }
      for (const id of ids) root.appendChild(ensureCell(id).cell); // appendChild also re-orders
      applyLayout();
    },

    render(id, figJson) {
      const c = ensureCell(id);
      const fig = JSON.parse(figJson);
      return Plotly.react(c.gd, fig.data, fig.layout, fig.config || { responsive: true }).then(() => {
        if (!c.bound) bind(id, c);
      });
    },

    // figJson: export this figure instead of what the cell shows (grid cells use a compact style).
    toImage(id, format, width, height, scale, figJson) {
      const c = cells.get(id);
      const target = figJson ? JSON.parse(figJson) : c && c.gd.data ? c.gd : null;
      if (!target) return Promise.reject(new Error("this plot has not been drawn yet"));
      return Plotly.toImage(target, { format, width, height, scale });
    },

    // PDF: the SVG goes in #print, the only thing @media print shows; C# then prints the page.
    preparePrint(svgDataUrl, width, height) {
      const el = document.getElementById("print");
      el.innerHTML = decodeURIComponent(svgDataUrl.slice(svgDataUrl.indexOf(",") + 1));
      el.style.width = width + "px";
      el.style.height = height + "px";
    },

    clearPrint() {
      document.getElementById("print").innerHTML = "";
    },

    // Keyboard shortcuts: one handler for the page, routed to the same commands as the menus. Inside a text
    // box the editing keys (undo, copy, paste…) stay the text box's.
    keys(ref, handled) {
      const textKeys = new Set(["Ctrl+Z", "Ctrl+Y", "Ctrl+Shift+Z", "Ctrl+A", "Ctrl+C", "Ctrl+V", "Ctrl+X"]);
      const set = new Set(handled);
      document.addEventListener("keydown", (e) => {
        if (["Control", "Shift", "Alt", "Meta"].includes(e.key)) return;
        let key = e.key.length === 1 ? e.key.toUpperCase() : e.key;
        if (e.code && e.code.startsWith("Digit")) key = e.code.slice(5);
        const combo = (e.ctrlKey ? "Ctrl+" : "") + (e.altKey ? "Alt+" : "") + (e.shiftKey ? "Shift+" : "") + key;
        if (!set.has(combo)) return;
        const t = e.target;
        const editing = t && (t.tagName === "INPUT" || t.tagName === "TEXTAREA" || t.isContentEditable);
        if (editing && (textKeys.has(combo) || combo === "Escape" && t.tagName === "SELECT")) return;
        e.preventDefault();
        ref.invokeMethodAsync("OnKey", combo);
      });
      // Don't let a file dropped from Explorer navigate the page away.
      document.addEventListener("dragover", (e) => { if (e.dataTransfer && e.dataTransfer.types.includes("Files")) e.preventDefault(); });
      document.addEventListener("drop", (e) => { if (e.dataTransfer && e.dataTransfer.types.includes("Files")) e.preventDefault(); });
    },

    // The table panel's top edge: drag to change its height (kept between 90 px and 75 % of the window).
    resizer(handle, panel) {
      let startY = 0, startH = 0;
      panel.style.height = "240px";
      handle.addEventListener("pointerdown", (e) => {
        startY = e.clientY;
        startH = panel.getBoundingClientRect().height;
        handle.setPointerCapture(e.pointerId);
        e.preventDefault();
      });
      handle.addEventListener("pointermove", (e) => {
        if (!handle.hasPointerCapture(e.pointerId)) return;
        const h = Math.max(90, Math.min(window.innerHeight * 0.75, startH + startY - e.clientY));
        panel.style.height = h + "px";
      });
    },

    // Insert text at the cursor of a text box (the calculated-field dialog); returns the new value.
    insert(el, text, close) {
      const s = el.selectionStart, e = el.selectionEnd;
      const sel = el.value.slice(s, e);
      el.value = el.value.slice(0, s) + text + sel + close + el.value.slice(e);
      const pos = s + text.length + sel.length;
      el.focus();
      el.setSelectionRange(pos, pos);
      return el.value;
    },

    focus(el) {
      if (el) { el.focus(); if (el.select) el.select(); }
    },

    // Dragging with pointer events: HTML5 drag and drop needs the OS drag loop, which the WebView2 composition
    // control does not provide. Sources carry data-drag ("field" with data-ds/data-field, or "tab" with
    // data-index); targets carry data-drop. C# decides what a target accepts (it renders those with "accepts").
    drag(ref) {
      let start = null;     // { x, y, el } while the button is down
      let ghost = null;     // the label that follows the pointer once dragging
      let over = null;
      let suppressClick = false;

      const targetAt = (x, y) => {
        const el = document.elementFromPoint(x, y);
        return el ? el.closest("[data-drop]") : null;
      };
      const setOver = (el) => {
        if (over === el) return;
        if (over) over.classList.remove("over");
        over = el && el.classList.contains("accepts") ? el : null;
        if (over) over.classList.add("over");
      };
      const finish = (target) => {
        if (ghost) { ghost.remove(); ghost = null; }
        document.body.classList.remove("dragging-now");
        setOver(null);
        ref.invokeMethodAsync("OnDrop", target);
      };

      document.addEventListener("pointerdown", (e) => {
        if (e.button !== 0) return;
        const el = e.target.closest("[data-drag]");
        if (el && !e.target.closest("button.x")) start = { x: e.clientX, y: e.clientY, el };
      });
      document.addEventListener("pointermove", (e) => {
        if (!start) return;
        if (!ghost) {
          if (Math.abs(e.clientX - start.x) + Math.abs(e.clientY - start.y) < 5) return;
          const el = start.el;
          ghost = document.createElement("div");
          ghost.className = "drag-ghost";
          ghost.textContent = el.dataset.drag === "field" ? el.dataset.field : el.textContent.trim();
          document.body.appendChild(ghost);
          document.body.classList.add("dragging-now");
          if (el.dataset.drag === "field") ref.invokeMethodAsync("OnDragField", el.dataset.ds, el.dataset.field);
          else ref.invokeMethodAsync("OnDragTab", parseInt(el.dataset.index, 10));
        }
        ghost.style.left = e.clientX + 12 + "px";
        ghost.style.top = e.clientY + 8 + "px";
        setOver(targetAt(e.clientX, e.clientY));
      });
      document.addEventListener("pointerup", (e) => {
        if (!start) return;
        start = null;
        if (!ghost) return;  // a click, not a drag
        suppressClick = true;  // a click follows only when pressed and released on the same element
        setTimeout(() => { suppressClick = false; }, 50);
        const t = targetAt(e.clientX, e.clientY);
        finish(t ? t.dataset.drop : null);
      });
      document.addEventListener("keydown", (e) => {
        if (e.key === "Escape" && ghost) { start = null; finish(null); }
      }, true);
      // The click that ends a drag must not also press whatever is under the pointer.
      document.addEventListener("click", (e) => {
        if (suppressClick) { suppressClick = false; e.stopPropagation(); e.preventDefault(); }
      }, true);
    },
  };
})();
