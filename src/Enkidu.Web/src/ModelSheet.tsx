import { useEffect, useState } from 'react';
import { models, said, type Change } from './api';
import { matching, modelName, price, type Models } from './models';
import { Sheet } from './Sheet';

// How many are listed before the words have to narrow them.
const most = 50;

/** Which model answers a chat, and how much it reasons. */
export function ModelSheet({
  model,
  reasoning,
  fallback,
  onChoose,
  onClose,
}: {
  /** What the chat has chosen; null for none of its own. */
  model: string | null;
  reasoning: string | null;
  /** What answers a chat that chose none, where its agent has a model. */
  fallback: string | null;
  onChoose: (chosen: Change) => Promise<unknown>;
  onClose: () => void;
}) {
  const [list, setList] = useState<Models | null>(null);
  const [words, setWords] = useState('');
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  useEffect(() => void models().then(setList, failure => setProblem(said(failure))), []);

  const usual = fallback ?? list?.defaultModel;
  const levels = list?.items.find(one => one.id === (model ?? usual))?.reasoning.levels ?? [];
  const found = list ? matching(list.items, words) : [];

  async function choose(chosen: Change) {
    setBusy(true);
    setProblem('');
    try {
      await onChoose(chosen);
    } catch (failure) {
      setProblem(said(failure));
    }

    setBusy(false);
  }

  const row = (id: string | null, title: string, small: string) => (
    <button key={id ?? ''} type="button" className="row" aria-pressed={model === id} disabled={busy} onClick={() => void choose({ model: id ?? '' })}>
      <span className={model === id ? 'dot ok' : 'dot'} />
      <span>
        <span className="t">{title}</span>
        {small && <span className="small">{small}</span>}
      </span>
    </button>
  );

  return (
    <Sheet label="Model and reasoning" onClose={onClose}>
      {levels.length > 0 && (
        <>
          <h2 className="group">Reasoning</h2>
          <div className="choices">
            {[null, ...levels].map(level => (
              <button
                key={level ?? ''}
                type="button"
                className="btn"
                aria-pressed={reasoning === level}
                disabled={busy}
                onClick={() => void choose({ reasoning: level ?? '' })}
              >
                {level ?? 'default'}
              </button>
            ))}
          </div>
        </>
      )}
      <h2 className="group">Model</h2>
      <p className="problem" role="alert">
        {problem}
      </p>
      {list && (
        <>
          <input className="input" type="search" aria-label="Search models" placeholder="Search models" value={words} onChange={event => setWords(event.target.value)} />
          <div className="list">
            {!words.trim() && row(null, 'Default', usual ? modelName(usual) : '')}
            {found.slice(0, most).map(one => row(one.id, modelName(one.id), [one.provider, price(one)].filter(Boolean).join(' · ')))}
          </div>
          {found.length > most && <p className="note">{found.length - most} more. Add words to narrow the list.</p>}
          {found.length === 0 && <p className="note">No model matches.</p>}
        </>
      )}
      <button type="button" className="btn go" onClick={onClose}>
        Done
      </button>
    </Sheet>
  );
}
