// ستون‌های پنهان فهرست‌ها (ColumnPicks). سرستون و خانه‌ها با یک stylesheet پنهان می‌شوند، پس ردیف‌هایی که Blazor بعداً می‌سازد هم درست‌اند؛
// ردیف جمع که colspan دارد خانه به خانه حساب می‌شود. نام ستون (نه شماره‌اش) ذخیره می‌شود.
window.erpColumns = (() => {
    const pages = new Map();   // صفحه تب ← { hidden, style, id }
    let next = 1;
    const tableOf = page => page.querySelector('table.mud-table-root');
    const headOf = table => table?.tHead?.rows.length === 1 ? [...table.tHead.rows[0].cells] : []; // سرستون دوطبقه پشتیبانی نمی‌شود
    const title = cell => cell.innerText.trim() || cell.textContent.trim();

    const sync = page => {
        const state = pages.get(page), table = tableOf(page);
        if (!state || !table) return;
        const off = headOf(table).map((c, i) => i > 0 && state.hidden.has((c.dataset.title ??= title(c))));
        if (table.dataset.cols !== state.id) table.dataset.cols = state.id;
        const css = off.map((h, i) => h ? `table[data-cols="${state.id}"]>thead>tr>:nth-child(${i + 1}),table[data-cols="${state.id}"]>tbody>tr>td:nth-child(${i + 1}):not([colspan])` : '')
            .filter(Boolean).join(',');
        const text = css ? css + '{display:none!important}' : '';
        if (state.style.textContent !== text) state.style.textContent = text;
        for (const row of table.tFoot?.rows ?? []) {
            let at = 0;
            for (const cell of row.cells) {
                const span = +(cell.dataset.span ??= cell.colSpan);
                const left = off.length ? off.slice(at, at + span).filter(h => !h).length : span;
                at += span;
                const none = left === 0 ? 'none' : '';
                if (cell.style.display !== none) cell.style.display = none;
                if (left && cell.colSpan !== left) cell.colSpan = left;
            }
        }
    };

    return {
        titles(anchor) {
            const page = anchor.closest('.tab-page');
            return headOf(tableOf(page)).slice(1).map(c => c.dataset.title ??= title(c)).filter(Boolean);
        },
        apply(anchor, hidden) {
            const page = anchor?.closest?.('.tab-page');
            if (!page) return;
            let state = pages.get(page);
            if (!state) {
                if (!hidden.length) return;
                state = { id: 'c' + next++, style: document.head.appendChild(document.createElement('style')) };
                pages.set(page, state);
                // جدول بعد از خواندن داده ساخته یا عوض می‌شود؛ پیش از رسم صفحه دوباره اعمال می‌شود
                new MutationObserver(() => sync(page)).observe(page, { childList: true, subtree: true });
                for (const p of pages.keys()) if (!p.isConnected) { pages.get(p).style.remove(); pages.delete(p); }
            }
            state.hidden = new Set(hidden);
            sync(page);
        }
    };
})();
