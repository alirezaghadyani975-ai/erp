// ورود ردیف با صفحه‌کلید در جدول‌های ثبت (table.voucher-grid) و چسباندن ردیف از اکسل.
//   Enter خانه بعد (در خانه آخر: ردیف تازه)، ↑ و ↓ همان ستون در ردیف بالا و پایین، Insert ردیف تازه،
//   Ctrl+Delete حذف ردیف، Ctrl+D کپی از خانه بالا، = نشاندن اختلاف سند در این ردیف (دکمه data-balance)
// دکمه «ردیف جدید» هر جدول data-add-line دارد. همه چیز با کلیک روی دکمه‌های خود فرم انجام می‌شود؛ منطق در Blazor است.
(() => {
    const FIELD = 'input:not([type=hidden]):not([type=checkbox]):not([type=radio]):not([type=file]), textarea, .mud-select [tabindex="0"]';
    const visible = el => el.getClientRects().length > 0 && !el.matches(':disabled');
    const gridOf = el => el instanceof Element ? el.closest('table.voucher-grid') : null;
    const fields = row => [...row.querySelectorAll(FIELD)].filter(visible);
    const extra = row => row?.matches('.line-details, .trade-line-desc');
    const mainRows = grid => [...grid.tBodies].flatMap(b => [...b.rows]).filter(r => !extra(r));
    const mainRow = el => { const r = el.closest('tr'); return extra(r) ? r.previousElementSibling : r; };
    const isPicker = el => !!el.closest('.mud-select, .mud-autocomplete, .mud-picker');
    const isAutocomplete = el => !!el.closest('.mud-autocomplete');
    const wait = ms => new Promise(r => setTimeout(r, ms));
    const listOpen = () => document.querySelector('.mud-popover-open .mud-list-item:not(.mud-list-item-disabled)');

    /** خانه‌های یک ردیف به ترتیب ورود؛ تفصیلی‌ها بلافاصله بعد از معین می‌آیند. */
    const order = row => {
        const own = fields(row), next = row.nextElementSibling;
        if (!extra(next)) return own;
        return next.matches('.line-details') ? [own[0], ...fields(next), ...own.slice(1)].filter(Boolean) : [...own, ...fields(next)];
    };

    const focus = el => {
        if (!el) return;
        el.focus();
        el.scrollIntoView({ block: 'nearest', inline: 'nearest' });
        if (el.select && !el.readOnly) el.select();
    };

    /** نزدیک‌ترین نشانه (دکمه ردیف جدید، گیرنده چسباندن) در همان بخش از فرم. */
    const near = (grid, selector) => {
        for (let n = grid.parentElement; n && !n.matches('.tab-page, .mud-dialog'); n = n.parentElement) {
            const found = n.querySelector(selector);
            if (found) return found;
        }
        return null;
    };

    const addRow = async grid => {
        const button = near(grid, 'button[data-add-line]:not(:disabled)');
        if (!button) return;
        const before = mainRows(grid).length;
        document.activeElement?.blur(); // مقدار خانه جاری ثبت شود
        button.click();
        for (let i = 0; i < 50; i++) {
            await wait(40);
            const rows = mainRows(grid);
            if (rows.length > before) return focus(order(rows[rows.length - 1])[0]);
        }
    };

    const hasValue = el => (el.value ?? el.innerText ?? '').trim() !== '';
    const number = el => parseFloat((el.value ?? '').replace(/[^\d.]/g, '')) || 0;

    const advance = (el, grid) => {
        const row = mainRow(el), rows = mainRows(grid), cells = order(row);
        let i = cells.indexOf(el) + 1;
        // بدهکار پر شده: بستانکار همان ردیف رد می‌شود
        if (el.closest('td.col-amount') && number(el) > 0) while (cells[i]?.closest('td.col-amount')) i++;
        if (cells[i]) return focus(cells[i]);
        const next = rows[rows.indexOf(row) + 1];
        if (next) return focus(order(next)[0]);
        if (hasValue(cells[0])) return addRow(grid); // پشت سر هم ردیف خالی ساخته نشود
    };

    let typed = null;       // خانه انتخاب‌گری که کاربر در آن تایپ کرده و هنوز انتخاب نشده
    let typedAt = 0, staleList = '';
    let browsed = null;     // خانه‌ای که کاربر با ↑ و ↓ در فهرستش گشته است
    let swallowUp = false;  // keyup همان Enter در خانه تازه فهرست را باز نکند
    let replay = false;

    const press = el => {
        replay = true;
        for (const type of ['keydown', 'keyup'])
            el.dispatchEvent(new KeyboardEvent(type, { key: 'Enter', code: 'Enter', keyCode: 13, which: 13, bubbles: true, cancelable: true }));
        replay = false;
    };

    const plain = s => s.replace(/[۰-۹]/g, d => '۰۱۲۳۴۵۶۷۸۹'.indexOf(d)).replace(/[٠-٩]/g, d => '٠١٢٣٤٥٦٧٨٩'.indexOf(d))
        .replace(/ي/g, 'ی').replace(/ك/g, 'ک').replace(/[\s‌]+/g, ' ').trim();
    const listText = () => [...document.querySelectorAll('.mud-popover-open .mud-list-item')].map(i => i.innerText).join('|');

    /** فهرست باز نتیجه همین متن است، نه نتیجه قبل از تایپ (جستجو با تأخیر می‌رسد). */
    const fresh = el => {
        const first = listOpen();
        if (!first) return false;
        const age = Date.now() - typedAt;
        return plain(first.innerText).includes(plain(el.value)) || (age > 400 && listText() !== staleList) || age > 2500; // بارکد و کد ملی در متن فهرست نیست
    };

    /** Enter روی انتخاب‌گر: صبر تا نتیجه جستجوی همین متن برسد، انتخاب اولین نتیجه، بعد خانه بعد. */
    const pick = async (el, grid) => {
        if (typed === el) {
            for (let i = 0; i < 80 && !fresh(el); i++) await wait(40);
            if (!fresh(el) || document.activeElement !== el) return;
            await wait(80);
        }
        press(el);
        for (let i = 0; i < 40 && listOpen(); i++) await wait(40);
        typed = browsed = null;
        await wait(60); // ردیف تفصیلی معین تازه برسد
        if (document.activeElement === el && hasValue(el)) advance(el, grid);
    };

    document.addEventListener('input', e => {
        if (gridOf(e.target) && isAutocomplete(e.target)) [typed, typedAt, staleList, browsed] = [e.target, Date.now(), listText(), null];
    }, true);
    document.addEventListener('keyup', e => {
        if (replay || e.key !== 'Enter' || !swallowUp) return;
        swallowUp = false;
        e.stopImmediatePropagation();
    }, true);

    document.addEventListener('keydown', e => {
        const el = e.target, grid = gridOf(el);
        if (replay || !grid || e.isComposing || !el.matches(FIELD)) return;
        const ctrl = e.ctrlKey || e.metaKey;
        const stop = () => { e.preventDefault(); e.stopImmediatePropagation(); };
        if (isAutocomplete(el) && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) browsed = el;

        if (e.key === 'Enter' && !ctrl && !e.altKey && !e.shiftKey) {
            if (el.matches('textarea')) return;
            if (isAutocomplete(el)) {
                stop();
                swallowUp = true;
                // فقط چیزی که کاربر تایپ کرده یا با ↑ و ↓ رویش رفته انتخاب می‌شود، نه اولین قلم فهرست
                if ((typed === el && hasValue(el)) || (browsed === el && listOpen())) pick(el, grid);
                else if (hasValue(el)) advance(el, grid);
                return;
            }
            if (el.closest('.mud-select') && (listOpen() || !hasValue(el))) return; // خود فهرست باز شود یا انتخاب کند
            stop();
            swallowUp = true;
            advance(el, grid);
        } else if ((e.key === 'ArrowDown' || e.key === 'ArrowUp') && !ctrl && !e.altKey && !isPicker(el)) {
            stop();
            const rows = mainRows(grid), row = el.closest('tr'), cell = el.closest('td');
            const target = rows[rows.indexOf(mainRow(el)) + (e.key === 'ArrowDown' ? 1 : -1)];
            if (target && !extra(row)) focus(target.cells[cell.cellIndex]?.querySelectorAll(FIELD)[[...cell.querySelectorAll(FIELD)].indexOf(el)]);
        } else if (e.key === 'Insert' && !ctrl && !e.shiftKey) {
            stop();
            addRow(grid);
        } else if (e.key === 'Delete' && ctrl) {
            const row = mainRow(el), rows = mainRows(grid), index = rows.indexOf(row);
            const button = row.querySelector('button[aria-label="حذف ردیف"]:not(:disabled)');
            if (!button) return;
            stop();
            button.click();
            setTimeout(() => { const left = mainRows(grid); focus(left.length ? order(left[Math.min(index, left.length - 1)])[0] : null); }, 250);
        } else if (e.code === 'KeyD' && ctrl && !e.altKey) {
            stop();
            const rows = mainRows(grid), row = el.closest('tr'), cell = el.closest('td'), above = rows[rows.indexOf(row) - 1];
            if (!above || isPicker(el)) return;
            const source = above.cells[cell.cellIndex]?.querySelector('input, textarea');
            if (!source) return;
            const proto = el.matches('textarea') ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
            Object.getOwnPropertyDescriptor(proto, 'value').set.call(el, source.value);
            el.dispatchEvent(new Event('input', { bubbles: true }));
            el.dispatchEvent(new Event('change', { bubbles: true }));
        } else if (e.key === '=' && el.closest('td.col-amount')) {
            const button = mainRow(el).querySelector('button[data-balance]');
            if (!button) return;
            stop();
            button.click();
        }
    }, true);

    // دکمه «کالای تازه» و «شخص تازه» داخل فهرست باز: با رفتن فوکوس، فهرست پیش از رسیدن کلیک بسته می‌شود
    document.addEventListener('mousedown', e => { if (e.target instanceof Element && e.target.closest('.quick-create')) e.preventDefault(); }, true);

    // ---------------------------------------------------------------- چسباندن از اکسل
    const receivers = new Map();
    window.erpPaste = {
        attach(id, dotnet) { receivers.set(id, dotnet); },
        detach(id) { receivers.delete(id); }
    };
    document.addEventListener('paste', e => {
        const box = e.target instanceof Element ? e.target.closest('[data-paste-box]') : null;
        const grid = gridOf(e.target);
        const id = box?.dataset.pasteBox ?? (grid && near(grid, '[data-paste-root]')?.dataset.pasteRoot);
        const text = e.clipboardData?.getData('text/plain') ?? '';
        if (!id || !receivers.has(id) || !text.trim()) return;
        // یک خانه تنها در جدول فرم، چسباندن معمولی است
        if (!box && !/[\t\n]/.test(text.replace(/[\r\n]+$/, ''))) return;
        e.preventDefault();
        e.stopPropagation();
        if (!box) e.target.blur(); // فهرست باز خانه جاری پشت پنجره نماند
        // جریان، نه رشته: متن بزرگ از سقف پیام اتصال رد می‌شود
        receivers.get(id).invokeMethodAsync('OnPasteAsync', DotNet.createJSStreamReference(new TextEncoder().encode(text)));
    }, true);
})();
