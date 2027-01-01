import { useState } from 'react';
import { activity } from './activity';
import { Icon } from './Icon';
import { Sheet } from './Sheet';
import type { Item } from './transcript';

/** A tool call in one line of words, which opens what it was given and what it gave back. */
export function ToolLine({ call }: { call: Extract<Item, { kind: 'tool' }> }) {
  const [open, setOpen] = useState(false);
  const words = activity(call.name, call.args);
  const line = call.state === 'running' ? words.active : call.state === 'failed' ? `${words.active} failed: ${call.why}` : words.done;

  return (
    <>
      <button type="button" className={`tool ${call.state}`} onClick={() => setOpen(true)}>
        {call.state === 'running' ? <span className="dot live" /> : <Icon name={call.state === 'failed' ? 'cross' : 'check'} />}
        <span>{line}</span>
        <Icon name="next" />
      </button>
      {open && (
        <Sheet label="Tool call" onClose={() => setOpen(false)}>
          <h2 className="group">{call.name}</h2>
          <pre>{given(call.args)}</pre>
          <h2 className="group">Result</h2>
          {call.result ? <pre>{call.result}</pre> : <p className="note">{call.state === 'running' ? 'Not there yet.' : 'None.'}</p>}
          <button type="button" className="btn go" onClick={() => setOpen(false)}>
            Done
          </button>
        </Sheet>
      )}
    </>
  );
}

// One piece of text, such as a command or a path, is shown as it is; more than that as it was written.
function given(args: string): string {
  try {
    const value: unknown = JSON.parse(args);
    const [only, ...more] = Object.values(value as object);
    return more.length === 0 && typeof only === 'string' ? only : JSON.stringify(value, null, 2);
  } catch {
    return args;
  }
}
