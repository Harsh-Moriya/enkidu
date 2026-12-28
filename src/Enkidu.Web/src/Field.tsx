import type { ReactNode } from 'react';

/** A field with its name over it. The label stands beside the control, so that the control is named by it alone and not by its choices too. */
export function Field({ label, id, children }: { label: string; id: string; children: ReactNode }) {
  return (
    <div className="lbl">
      <label htmlFor={id}>{label}</label>
      {children}
    </div>
  );
}
