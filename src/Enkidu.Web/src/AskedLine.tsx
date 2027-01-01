import { Icon } from './Icon';
import { askedOf } from './asked';
import type { Call } from './steps';
import { ToolLine } from './ToolLine';

/** A question Enkidu asked and what came of it, in one line. While it waits, its card is there instead. */
export function AskedLine({ call }: { call: Call }) {
  const asked = askedOf(call);
  if (call.state === 'running') {
    return null;
  }

  return asked ? (
    <p className="answered">
      <Icon name="check" />
      <span>
        {asked.question} <b>{asked.answer ?? 'Not answered'}</b>
      </span>
    </p>
  ) : (
    <ToolLine call={call} />
  );
}
