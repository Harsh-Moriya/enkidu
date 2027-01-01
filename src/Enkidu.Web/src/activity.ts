/** What a tool call is for, in words, while it runs and once it has. The terminal has the same words. */
export function activity(name: string, args: string): { active: string; done: string } {
  const given = parse(args);
  const text = (key: string) => {
    const value = given[key];
    return typeof value === 'string' ? short(value) : '';
  };
  const file = () => text('path').split(/[/\\]/).filter(Boolean).pop() ?? 'a file';
  const say = (active: string, done: string, subject = '') => ({
    active: subject ? `${active} ${subject}` : active,
    done: subject ? `${done} ${subject}` : done,
  });

  switch (name) {
    case 'read_file':
      return say('Reading', 'Read', file());
    case 'write_file':
      return say('Writing', 'Wrote', file());
    case 'edit_file':
      return say('Editing', 'Edited', file());
    case 'send_file':
      return say('Sending', 'Sent', file());
    case 'create_image':
      return say('Creating an image', 'Created an image');
    case 'shell':
      return say('Running a command', 'Ran a command');
    case 'web_search':
      return say('Searching the web', 'Searched the web', text('query') && `for “${text('query')}”`);
    case 'web_fetch':
      return say('Reading', 'Read', host(text('url')));
    case 'memory':
      return say('Updating memory', 'Updated memory');
    case 'read_knowledge':
      return say('Reading the knowledge notes', 'Read the knowledge notes');
    case 'knowledge':
      return say('Updating the knowledge notes', 'Updated the knowledge notes');
    case 'about_enkidu':
      return say('Reading its guide', 'Read its guide', text('topic') && `on ${text('topic')}`);
    case 'check_enkidu':
      return say('Checking how it is doing', 'Checked how it is doing');
    case 'load_skill':
      return say('Loading the skill', 'Loaded the skill', text('name'));
    case 'delegate':
      return say('Handing the work over', 'Handed work over', text('agent') && `to ${text('agent')}`);
    case 'spawn':
      return say('Starting a sub-agent', 'Used a sub-agent');
    case 'manage':
      return say('Changing your setup', 'Changed your setup');
    case 'read_chats':
      return say('Reading earlier chats', 'Read earlier chats');
    case 'ask_user':
      return say('Asking you', 'Asked you');
    case 'use_server':
      return say('Connecting to', 'Connected to', text('name') || 'a server');
    default:
      return say('Using', 'Used', name.replaceAll('_', ' '));
  }
}

// The arguments are what the model wrote, which may not be valid.
function parse(args: string): Record<string, unknown> {
  try {
    const value: unknown = JSON.parse(args);
    return typeof value === 'object' && value !== null ? (value as Record<string, unknown>) : {};
  } catch {
    return {};
  }
}

function short(value: string): string {
  const line = value.replaceAll(/\s+/g, ' ').trim();
  return line.length > 40 ? `${line.slice(0, 39)}…` : line;
}

function host(url: string): string {
  return URL.canParse(url) ? new URL(url).host : 'a web page';
}
