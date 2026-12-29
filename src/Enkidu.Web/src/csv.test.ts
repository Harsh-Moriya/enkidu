import { describe, expect, it } from 'vitest';
import { rowsOf } from './csv';

describe('csv', () => {
  it('reads quoted cells with commas, quotes and line breaks, and empty ones', () => {
    const text = 'a,b\r\n1,"two, and ""three"""\n"line\nbreak",\n';

    expect(rowsOf(text)).toEqual([['a', 'b'], ['1', 'two, and "three"'], ['line\nbreak', '']]);
  });

  it('reads a last line with no break after it, and nothing from an empty file', () => {
    expect(rowsOf('a,b\n1,2')).toEqual([['a', 'b'], ['1', '2']]);
    expect(rowsOf('')).toEqual([]);
  });
});
