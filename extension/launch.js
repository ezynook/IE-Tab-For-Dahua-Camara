const params = new URLSearchParams(location.search);
const target = params.get('u') || '';
const mode = params.get('mode') || '';
const newWindow = params.get('w') === '1';
// "ieview:window:<url>" tells IE Viewer 1.2+ to give the page a window of its own.
const protocolUrl = 'ieview:' + (newWindow ? 'window:' : '') + encodeURIComponent(target);

if (newWindow) {
  document.querySelector('h1').textContent = 'กำลังเปิดด้วย IE Viewer (หน้าต่างใหม่)…';
}

document.getElementById('url').textContent = target;

const retry = document.getElementById('retry');
retry.href = protocolUrl; // a real link, so a click always counts as a user gesture

const back = document.getElementById('back');
if (mode === 'newtab' || history.length <= 1) back.textContent = 'ปิดแท็บนี้';

back.addEventListener('click', () => {
  if (mode !== 'newtab' && history.length > 1) {
    history.back();
  } else {
    chrome.tabs.getCurrent((tab) => tab && chrome.tabs.remove(tab.id));
  }
});

document.getElementById('stay').addEventListener('click', () => {
  if (!/^https?:\/\//i.test(target)) return;
  chrome.tabs.getCurrent(async (tab) => {
    if (tab) {
      await chrome.storage.session.set({ ['bypass:' + tab.id]: new URL(target).host });
    }
    location.href = target;
  });
});

// Launch automatically once when the page opens.
if (/^https?:\/\//i.test(target)) {
  location.href = protocolUrl;
}
