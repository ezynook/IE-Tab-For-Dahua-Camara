// Exercise the same IE-compatible script embedded in the executable.
const assert = require('assert').strict;
const { JSDOM } = require('jsdom');
const script = require('fs').readFileSync('app/LiveStream.js', 'utf8');
const buttons = '<div><button class="stream active">Main Stream</button><button>Sub Stream 1</button><button>Sub Stream 2</button></div>';
let count = 0;
function page(body, title = 'WEB SERVICE', nav = '<a class="selected">Live</a><a>Setup</a>') {
    const { window } = new JSDOM('<title>' + title + '</title>' + nav + body, { runScripts: 'outside-only' });
    const doc = window.document;
    // jsdom has no layout engine. Simulate only the layout box of a rendered control.
    window.HTMLElement.prototype.getBoundingClientRect = function () {
        return {left:0, top:0, right:this.closest('[hidden]') ? 0 : 80, bottom:20};
    };
    const events = [];
    doc.addEventListener('click', e => { events.push(e.target.textContent); e.preventDefault(); });
    doc.addEventListener('change', e => events.push(e.target.value));
    return { doc, events, run: (sub, verify = false) => window.eval(script + '(' + sub + ',' + verify + ')') };
}
function check(actual, expected) { assert.deepEqual(actual, expected); count++; }
let p = page(buttons);
check(p.run(false), 'matched');
check(p.events, []);
check(p.run(true), 'requested');
check(p.run(true, true), 'waiting');
check(p.events, ['Sub Stream 1']);
p.doc.querySelectorAll('button')[0].className = 'inactive';
p.doc.querySelectorAll('button')[1].className = 'stream-selected';
check(p.run(true), 'matched');
check(p.run(false), 'requested');
check(p.events, ['Sub Stream 1','Main Stream']);

p = page('<ul><li aria-pressed="true"><span>Main Stream</span></li><li><span>Sub Stream</span></li></ul>');
check(p.run(true), 'requested');
check(p.events, ['Sub Stream']);
p = page('<select><option value="0">Main Stream</option><option value="1">Sub Stream 1</option></select>');
check(p.run(true), 'requested');
check(p.run(true), 'matched');
check(p.run(false), 'requested');
check(p.events, ['1', '0']);

p = page('<div><button class="selected">สตรีมหลัก</button></div><div><button>สตรีมรอง 1</button></div>',
    'Dahua', '<a class="active">ภาพสด</a>');
check(p.run(true), 'requested');
check(p.events, ['สตรีมรอง 1']);
for (const candidate of [
    page(buttons.replace('stream active', 'not-active')),
    page(buttons.replace('stream active', 'un-selected')),
    page(buttons.replace('stream active"', 'stream active" aria-pressed="false"')),
    page(buttons.replace('<button>Sub Stream 1', '<button class="stream-disabled">Sub Stream 1')),
    page(buttons.replace('stream active', 'inactive')),
    page(buttons.replace('<button>Sub Stream 1', '<button disabled>Sub Stream 1')),
    page(buttons.replace('<button>Sub Stream 1', '<button class="active">Sub Stream 1')),
    page(buttons.replace('Sub Stream 1', 'Sub Stream 2')),
    page('<section hidden>' + buttons + '</section>'),
    page('<form>' + buttons + '</form>'),
    page(buttons + buttons),
    page(buttons, 'Unrelated video site'),
    page(buttons, 'WEB SERVICE', '<a>Live</a><a class="active">Setup</a>'),
    page(buttons, 'WEB SERVICE', '<a class="active">Playback</a>'),
    page('<div><a class="active">Main Stream</a><a href="/change">Sub Stream 1</a></div>'),
    page('<input type="password">')
]) {
    candidate.run(true);
    candidate.run(false);
    check(candidate.events, []);
}
console.log('PASS ' + count + ' Live stream DOM checks');
