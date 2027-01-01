import { useState } from 'react';
import { Sheet } from './Sheet';

/** Why a suggestion is turned down, which may be left unsaid. */
export function RejectSheet({ busy = false, onReject, onClose }: { busy?: boolean; onReject: (note: string) => void; onClose: () => void }) {
  const [note, setNote] = useState('');

  return (
    <Sheet label="Reject suggestion" onClose={onClose}>
      <label className="lbl">
        Why (optional)
        <input className="input" value={note} onChange={event => setNote(event.target.value)} />
      </label>
      <p className="note">The same one is not suggested again.</p>
      <button type="button" className="btn bad" disabled={busy} onClick={() => onReject(note.trim())}>
        Reject it
      </button>
    </Sheet>
  );
}
