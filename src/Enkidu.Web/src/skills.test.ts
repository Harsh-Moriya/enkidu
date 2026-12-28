import { describe, expect, it } from 'vitest';
import { request, shown, typing } from './skills';

const skills = [{ name: 'tide-table', description: 'The tides of a day' }];
const asked = 'Use the skill tide-table now: call load_skill with that name first, then follow it.';

describe('skills', () => {
  it('offers skills while a single word after a slash is being written', () => {
    expect(typing('/ti')).toBe('ti');
    expect(typing('/')).toBe('');
    expect(typing('/tide-table ')).toBeNull();
    expect(typing('a /ti')).toBeNull();
  });

  it('asks for a skill in the words the terminal uses', () => {
    expect(request('/tide-table', skills)).toBe(asked);
    expect(request('/tide-table   for Sunday ', skills)).toBe(`${asked} What it is for this time: for Sunday`);
  });

  it('leaves alone what names no skill, such as a path or more than one line', () => {
    for (const text of ['/etc/hosts is wrong', '/unknown', '/tide-table\nand more', 'see /tide-table']) {
      expect(request(text, skills)).toBe(text);
    }
  });

  it('shows a request as it was written', () => {
    expect(shown(asked)).toBe('/tide-table');
    expect(shown(`${asked} What it is for this time: for Sunday`)).toBe('/tide-table for Sunday');
    expect(shown('Use the skill of others')).toBe('Use the skill of others');
  });
});
