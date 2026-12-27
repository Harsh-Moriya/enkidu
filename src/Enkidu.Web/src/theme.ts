export type Theme = 'phone' | 'light' | 'dark';

const key = 'theme';

export function savedTheme(): Theme {
  const saved = localStorage.getItem(key);
  return saved === 'light' || saved === 'dark' ? saved : 'phone';
}

/** Shows the app light or dark, or as the phone is set, and keeps the choice. */
export function applyTheme(theme: Theme): void {
  if (theme === 'phone') {
    localStorage.removeItem(key);
    delete document.documentElement.dataset.theme;
  } else {
    localStorage.setItem(key, theme);
    document.documentElement.dataset.theme = theme;
  }

  paintBars();
}

/** Gives the phone's own bars the colour of the page. */
export function paintBars(): void {
  const colour = getComputedStyle(document.documentElement).getPropertyValue('--bg').trim();
  document.querySelector('meta[name="theme-color"]')!.setAttribute('content', colour);
}
