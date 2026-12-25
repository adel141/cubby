// The loading page in client/index.html. The home page moves its bar while its view loads and takes it away when the
// view is ready or has failed; every other page takes it away at once.

const splash = document.getElementById('splash');
let shown = 0;

/** Moves the bar to a part between 0 and 1. It never moves back. */
export function showProgress(part: number) {
  shown = Math.max(shown, part);
  splash?.style.setProperty('--part', String(shown));
  const output = splash?.querySelector('output');
  if (output) output.textContent = `${Math.round(shown * 100)}%`;
}

/** Fills the bar and slides the loading page away. */
export function hideSplash() {
  if (!splash || splash.classList.contains('done')) return;
  showProgress(1);
  splash.classList.add('done');
  setTimeout(() => splash.remove(), 900);
}
