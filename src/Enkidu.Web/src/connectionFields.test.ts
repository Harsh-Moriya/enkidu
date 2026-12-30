import { describe, expect, it } from 'vitest';
import { emptyServer, entryOf, fieldsOf, secretsNamed, type ServerEntry } from './connectionFields';

describe('the fields of an MCP server', () => {
  it('write an entry for a program, one argument or variable a line', () => {
    const entry = entryOf({
      ...emptyServer,
      command: ' npx ',
      args: '-y\nserver with spaces\n\n',
      env: 'TOKEN=${GITHUB_TOKEN}\nMODE=a=b',
      url: 'https://left.over',
      seconds: '30',
      network: true,
    });

    expect(entry).toEqual({
      command: 'npx',
      args: ['-y', 'server with spaces'],
      env: { TOKEN: '${GITHUB_TOKEN}', MODE: 'a=b' },
      timeoutSeconds: 30,
      network: true,
    });
  });

  it('write an entry for an address with its headers, and nothing that belongs to a program', () => {
    const entry = entryOf({
      ...emptyServer,
      kind: 'address',
      description: 'A calendar',
      url: ' https://mcp.example.com/cal ',
      headers: 'Authorization: Bearer ${CALENDAR_KEY}',
      command: 'left over',
      network: true,
    });

    expect(entry).toEqual({
      description: 'A calendar',
      url: 'https://mcp.example.com/cal',
      headers: { Authorization: 'Bearer ${CALENDAR_KEY}' },
    });
  });

  it('give back what an entry held', () => {
    const entry: ServerEntry = {
      description: 'Files',
      command: 'node',
      args: ['serve.js'],
      env: { A: '1' },
      folders: ['/home/me/notes'],
      timeoutSeconds: 90,
      signIn: true,
    };

    expect(entryOf(fieldsOf(entry))).toEqual(entry);
  });

  it.each([
    ['address', { headers: 'no colon here' }, 'Name: value'],
    ['program', { env: 'NOVALUE' }, 'NAME=value'],
    ['program', { seconds: 'soon' }, 'whole number'],
  ] as const)('say what is written wrongly for a %s', (kind, fields, said) => {
    expect(() => entryOf({ ...emptyServer, kind, ...fields })).toThrow(said);
  });

  it('name each secret once, from what the kind of server is given', () => {
    const fields = { ...emptyServer, env: 'A=${ONE}\nB=${TWO}-${ONE}', headers: 'X: ${THREE}' };

    expect(secretsNamed(fields)).toEqual(['ONE', 'TWO']);
    expect(secretsNamed({ ...fields, kind: 'address' })).toEqual(['THREE']);
  });
});
