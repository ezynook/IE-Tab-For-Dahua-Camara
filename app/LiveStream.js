// IE11 / MSHTML. A follow-up check can only read the selection, never toggle it.
// Dahua Live buttons are toggles. Never click if the current selection is ambiguous.
(function (wantSub, verifyOnly) {
    'use strict';
    var doc = document;
    if (!doc.body || !/\bdahua\b|\bweb\s*service\b/i.test(doc.title)) return 'waiting';

    function label(el) {
        var text = el.tagName === 'INPUT' ? el.value : el.textContent;
        return (text || el.title || '').toLowerCase().replace(/[\s_-]+/g, '');
    }
    function kind(el) {
        var name = label(el);
        if (/^(mainstream|สตรีมหลัก|主码流)$/.test(name)) return 'main';
        if (/^(substream1?|extrastream1?|สตรีมรอง1?|辅码流1?|子码流1?)$/.test(name)) return 'sub';
        return '';
    }
    function visible(el) {
        var rect = el.getBoundingClientRect();
        return rect.right > rect.left && rect.bottom > rect.top &&
            window.getComputedStyle(el).visibility === 'visible';
    }
    function selected(el) {
        if (el.getAttribute('aria-pressed') === 'false' || el.getAttribute('aria-selected') === 'false' ||
            /(^|[\s_-])(not|un)[_-](active|selected|checked)/i.test(el.className)) return false;
        return el.getAttribute('aria-pressed') === 'true' || el.getAttribute('aria-selected') === 'true' ||
            /(^|[\s_-])(active|selected|checked|current|on|sel)(\s|$)/i.test(el.className);
    }
    function safe(el) {
        for (var n = el; n && n !== doc.body; n = n.parentElement) {
            if (n.tagName === 'FORM' || n.disabled || n.getAttribute('aria-disabled') === 'true' ||
                /(^|[\s_-])disabled(\s|$)/i.test(n.className) || n.isContentEditable) return false;
            if (n.tagName === 'A' && !/^(#|javascript:\s*(void\(0\))?;?)?$/i.test(n.getAttribute('href') || ''))
                return false;
        }
        return true;
    }
    // A caption can be inside a button, with the selection class on its list item.
    function control(box) {
        var node = box, active = selected(box);
        var inner = box.querySelectorAll('button,a,input,[role=button],[role=tab]');
        if (inner.length > 1) return null;
        if (inner.length) {
            node = inner[0];
            if (!safe(node) || !visible(node) || kind(node) !== kind(box)) return null;
            active = active || selected(node);
        }
        return {node: node, active: active};
    }

    var nodes = doc.querySelectorAll('a,button,input[type=button],li,span,div,select,[role=tab],[role=button]');
    var live = false, main = [], sub = [], menus = [];
    for (var i = 0; i < nodes.length; i++) {
        var el = nodes[i];
        if (el.tagName === 'SELECT') {
            if (!el.multiple && visible(el) && safe(el)) menus.push(el);
            continue;
        }
        if (el.childElementCount > 2 || (el.textContent || '').length > 60) continue;
        var name = label(el);
        if (/^(live|liveview|preview|ดูสด|ภาพสด|预览|实时监视)$/.test(name) &&
            visible(el) && (selected(el) || selected(el.parentElement))) live = true;
        if (/^(setup|settings|playback|ตั้งค่า|ดูย้อนหลัง|设置|回放)$/.test(name) &&
            visible(el) && (selected(el) || selected(el.parentElement))) return 'waiting';
        var type = kind(el);
        if (!type || !visible(el) || !safe(el)) continue;
        // One candidate per control, even if its caption is wrapped in spans.
        if (el.parentElement !== doc.body && kind(el.parentElement) === type) continue;
        (type === 'main' ? main : sub).push(el);
    }
    if (!live) return 'waiting';

    var pairs = [];
    if (main.length === 1 && sub.length === 1 && main[0].parentElement === sub[0].parentElement)
        pairs.push({ main: main[0], sub: sub[0] });
    for (i = 0; i < menus.length; i++) {
        var menu = menus[i], pair = { menu: menu };
        for (var j = 0; j < menu.options.length; j++) {
            var option = menu.options[j], key = kind(option);
            if (!key) continue;
            if (pair[key]) return 'unknown';
            pair[key] = option;
        }
        if (pair.main && pair.sub) pairs.push(pair);
    }
    if (pairs.length !== 1) return 'unknown';
    var controls = pairs[0], target = wantSub ? controls.sub : controls.main;
    if (controls.menu) {
        if (target.disabled || target.parentElement.disabled) return 'unknown';
        if (target.selected) return 'matched';
        if (!controls.main.selected && !controls.sub.selected) return 'unknown';
        if (verifyOnly) return 'waiting';
        var change = doc.createEvent('HTMLEvents');
        change.initEvent('change', true, false);
        controls.menu.selectedIndex = target.index;
        controls.menu.dispatchEvent(change);
    } else {
        var primary = control(controls.main), secondary = control(controls.sub);
        if (!primary || !secondary || primary.active === secondary.active) return 'unknown';
        var button = wantSub ? secondary : primary;
        if (button.active) return 'matched';
        if (verifyOnly) return 'waiting';
        button.node.click();
    }
    return 'requested';
})
