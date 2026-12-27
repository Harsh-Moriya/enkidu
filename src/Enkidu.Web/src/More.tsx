import { useState } from 'react';
import { post, type Status } from './api';
import { said } from './passkey';
import { applyTheme, savedTheme, type Theme } from './theme';

const themes: [Theme, string][] = [
  ['phone', 'As the phone'],
  ['light', 'Light'],
  ['dark', 'Dark'],
];

export function More({ status, onSignedOut }: { status: Status; onSignedOut: () => void }) {
  const [theme, setTheme] = useState(savedTheme);
  const [problem, setProblem] = useState('');

  function choose(chosen: Theme) {
    applyTheme(chosen);
    setTheme(chosen);
  }

  async function signOut() {
    try {
      await post('/auth/signout');
      onSignedOut();
    } catch (failure) {
      setProblem(said(failure));
    }
  }

  return (
    <>
      <header className="bar">
        <h1>More</h1>
      </header>
      <main className="scroll">
        <div className="narrow">
          <section className="card">
            <h2>Signed in</h2>
            <p>This device is signed in to Enkidu {status.version.split('+')[0]}. Tasks and files are still in the terminal.</p>
          </section>
          <section className="card">
            <h2>Appearance</h2>
            <div className="choices">
              {themes.map(([value, label]) => (
                <button key={value} type="button" className="btn" aria-pressed={theme === value} onClick={() => choose(value)}>
                  {label}
                </button>
              ))}
            </div>
          </section>
          <button type="button" className="btn" onClick={() => void signOut()}>
            Sign out
          </button>
          <p className="problem" role="alert">
            {problem}
          </p>
        </div>
      </main>
    </>
  );
}
