import { useEffect, useState } from 'react';
import { permissions, said, setPermission, type Named, type PermissionRule } from './api';
import { Field } from './Field';
import { PageBar } from './PageBar';
import { confirmed, saidOfPasskey } from './passkey';
import { nameOfTool, ordered, placeOptions } from './permissionNames';
import { goInstead } from './route';
import { Select } from './Select';

const rules = [
  ['allow', 'Allow'],
  ['ask', 'Ask'],
  ['deny', 'Never'],
] as const;

/** What each tool may do, everywhere or for one space or agent. */
export function Permissions({ place, spaces, agents, wide }: { place: string; spaces: Named[]; agents: Named[]; wide: boolean }) {
  const [items, setItems] = useState<PermissionRule[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  useEffect(() => {
    let wanted = true;
    permissions(place).then(
      read => wanted && setItems(read.items),
      failure => wanted && setProblem(said(failure)),
    );
    return () => {
      wanted = false;
    };
  }, [place]);

  async function change(tool: string, rule: string | null) {
    setBusy(true);
    setProblem('');
    try {
      setItems((await confirmed(() => setPermission(place, tool, rule))).items);
    } catch (failure) {
      setProblem(saidOfPasskey(failure));
    }

    setBusy(false);
  }

  return (
    <>
      <PageBar title="Permissions" backTo={wide ? undefined : '/more'} />
      <div className="scroll">
        <div className="narrow">
          <Field label="Rules for" id="place">
            <Select
              id="place"
              label="Rules for"
              value={place}
              options={placeOptions(spaces, agents)}
              onChange={chosen => goInstead(chosen ? `/permissions?${chosen}` : '/permissions')}
            />
          </Field>
          <p className="note">
            {place
              ? 'A tool with nothing pressed follows the rule everywhere. Press the pressed one again to go back to that.'
              : 'Never, set here, cannot be loosened by a space or an agent.'}{' '}
            Changing a rule asks you to confirm it is you.
          </p>
          {items && (
            <div className="list">
              {ordered(items).map(({ tool, rule, everywhere }) => {
                const name = nameOfTool(tool);
                const held = !!place && everywhere === 'deny';
                return (
                  <div key={tool} className="rule">
                    <span>
                      <span className="t">{name}</span>
                      <span className="small">
                        {[name !== tool && tool, held ? 'never, everywhere' : place && !rule && `everywhere: ${everywhere}`]
                          .filter(Boolean)
                          .join(' · ')}
                      </span>
                    </span>
                    <div className="three" role="group" aria-label={name}>
                      {rules.map(([value, title]) => (
                        <button
                          key={value}
                          type="button"
                          className={value}
                          aria-pressed={rule === value}
                          disabled={busy || held}
                          onClick={() => {
                            if (rule !== value) {
                              void change(tool, value);
                            } else if (place) {
                              void change(tool, null);
                            }
                          }}
                        >
                          {title}
                        </button>
                      ))}
                    </div>
                  </div>
                );
              })}
            </div>
          )}
          {items && (
            <p className="note">
              Some things ask whatever is set here: changing Enkidu's own folders or a file outside the chat's folder, a new or
              changed tool of yours, starting an MCP server, and every change to a space or an agent.
            </p>
          )}
          <p className="problem stuck" role="alert">
            {problem}
          </p>
        </div>
      </div>
    </>
  );
}
