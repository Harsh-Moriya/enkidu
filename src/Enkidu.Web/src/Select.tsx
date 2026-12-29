import { useRef, useState } from 'react';
import { flushSync } from 'react-dom';
import { Choices } from './Choices';
import type { Option } from './options';
import { Icon } from './Icon';
import { Sheet } from './Sheet';

/** A field chosen from a list of the app's own, which opens from the foot of a phone and at the field on a computer. */
export function Select({
  id,
  label,
  value,
  options,
  onChange,
  search,
}: {
  id: string;
  /** What the field is called, shown over the list as well. */
  label: string;
  value: string;
  options: Option[];
  onChange: (value: string) => void;
  search?: string;
}) {
  const [under, setUnder] = useState<DOMRect | null>(null);
  const field = useRef<HTMLButtonElement>(null);
  const chosen = options.find(one => one.value === value);

  function close() {
    // The list is gone before the field is given the focus, which nothing outside an open one can take.
    flushSync(() => setUnder(null));
    field.current?.focus();
  }

  return (
    <>
      <button
        ref={field}
        type="button"
        id={id}
        className="select"
        aria-haspopup="dialog"
        aria-describedby={`${id}-chosen`}
        onClick={() => setUnder(field.current!.getBoundingClientRect())}
      >
        <span id={`${id}-chosen`}>
          <span className="t">{chosen?.title ?? value}</span>
          {chosen?.small && <span className="small">{chosen.small}</span>}
        </span>
        <Icon name="down" />
      </button>
      {under && (
        <Sheet label={label} under={under} onClose={close}>
          <h2 className="group">{label}</h2>
          <Choices
            options={options}
            value={value}
            search={search}
            onChoose={next => {
              close();
              if (next !== value) {
                onChange(next);
              }
            }}
          />
        </Sheet>
      )}
    </>
  );
}
