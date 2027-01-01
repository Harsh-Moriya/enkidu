import { useState } from 'react';
import { saidOfPasskey } from './passkey';
import { Sheet } from './Sheet';

/** Asks once before something is done, and says why when it cannot be. */
export function Confirm({
  label,
  question,
  yes,
  action,
  onClose,
}: {
  label: string;
  question: string;
  yes: string;
  action: () => Promise<unknown>;
  onClose: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  async function run() {
    setBusy(true);
    setProblem('');
    try {
      await action();
      onClose();
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
      setBusy(false);
    }
  }

  return (
    <Sheet label={label} onClose={onClose}>
      <p>{question}</p>
      <div className="acts">
        <button type="button" className="btn bad" disabled={busy} onClick={() => void run()}>
          {yes}
        </button>
        <button type="button" className="btn" onClick={onClose}>
          Keep
        </button>
      </div>
      {problem && (
        <p className="problem" role="alert">
          {problem}
        </p>
      )}
    </Sheet>
  );
}
