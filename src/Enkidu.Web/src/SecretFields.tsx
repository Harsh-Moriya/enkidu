import type { SecretState } from './api';
import { Field } from './Field';

/** A box for the value of each secret that is named. What is stored is never shown, only whether there is one. */
export function SecretFields({
  names,
  states,
  values,
  onChange,
}: {
  names: string[];
  states: SecretState[];
  values: Record<string, string>;
  onChange: (values: Record<string, string>) => void;
}) {
  return names.map(name => (
    <Field
      key={name}
      label={`Secret ${name}`}
      id={`secret-${name}`}
      hint={states.find(one => one.name === name)?.set ? 'One is stored. Leave this empty to keep it.' : 'None is stored yet.'}
    >
      <input
        id={`secret-${name}`}
        className="input"
        type="password"
        autoComplete="off"
        value={values[name] ?? ''}
        onChange={event => onChange({ ...values, [name]: event.target.value })}
      />
    </Field>
  ));
}

/** Those of the named secrets that something was typed for. */
export const typedSecrets = (names: string[], values: Record<string, string>) =>
  Object.fromEntries(names.filter(name => values[name]?.trim()).map(name => [name, values[name]!]));
