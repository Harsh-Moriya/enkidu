import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './App';
import './install';
import './styles.css';
import { paintBars, savedTheme, applyTheme } from './theme';

applyTheme(savedTheme());
matchMedia('(prefers-color-scheme: dark)').addEventListener('change', paintBars);

// The browser's own menu is left where it is needed: to paste in a field, and to copy what a command, a code or an opened file holds.
addEventListener('contextmenu', event => {
  if (!(event.target as Element).closest('input, textarea, pre, code, .selectable, .read')) {
    event.preventDefault();
  }
});

if ('serviceWorker' in navigator) {
  void navigator.serviceWorker.register('/sw.js');
  // A notification that was pressed while the app was open says where to go.
  navigator.serviceWorker.addEventListener('message', event => {
    location.hash = (event.data as { hash: string }).hash;
  });
}

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
