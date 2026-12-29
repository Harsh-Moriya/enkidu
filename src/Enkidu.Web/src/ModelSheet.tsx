import { useEffect, useState } from 'react';
import { models, said, type Change } from './api';
import { Choices } from './Choices';
import { modelOptions } from './options';
import { modelName, type Models } from './models';
import { Sheet } from './Sheet';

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
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  useEffect(() => void models().then(setList, failure => setProblem(said(failure))), []);

  const usual = fallback ?? list?.defaultModel;
  const levels = list?.items.find(one => one.id === (model ?? usual))?.reasoning.levels ?? [];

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
        <Choices
          options={[{ value: '', title: 'Default', small: usual ? modelName(usual) : '' }, ...modelOptions(list.items, model)]}
          value={model ?? ''}
          search="Search models"
          busy={busy}
          onChoose={chosen => void choose({ model: chosen })}
        />
      )}
      <button type="button" className="btn go" onClick={onClose}>
        Done
      </button>
    </Sheet>
  );
}
