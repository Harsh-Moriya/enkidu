import { describe, expect, it } from 'vitest';
import { nameOfTool, ordered, placeOptions } from './permissionNames';

describe('the rules', () => {
  it('lists the built-in tools by what they do, and the rest after them by name', () => {
    const items = ['browser__click', 'shell', 'aardvark', 'read_file'].map(tool => ({ tool }));

    expect(ordered(items).map(one => nameOfTool(one.tool))).toEqual(['Read files', 'Run commands', 'aardvark', 'browser__click']);
  });

  it('names each place as its address does, an agent of a space without the space in its name', () => {
    const agents = [
      { id: '1', name: 'enkidu', description: '', orchestrator: true },
      { id: '2', name: 'work:clerk', description: '', space: 'work' },
    ];

    expect(placeOptions([{ name: 'work' }], agents).map(one => [one.value, one.title])).toEqual([
      ['', 'Everywhere'],
      ['space=work', 'work'],
      ['agent=enkidu', 'Enkidu'],
      ['space=work&agent=clerk', 'clerk'],
    ]);
  });
});
