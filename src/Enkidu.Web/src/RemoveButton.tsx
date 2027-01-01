import { useState } from 'react';

/** Takes something away after asking once more: for good, unless what is asked says otherwise. */
export function RemoveButton({ what, warning, busy, onRemove }: { what: string; warning?: string; busy: boolean; onRemove: () => void }) {
  const [asking, setAsking] = useState(false);
  return asking ? (
    <div className="card">
      <p>
        Remove {what}? {warning ?? 'This cannot be undone.'}
      </p>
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
