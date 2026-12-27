import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { App } from './App';
import './styles.css';
import { paintBars, savedTheme, applyTheme } from './theme';

applyTheme(savedTheme());
matchMedia('(prefers-color-scheme: dark)').addEventListener('change', paintBars);

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
