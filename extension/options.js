const box = document.getElementById('rules');
const radios = document.querySelectorAll('input[name="openIn"]');

chrome.storage.sync.get(['rules', 'openIn']).then(({ rules = '', openIn = 'tab' }) => {
  box.value = rules;
  radios.forEach((r) => (r.checked = r.value === openIn));
});

function selectedOpenIn() {
  const checked = document.querySelector('input[name="openIn"]:checked');
  return checked ? checked.value : 'tab';
}

// Both buttons save the whole page.
async function save(statusId) {
  await chrome.storage.sync.set({ rules: box.value, openIn: selectedOpenIn() });
  const status = document.getElementById(statusId);
  status.textContent = 'บันทึกแล้ว';
  setTimeout(() => (status.textContent = ''), 2000);
}

document.getElementById('save').addEventListener('click', () => save('status'));
document.getElementById('save2').addEventListener('click', () => save('status2'));
