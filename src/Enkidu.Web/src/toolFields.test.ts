import { describe, expect, it } from 'vitest';
import { argumentsOf, schemaOf, scriptOf, secretsOf } from './toolFields';

describe('the fields of a custom tool', () => {
  it('turn its arguments into a schema and back', () => {
    const rows = [
      { name: 'word', type: 'string', about: 'The word', required: true },
      { name: 'times', type: 'integer', about: '', required: false },
    ] as const;

    const schema = schemaOf([...rows, { name: ' ', type: 'string', about: 'left empty', required: true }]);

    expect(schema).toEqual({
      type: 'object',
      properties: { word: { type: 'string', description: 'The word' }, times: { type: 'integer' } },
      required: ['word'],
    });
    expect(argumentsOf(schema)).toEqual(rows);
    expect(argumentsOf({ type: 'object' })).toEqual([]);
  });

  it.each([
    [{ type: 'object', properties: { a: { type: 'string', enum: ['x'] } } }],
    [{ type: 'object', properties: { a: { type: 'array' } } }],
    [{ type: 'object', additionalProperties: false }],
    [{ type: 'object', properties: { a: {} } }],
  ])('leave a schema with more in it to be kept as it is: %j', schema => {
    expect(argumentsOf(schema)).toBeNull();
  });

  it('find the script among what runs', () => {
    expect(scriptOf(['python3', '-u', 'count.py'], ['count.py', 'data.txt'])).toBe('count.py');
    expect(scriptOf(['bash', 'run'], ['run'])).toBe('run');
    // One not written yet is told by its ending.
    expect(scriptOf(['python3', '-X', 'new.py'], [])).toBe('new.py');
    expect(scriptOf(['bash', '-c', 'echo done.'], [])).toBeNull();
    // The service writes only at the top of the folder, so one further in is not offered to be typed.
    expect(scriptOf(['python3', 'src/run.py'], ['src/run.py'])).toBeNull();
    expect(scriptOf(['curl'], [])).toBeNull();
  });

  it('read the names of secrets however they are parted', () => {
    expect(secretsOf(' A_KEY, B_KEY\nC_KEY A_KEY ')).toEqual(['A_KEY', 'B_KEY', 'C_KEY']);
    expect(secretsOf('')).toEqual([]);
  });
});
