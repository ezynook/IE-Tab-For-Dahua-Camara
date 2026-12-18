const params = new URLSearchParams(location.search);
const target = params.get('u') || '';
const mode = params.get('mode') || '';
const protocolUrl = 'ieview:' + encodeURIComponent(target);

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
