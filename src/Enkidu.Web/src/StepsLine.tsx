import { useState } from 'react';
import { Icon } from './Icon';
import { wordsOf, type Call } from './steps';
import { ToolLine } from './ToolLine';

/** Calls that followed one another, in one line that opens to each of them. */
export function StepsLine({ calls }: { calls: Call[] }) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button type="button" className="tool" aria-expanded={open} onClick={() => setOpen(!open)}>
        <Icon name="check" />
        <span>{wordsOf(calls)}</span>
        <Icon name="down" />
      </button>
      {open && (
        <div className="steps">
          {calls.map(call => (
            <ToolLine key={call.key} call={call} />
          ))}
        </div>
      )}
    </>
  );
}
