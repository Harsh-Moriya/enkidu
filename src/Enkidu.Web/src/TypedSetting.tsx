import { useState, type FormEvent, type InputHTMLAttributes } from 'react';
import { Field } from './Field';

/** A setting that is typed, with its button to save shown while what is typed differs from what is kept. */
export function TypedSetting({
  id,
  label,
  hint,
  kept,
  save,
  ...input
}: {
  id: string;
  label: string;
  hint: string;
  kept: string;
  /** Saves it, and says what is now kept; nothing when it was not saved. */
  save: (typed: string) => Promise<string | undefined>;
} & InputHTMLAttributes<HTMLInputElement>) {
  const [typed, setTyped] = useState(kept);
  const [busy, setBusy] = useState(false);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setBusy(true);
    const now = await save(typed);
    if (now !== undefined) {
      setTyped(now);
    }

    setBusy(false);
  }

  return (
    <form className="asked" onSubmit={submit}>
      <Field label={label} id={id} hint={hint}>
        <input {...input} id={id} className="input" value={typed} onChange={event => setTyped(event.target.value)} />
      </Field>
      {typed !== kept && (
        <button className="btn go" disabled={busy}>
          Save
        </button>
      )}
    </form>
  );
}
