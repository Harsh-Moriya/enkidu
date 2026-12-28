/** A row that is on or off. */
export function Switch({ label, hint, on, onChange }: { label: string; hint: string; on: boolean; onChange: (on: boolean) => void }) {
  return (
    <button type="button" role="switch" aria-checked={on} className="row" onClick={() => onChange(!on)}>
      <span>
        <span className="t">{label}</span>
        <span className="small">{hint}</span>
      </span>
      <span className="toggle" />
    </button>
  );
}
