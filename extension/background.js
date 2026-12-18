// Sends pages to the IE Viewer desktop app through the ieview: URL protocol.
// Every launch goes through launch.html, a small extension page that triggers the protocol
// and lets the user retry, go back, or continue in this browser.

const LAUNCH_PAGE = chrome.runtime.getURL('launch.html');

function isWebUrl(url) {
  return /^https?:\/\//i.test(url || '');
}

function launchUrl(url, mode) {
  return LAUNCH_PAGE + '?u=' + encodeURIComponent(url) + (mode ? '&mode=' + mode : '');
}

// --- auto-open rules -------------------------------------------------------------------------
// Each rule is one line:
//   192.168.1.108          -> host name / IP (wildcards allowed: 192.168.1.*)
//   192.168.1.108:8080     -> host with port
//   http://cam.local/web/  -> URL prefix (wildcards allowed)
//   # comment

function wildcardToRegex(pattern) {
  const body = pattern
    .split('*')
    .map((part) => part.replace(/[.+?^${}()|[\]\\]/g, '\\$&'))
    .join('.*');
  return new RegExp('^' + body + '$', 'i');
}

function ruleMatches(rule, url) {
  rule = (rule || '').trim();
  if (!rule || rule.startsWith('#')) return false;
  let u;
  try {
    u = new URL(url);
  } catch (e) {
    return false;
  }
  if (rule.includes('://')) {
    return wildcardToRegex(rule.endsWith('*') ? rule : rule + '*').test(url);
  }
  const target = rule.includes(':') ? u.host : u.hostname;
  return wildcardToRegex(rule).test(target);
}

async function getRules() {
  const { rules = '' } = await chrome.storage.sync.get('rules');
  return rules.split(/\r?\n/);
}

// --- toolbar button and right-click menu -----------------------------------------------------

chrome.runtime.onInstalled.addListener(() => {
  chrome.contextMenus.removeAll(() => {
    chrome.contextMenus.create({ id: 'page', title: 'เปิดหน้านี้ด้วย IE Viewer', contexts: ['page'] });
    chrome.contextMenus.create({ id: 'link', title: 'เปิดลิงก์นี้ด้วย IE Viewer', contexts: ['link'] });
  });
});

chrome.action.onClicked.addListener((tab) => {
  if (!isWebUrl(tab.url)) {
    chrome.runtime.openOptionsPage();
    return;
  }
  chrome.tabs.update(tab.id, { url: launchUrl(tab.url) });
});

chrome.contextMenus.onClicked.addListener((info, tab) => {
  if (info.menuItemId === 'link' && isWebUrl(info.linkUrl)) {
    chrome.tabs.create({ url: launchUrl(info.linkUrl, 'newtab'), index: tab ? tab.index + 1 : undefined });
  } else if (info.menuItemId === 'page' && tab && isWebUrl(info.pageUrl)) {
    chrome.tabs.update(tab.id, { url: launchUrl(info.pageUrl) });
  }
});

// --- automatic redirect for listed sites -----------------------------------------------------

chrome.webNavigation.onBeforeNavigate.addListener(async (details) => {
  if (details.frameId !== 0 || !isWebUrl(details.url)) return;

  const rules = await getRules();
  if (!rules.some((r) => ruleMatches(r, details.url))) return;

  // The user chose "continue in this browser" for this host in this tab.
  const key = 'bypass:' + details.tabId;
  const stored = await chrome.storage.session.get(key);
  if (stored[key] && stored[key] === new URL(details.url).host) return;

  chrome.tabs.update(details.tabId, { url: launchUrl(details.url) });
});

chrome.tabs.onRemoved.addListener((tabId) => {
  chrome.storage.session.remove('bypass:' + tabId);
});
