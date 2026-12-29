import type { Named } from './api';
import { agentName } from './names';
import type { Option } from './options';

// The built-in tools by what they do, in the order they are listed.
const known = new Map([
  ['read_file', 'Read files'],
  ['write_file', 'Write files'],
  ['edit_file', 'Edit files'],
  ['shell', 'Run commands'],
  ['web_search', 'Search the web'],
  ['web_fetch', 'Open a web page'],
  ['send_file', 'Send you a file'],
  ['memory', 'Change memory'],
  ['read_knowledge', 'Read knowledge'],
  ['knowledge', 'Change knowledge'],
  ['manage', 'Change spaces, agents and tasks'],
  ['load_skill', 'Load a skill'],
  ['delegate', 'Hand work to an agent'],
  ['spawn', 'Start a sub-agent'],
  ['suggest', 'Suggest a change'],
  ['read_chats', 'Read past chats'],
  ['ask_user', 'Ask you a question'],
  ['use_server', 'Use an MCP server'],
  ['sign_in', 'Sign in to a site'],
  ['about_enkidu', 'Look up how Enkidu works'],
  ['check_enkidu', 'Check on Enkidu'],
]);
const order = [...known.keys()];

export const nameOfTool = (tool: string) => known.get(tool) ?? tool;

export function ordered<T extends { tool: string }>(items: T[]): T[] {
  const at = (tool: string) => (known.has(tool) ? order.indexOf(tool) : order.length);
  return [...items].sort((a, b) => at(a.tool) - at(b.tool) || a.tool.localeCompare(b.tool));
}

/** The places rules can be set for, each valued as the query that names its file. */
export function placeOptions(spaces: { name: string }[], agents: Named[]): Option[] {
  return [
    { value: '', title: 'Everywhere' },
    ...spaces.map(space => ({ value: new URLSearchParams({ space: space.name }).toString(), title: space.name, small: 'a space' })),
    ...agents.map(agent => {
      // An agent of a space is named with it in the lists, and by itself in the query.
      const name = agent.name.slice(agent.name.indexOf(':') + 1);
      const query = new URLSearchParams(agent.space ? { space: agent.space, agent: name } : { agent: name });
      return {
        value: query.toString(),
        title: agentName({ ...agent, name }),
        small: agent.space ? `an agent of ${agent.space}` : 'an agent',
      };
    }),
  ];
}
