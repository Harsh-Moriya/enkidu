import { describe, expect, it } from 'vitest';
import { agentChange, agentForm, spaceChange, spaceForm } from './definitionFields';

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

const clerk = { name: 'work:clerk', description: 'Files.', model: 'openrouter:vendor/thinker', tools: ['read_file'], delegatesTo: [] };

describe('agentChange', () => {
  it('sends nothing for a form left as the file is', () => {
    expect(agentChange(agentForm(clerk), clerk)).toBeNull();
  });

  it('tells a list that names nothing from one left to the default', () => {
    const form = agentForm(clerk);
    expect(agentChange({ ...form, model: '', tools: { named: true, list: '' }, agents: { named: false, list: '' } }, clerk)).toEqual({
      tools: [],
      unset: ['model', 'delegates_to'],
    });
  });

  it('names a new agent of a space with its space, and splits what is listed', () => {
    const form = { ...agentForm(null, 'work'), name: 'scout', description: 'Looks.', tools: { named: true, list: 'web_fetch, read_file' } };
    expect(agentChange(form, null)).toEqual({ name: 'work:scout', description: 'Looks.', tools: ['web_fetch', 'read_file'] });
  });
});
