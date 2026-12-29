import { useState } from 'react';
import { narrowed, type Option } from './options';
import { Icon } from './Icon';

// How many are listed before the words have to narrow them, and how long a list is before it can be searched.
const most = 50;
const long = 8;

/** The list a selector opens, with the chosen one marked. */
export function Choices({
  options,
  value,
  onChoose,
  search,
  busy,
}: {
  options: Option[];
  value: string | null;
  onChoose: (value: string) => void;
  /** What the search box is called, where there is one however short the list is. */
  search?: string;
  busy?: boolean;
}) {
  const [words, setWords] = useState('');
  const found = narrowed(options, words);

  return (
    <>
      {(search || options.length > long) && (
        <input
          className="input"
          type="search"
          aria-label={search ?? 'Search'}
          placeholder={search ?? 'Search'}
          value={words}
          onChange={event => setWords(event.target.value)}
        />
      )}
      <div className="list">
        {found.slice(0, most).map(one => (
          <button key={one.value} type="button" className="row" aria-pressed={one.value === value} disabled={busy} onClick={() => onChoose(one.value)}>
            <span>
              <span className="t">{one.title}</span>
              {one.small && <span className="small">{one.small}</span>}
            </span>
            {one.value === value && <Icon name="check" />}
          </button>
        ))}
      </div>
      {found.length > most && <p className="note">{found.length - most} more. Add words to narrow the list.</p>}
      {found.length === 0 && <p className="note">Nothing matches.</p>}
    </>
  );
}
