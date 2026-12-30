/** An MCP server as the service gives and takes it. */
export interface ServerEntry {
  description?: string | null;
  command?: string | null;
  args?: string[] | null;
  env?: Record<string, string> | null;
  url?: string | null;
  headers?: Record<string, string> | null;
  timeoutSeconds?: number | null;
  folders?: string[] | null;
  network?: boolean | null;
  signIn?: boolean | null;
}

/** The same as it is typed, a list or map written one item a line. */
export interface ServerFields {
  kind: 'program' | 'address';
  description: string;
  command: string;
  args: string;
  env: string;
  url: string;
  headers: string;
  seconds: string;
  folders: string;
  network: boolean;
  signIn: boolean;
}

export const emptyServer: ServerFields = {
  kind: 'program',
  description: '',
  command: '',
  args: '',
  env: '',
  url: '',
  headers: '',
  seconds: '',
  folders: '',
  network: false,
  signIn: false,
};

const lines = (text: string) => text.split('\n').filter(line => line.trim());

export const fieldsOf = (entry: ServerEntry): ServerFields => ({
  kind: entry.url ? 'address' : 'program',
  description: entry.description ?? '',
  command: entry.command ?? '',
  args: (entry.args ?? []).join('\n'),
  env: Object.entries(entry.env ?? {})
    .map(([name, value]) => `${name}=${value}`)
    .join('\n'),
  url: entry.url ?? '',
  headers: Object.entries(entry.headers ?? {})
    .map(([name, value]) => `${name}: ${value}`)
    .join('\n'),
  seconds: entry.timeoutSeconds?.toString() ?? '',
  folders: (entry.folders ?? []).join('\n'),
  network: !!entry.network,
  signIn: !!entry.signIn,
});

// Each line parted at the first of the mark.
function named(text: string, mark: string, written: string): Record<string, string> | undefined {
  const pairs = lines(text).map(line => {
    const at = line.indexOf(mark);
    if (at < 1) {
      throw new Error(`Write each line as ${written}. This one is not: ${line}`);
    }

    return [line.slice(0, at).trim(), line.slice(at + mark.length).trim()];
  });
  return pairs.length > 0 ? Object.fromEntries(pairs) : undefined;
}

/** The entry the fields write, with only what the kind of server takes. Throws what is written wrongly. */
export function entryOf(fields: ServerFields): ServerEntry {
  const seconds = fields.seconds.trim();
  if (seconds && !/^\d+$/.test(seconds)) {
    throw new Error('The time limit is a whole number of seconds.');
  }

  const args = lines(fields.args);
  const folders = lines(fields.folders).map(line => line.trim());
  const entry: ServerEntry =
    fields.kind === 'address'
      ? { url: fields.url.trim(), headers: named(fields.headers, ':', 'Name: value') }
      : {
          command: fields.command.trim(),
          args: args.length > 0 ? args : undefined,
          env: named(fields.env, '=', 'NAME=value'),
          folders: folders.length > 0 ? folders : undefined,
          network: fields.network || undefined,
          signIn: fields.signIn || undefined,
        };
  entry.description = fields.description.trim() || undefined;
  entry.timeoutSeconds = seconds ? Number(seconds) : undefined;
  return Object.fromEntries(Object.entries(entry).filter(([, value]) => value !== undefined));
}

/** The secrets the variables or headers name, which is where their values can be typed. */
export function secretsNamed(fields: ServerFields): string[] {
  const text = fields.kind === 'address' ? fields.headers : fields.env;
  return [...new Set([...text.matchAll(/\$\{([A-Za-z_]\w*)\}/g)].map(match => match[1]!))];
}
