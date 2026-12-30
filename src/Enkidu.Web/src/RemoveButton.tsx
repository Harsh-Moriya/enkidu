import { useState } from 'react';

/** Takes something away for good, after asking once more. */
export function RemoveButton({ what, busy, onRemove }: { what: string; busy: boolean; onRemove: () => void }) {
  const [asking, setAsking] = useState(false);
  return asking ? (
    <div className="card">
      <p>Remove {what}? This cannot be undone.</p>
      <div className="acts">
        <button type="button" className="btn bad" disabled={busy} onClick={onRemove}>
          Remove it
        </button>
        <button type="button" className="btn" onClick={() => setAsking(false)}>
          Keep it
        </button>
      </div>
    </div>
  ) : (
    <button type="button" className="btn bad" disabled={busy} onClick={() => setAsking(true)}>
      Remove
    </button>
  );
}
