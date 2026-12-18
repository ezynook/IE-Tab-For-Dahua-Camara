const box = document.getElementById('rules');
const status = document.getElementById('status');

chrome.storage.sync.get('rules').then(({ rules = '' }) => {
  box.value = rules;
});

document.getElementById('save').addEventListener('click', async () => {
  await chrome.storage.sync.set({ rules: box.value });
  status.textContent = 'บันทึกแล้ว';
  setTimeout(() => (status.textContent = ''), 2000);
});
