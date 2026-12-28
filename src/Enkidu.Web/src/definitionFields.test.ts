import { describe, expect, it } from 'vitest';
import { spaceChange, spaceForm } from './definitionFields';

const work = { name: 'work', description: 'Job search.', instructions: '\nBe brief.\n', lead: 'researcher', workingFolder: '/srv/work' };

describe('spaceChange', () => {
  it('sends nothing for a form left as the file is', () => {
    expect(spaceChange(spaceForm(work), work)).toBeNull();
  });

  it('sends only what differs, and takes out what was emptied', () => {
    expect(spaceChange({ ...spaceForm(work), instructions: '', lead: '', folder: ' ' }, work)).toEqual({
      instructions: '',
      unset: ['lead', 'working_folder'],
    });
  });

  it('names a new space and says no more than was filled in', () => {
    expect(spaceChange({ ...spaceForm(null), name: ' home ', description: 'The house.' }, null)).toEqual({
      name: 'home',
      description: 'The house.',
    });
  });
});
