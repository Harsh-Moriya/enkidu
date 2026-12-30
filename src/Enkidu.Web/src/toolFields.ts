const types = ['string', 'integer', 'number', 'boolean'] as const;

export type ArgumentType = (typeof types)[number];

/** One thing the model can give a tool. */
export interface Argument {
  name: string;
  type: ArgumentType;
  about: string;
  required: boolean;
}

const isMap = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

const only = (map: Record<string, unknown>, keys: string[]) => Object.keys(map).every(key => keys.includes(key));

/** The arguments a schema describes; null when it says more than the rows of the form can, and so is kept as it is. */
export function argumentsOf(schema: unknown): Argument[] | null {
  if (!isMap(schema) || schema.type !== 'object' || !only(schema, ['type', 'properties', 'required'])) {
    return null;
  }

  const properties = schema.properties ?? {};
  const required = schema.required ?? [];
  if (!isMap(properties) || !Array.isArray(required)) {
    return null;
  }

  const rows: Argument[] = [];
  for (const [name, property] of Object.entries(properties)) {
    if (!isMap(property) || !only(property, ['type', 'description']) || !types.includes(property.type as ArgumentType)) {
      return null;
    }

    rows.push({
      name,
      type: property.type as ArgumentType,
      about: typeof property.description === 'string' ? property.description : '',
      required: required.includes(name),
    });
  }

  return rows;
}

/** The schema of the rows that have a name. */
export function schemaOf(rows: readonly Argument[]): object {
  const named = rows.filter(row => row.name.trim());
  const required = named.filter(row => row.required).map(row => row.name.trim());
  return {
    type: 'object',
    properties: Object.fromEntries(
      named.map(row => [row.name.trim(), { type: row.type, ...(row.about.trim() && { description: row.about.trim() }) }]),
    ),
    ...(required.length > 0 && { required }),
  };
}

/**
 * The file among what runs that is the script: one at the top of the folder, or else one written as a file's name. Only
 * such a one can be saved.
 */
export function scriptOf(command: string[], files: string[]): string | null {
  return (
    command.find(word => files.includes(word) && !word.includes('/')) ??
    command.slice(1).find(word => /^[^-./\\\s][^/\\\s]*\.[A-Za-z0-9]+$/.test(word)) ??
    null
  );
}

export const secretsOf = (text: string) => [...new Set(text.split(/[\s,]+/).filter(Boolean))];
