(() => {
  const dialog = document.getElementById('dino-dialog');
  const host = document.getElementById('dino-frame-host');
  document.getElementById('experiment-dino').addEventListener('click', () => {
    if (dialog.open) return;
    const frame = document.createElement('iframe');
    // Keep the original game outside the app origin and native host bridge.
    frame.setAttribute('sandbox', 'allow-scripts');
    frame.title = 'google dino';
    frame.src = 'dino/index.html';
    frame.addEventListener('load', () => { if (dialog.open) frame.focus(); }, { once: true });
    host.replaceChildren(frame);
    dialog.showModal();
  });
  dialog.addEventListener('close', () => host.replaceChildren());
})();
